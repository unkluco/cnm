using System.Collections.Generic;
using LightSouls.Combat.Juice;
using NUnit.Framework;
using UnityEngine;

namespace LightSouls.MapGeneration.Tests
{
    public class CombatJuiceTests
    {
        private const string ReduceShakeKey = "juice.reduceScreenShake";
        private const string ShakeIntensityKey = "juice.shakeIntensity";
        private const string HitStopEnabledKey = "juice.hitStopEnabled";

        private readonly List<GameObject> _created = new List<GameObject>();
        private float _savedTimeScale;

        private bool _hadReduceShake;
        private int _prevReduceShake;
        private bool _hadShakeIntensity;
        private float _prevShakeIntensity;
        private bool _hadHitStopEnabled;
        private int _prevHitStopEnabled;

        [SetUp]
        public void SetUp()
        {
            _savedTimeScale = Time.timeScale;
            Time.timeScale = 1f;

            _hadReduceShake = PlayerPrefs.HasKey(ReduceShakeKey);
            _prevReduceShake = PlayerPrefs.GetInt(ReduceShakeKey, 0);
            _hadShakeIntensity = PlayerPrefs.HasKey(ShakeIntensityKey);
            _prevShakeIntensity = PlayerPrefs.GetFloat(ShakeIntensityKey, 1f);
            _hadHitStopEnabled = PlayerPrefs.HasKey(HitStopEnabledKey);
            _prevHitStopEnabled = PlayerPrefs.GetInt(HitStopEnabledKey, 1);

            CombatJuiceSettings.ResetForTests();
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null)
                {
                    Object.DestroyImmediate(_created[i]);
                }
            }
            _created.Clear();

            Time.timeScale = _savedTimeScale;
            CombatJuiceSettings.ResetForTests();

            if (_hadReduceShake) PlayerPrefs.SetInt(ReduceShakeKey, _prevReduceShake);
            else PlayerPrefs.DeleteKey(ReduceShakeKey);

            if (_hadShakeIntensity) PlayerPrefs.SetFloat(ShakeIntensityKey, _prevShakeIntensity);
            else PlayerPrefs.DeleteKey(ShakeIntensityKey);

            if (_hadHitStopEnabled) PlayerPrefs.SetInt(HitStopEnabledKey, _prevHitStopEnabled);
            else PlayerPrefs.DeleteKey(HitStopEnabledKey);
        }

        private GameObject Track(string name)
        {
            var go = new GameObject(name);
            _created.Add(go);
            return go;
        }

        [Test]
        public void TraumaCameraShaker_EvaluateSample_FollowsQuadraticScaling()
        {
            const float time = 1.37f;
            const float maxPos = 0.4f;
            const float maxDeg = 5.0f;

            TraumaCameraShaker.EvaluateSample(0f, time, maxPos, maxDeg, 1f, out Vector3 zeroPos, out Vector3 zeroRot);
            Assert.AreEqual(Vector3.zero, zeroPos);
            Assert.AreEqual(Vector3.zero, zeroRot);

            TraumaCameraShaker.EvaluateSample(1f, time, maxPos, maxDeg, 0f, out Vector3 noIntPos, out Vector3 noIntRot);
            Assert.AreEqual(Vector3.zero, noIntPos);
            Assert.AreEqual(Vector3.zero, noIntRot);

            TraumaCameraShaker.EvaluateSample(0.5f, time, maxPos, maxDeg, 1f, out Vector3 halfPos, out Vector3 halfRot);
            TraumaCameraShaker.EvaluateSample(1.0f, time, maxPos, maxDeg, 1f, out Vector3 fullPos, out Vector3 fullRot);

            Assert.Greater(fullPos.sqrMagnitude + fullRot.sqrMagnitude, 0.0001f);
            Assert.AreEqual(fullPos.x * 0.25f, halfPos.x, 1e-5f);
            Assert.AreEqual(fullPos.y * 0.25f, halfPos.y, 1e-5f);
            Assert.AreEqual(fullPos.z * 0.25f, halfPos.z, 1e-5f);
            Assert.AreEqual(fullRot.x * 0.25f, halfRot.x, 1e-5f);
            Assert.AreEqual(fullRot.y * 0.25f, halfRot.y, 1e-5f);
            Assert.AreEqual(fullRot.z * 0.25f, halfRot.z, 1e-5f);
        }

        [Test]
        public void TraumaCameraShaker_ClearTrauma_RestoresExactBasePoseAndDisables()
        {
            GameObject pivot = Track("CameraPivot");
            var basePos = new Vector3(0.25f, 1.75f, -3.5f);
            var baseRot = Quaternion.Euler(12f, -30f, 3f);
            pivot.transform.localPosition = basePos;
            pivot.transform.localRotation = baseRot;

            var shaker = pivot.AddComponent<TraumaCameraShaker>();
            shaker.AddTrauma(0.9f);
            Assert.IsTrue(shaker.enabled);
            Assert.AreEqual(0.9f, shaker.CurrentTrauma, 1e-5f);

            shaker.Tick(0.016f, 2.13f);
            Assert.Greater(shaker.CurrentPositionOffset.sqrMagnitude + shaker.CurrentEulerOffset.sqrMagnitude, 0f);

            shaker.ClearTrauma();
            Assert.AreEqual(0f, shaker.CurrentTrauma);
            Assert.AreEqual(Vector3.zero, shaker.CurrentPositionOffset);
            Assert.AreEqual(Vector3.zero, shaker.CurrentEulerOffset);
            Assert.AreEqual(basePos, pivot.transform.localPosition);
            Assert.AreEqual(baseRot, pivot.transform.localRotation);
            Assert.IsFalse(shaker.enabled);
        }

        [Test]
        public void TraumaCameraShaker_ReduceScreenShake_SuppressesAddTraumaAndResetsPose()
        {
            GameObject pivot = Track("CameraPivot");
            var basePos = new Vector3(0f, 2f, -4f);
            var baseRot = Quaternion.Euler(10f, 0f, 0f);
            pivot.transform.localPosition = basePos;
            pivot.transform.localRotation = baseRot;

            var shaker = pivot.AddComponent<TraumaCameraShaker>();
            CombatJuiceSettings.SetReduceScreenShake(true);

            shaker.AddTrauma(1.0f);
            Assert.AreEqual(0f, shaker.CurrentTrauma);
            Assert.IsFalse(shaker.enabled);
            Assert.AreEqual(basePos, pivot.transform.localPosition);
            Assert.AreEqual(baseRot, pivot.transform.localRotation);

            CombatJuiceSettings.SetReduceScreenShake(false);
            shaker.AddTrauma(0.8f);
            shaker.Tick(0.016f, 0.91f);
            Assert.Greater(shaker.CurrentTrauma, 0f);

            CombatJuiceSettings.SetReduceScreenShake(true);
            shaker.Tick(0.016f, 0.93f);
            Assert.AreEqual(0f, shaker.CurrentTrauma);
            Assert.IsFalse(shaker.enabled);
            Assert.AreEqual(basePos, pivot.transform.localPosition);
            Assert.AreEqual(baseRot, pivot.transform.localRotation);
        }

        [Test]
        public void SafeHitStopController_CapsDurationAt80MsAndRestoresTimeScale()
        {
            GameObject go = Track("HitStop");
            var controller = go.AddComponent<SafeHitStopController>();

            bool triggered = controller.TriggerHitStop(0.5f);
            Assert.IsTrue(triggered);
            Assert.IsTrue(controller.IsHitStopActive);
            Assert.LessOrEqual(controller.RemainingSeconds, SafeHitStopController.MaxDurationSeconds);
            Assert.AreEqual(controller.SlowTimeScale, Time.timeScale, 1e-5f);
            Assert.AreEqual(1, controller.TotalTriggeredCount);

            controller.Tick(0.05f);
            Assert.IsTrue(controller.IsHitStopActive);
            Assert.AreEqual(controller.SlowTimeScale, Time.timeScale, 1e-5f);

            controller.Tick(0.04f);
            Assert.IsFalse(controller.IsHitStopActive);
            Assert.AreEqual(1f, Time.timeScale, 1e-5f);
            Assert.AreEqual(1, controller.TotalRestoredCount);
        }

        [Test]
        public void SafeHitStopController_RespectsPauseGuardAndNeverClobbersTimeScale()
        {
            GameObject go = Track("HitStop");
            var controller = go.AddComponent<SafeHitStopController>();

            // Refuse to trigger when external Pause already owns timeScale == 0.
            Time.timeScale = 0f;
            Assert.IsFalse(controller.TriggerHitStop(0.05f));
            Assert.IsFalse(controller.IsHitStopActive);
            Assert.AreEqual(0f, Time.timeScale, 1e-5f);

            // Mid-hit-stop Pause cancels hit-stop immediately and keeps timeScale at 0.
            Time.timeScale = 1f;
            Assert.IsTrue(controller.TriggerHitStop(0.06f));
            Assert.IsTrue(controller.IsHitStopActive);

            Time.timeScale = 0f;
            controller.SetExternallyPaused(true);
            Assert.IsFalse(controller.IsHitStopActive);
            Assert.AreEqual(0f, Time.timeScale, 1e-5f);

            controller.Tick(0.2f);
            Assert.AreEqual(0f, Time.timeScale, 1e-5f);

            Assert.IsFalse(controller.TriggerHitStop(0.05f));
            Assert.AreEqual(0f, Time.timeScale, 1e-5f);

            Object.DestroyImmediate(go);
            Assert.AreEqual(0f, Time.timeScale, 1e-5f);
        }

        [Test]
        public void SafeHitStopController_RespectsHitStopEnabledSetting()
        {
            GameObject go = Track("HitStop");
            var controller = go.AddComponent<SafeHitStopController>();

            CombatJuiceSettings.SetHitStopEnabled(false);
            Assert.IsFalse(controller.TriggerHitStop(0.05f));
            Assert.IsFalse(controller.IsHitStopActive);
            Assert.AreEqual(1f, Time.timeScale, 1e-5f);
        }

        [Test]
        public void SafeHitStopController_CancelAndDestroyImmediate_RestoreBaselineTimeScale()
        {
            GameObject go = Track("HitStop");
            var controller = go.AddComponent<SafeHitStopController>();

            Assert.IsTrue(controller.TriggerHitStop(0.08f));
            Assert.AreEqual(controller.SlowTimeScale, Time.timeScale, 1e-5f);
            controller.CancelHitStop();
            Assert.AreEqual(1f, Time.timeScale, 1e-5f);
            Assert.AreEqual(1, controller.TotalRestoredCount);

            Time.timeScale = 0.75f;
            Assert.IsTrue(controller.TriggerHitStop(0.08f));
            Assert.AreEqual(controller.SlowTimeScale, Time.timeScale, 1e-5f);

            // Unity EditMode does not invoke OnDestroy on non-ExecuteAlways MonoBehaviours during DestroyImmediate.
            var onDestroy = typeof(SafeHitStopController).GetMethod("OnDestroy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(onDestroy);
            onDestroy.Invoke(controller, null);
            Object.DestroyImmediate(go);
            Assert.AreEqual(0.75f, Time.timeScale, 1e-5f);
        }
    }
}
