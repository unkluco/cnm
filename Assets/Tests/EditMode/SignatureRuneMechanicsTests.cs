using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Juice;
using LightSouls.Combat.Runes;
using LightSouls.Combat.Weapons;
using LightSouls.Common;
using NUnit.Framework;
using UnityEngine;

namespace LightSouls.MapGeneration.Tests
{
    public class SignatureRuneMechanicsTests
    {
        private readonly List<Object> _created = new List<Object>();
        private float _savedTimeScale;
        private float _savedFixedDeltaTime;

        [SetUp]
        public void SetUp()
        {
            _savedTimeScale = Time.timeScale;
            _savedFixedDeltaTime = Time.fixedDeltaTime;
            Time.timeScale = 1f;
            Time.fixedDeltaTime = 0.02f;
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

            var toast = GameObject.Find("CombatToast");
            if (toast != null)
            {
                Object.DestroyImmediate(toast);
            }

            // Clean up any transient VFX objects spawned by VfxFactory during clash/dash tests.
            var vfxObjects = Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None);
            for (int i = 0; i < vfxObjects.Length; i++)
            {
                if (vfxObjects[i] != null)
                {
                    Object.DestroyImmediate(vfxObjects[i].gameObject);
                }
            }

            Time.timeScale = _savedTimeScale;
            Time.fixedDeltaTime = _savedFixedDeltaTime;
        }

        private static void InvokeAwake(Component target)
        {
            var type = target.GetType();
            while (type != null)
            {
                var method = type.GetMethod("Awake",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly);
                if (method != null)
                {
                    method.Invoke(target, null);
                    return;
                }
                type = type.BaseType;
            }
        }

        private GameObject Track(string name)
        {
            var go = new GameObject(name);
            _created.Add(go);
            return go;
        }

        [Test]
        public void PerfectInkEvaluator_ThresholdsAndGuardsWork()
        {
            Assert.IsFalse(PerfectInkEvaluator.Evaluate(0.929f).IsPerfect);
            Assert.AreEqual(1f, PerfectInkEvaluator.Evaluate(0.929f).DamageMultiplier, 0.0001f);
            Assert.AreEqual(0f, PerfectInkEvaluator.Evaluate(0.929f).SoulLightGain, 0.0001f);

            PerfectInkResult exact = PerfectInkEvaluator.Evaluate(0.93f);
            Assert.IsTrue(exact.IsPerfect);
            Assert.AreEqual(1.25f, exact.DamageMultiplier, 0.0001f);
            Assert.AreEqual(1.25f, exact.AreaScaleMultiplier, 0.0001f);
            Assert.AreEqual(0.65f, exact.CooldownMultiplier, 0.0001f);
            Assert.AreEqual(18f, exact.SoulLightGain, 0.0001f);

            Assert.IsTrue(PerfectInkEvaluator.Evaluate(0.98f).IsPerfect);
            Assert.IsFalse(PerfectInkEvaluator.Evaluate(float.NaN).IsPerfect);
            Assert.IsFalse(PerfectInkEvaluator.Evaluate(float.PositiveInfinity).IsPerfect);
            Assert.IsFalse(PerfectInkEvaluator.Evaluate(float.NegativeInfinity).IsPerfect);

            var rejected = new RuneMatch(RuneRecognitionStatus.BelowThreshold, RuneGlyph.Slash, 0.99f);
            Assert.IsFalse(PerfectInkEvaluator.Evaluate(rejected).IsPerfect);

            var accepted = new RuneMatch(RuneRecognitionStatus.Accepted, RuneGlyph.Slash, 0.95f);
            Assert.IsTrue(PerfectInkEvaluator.Evaluate(accepted).IsPerfect);
        }

        [Test]
        public void PerfectInkEvaluator_CreateEmpoweredSkill_DoesNotMutateOriginal()
        {
            var original = new RuneSkill(
                RuneGlyph.Ring,
                "Test Nova",
                RuneForm.Nova,
                cooldown: 6f,
                damage: 1.0f,
                range: 1.2f,
                area: 2.0f,
                effect: RuneEffect.Push,
                power: 1.5f,
                duration: 0.5f);

            PerfectInkResult perfect = PerfectInkEvaluator.Evaluate(0.95f);
            RuneSkill empowered = PerfectInkEvaluator.CreateEmpoweredSkill(original, perfect);

            Assert.AreNotSame(original, empowered);
            Assert.AreEqual(1.0f, original.DamageScale, 0.0001f);
            Assert.AreEqual(2.0f, original.Area, 0.0001f);
            Assert.AreEqual(1.2f, original.RangeScale, 0.0001f);

            Assert.AreEqual(1.25f, empowered.DamageScale, 0.0001f);
            Assert.AreEqual(2.5f, empowered.Area, 0.0001f);
            Assert.AreEqual(1.5f, empowered.RangeScale, 0.0001f);
            Assert.AreEqual(6f, empowered.Cooldown, 0.0001f);

            var weaponOriginal = new RuneSkill(RuneGlyph.Slash, "Slash", RuneForm.Weapon, 2f, 1f, range: 1.5f, area: 1f);
            RuneSkill weaponEmpowered = PerfectInkEvaluator.CreateEmpoweredSkill(weaponOriginal, perfect);
            Assert.AreEqual(1.25f, weaponEmpowered.DamageScale, 0.0001f);
            Assert.AreEqual(1.5f, weaponEmpowered.RangeScale, 0.0001f);
            Assert.AreEqual(1.25f, weaponEmpowered.Area, 0.0001f);

            PerfectInkResult normal = PerfectInkEvaluator.Evaluate(0.85f);
            Assert.AreSame(original, PerfectInkEvaluator.CreateEmpoweredSkill(original, normal));
        }

        [Test]
        public void BossRuneClash_WrongGlyphFails_RightGlyphStaggersExposesAndGrantsSoulLight()
        {
            GameObject bossGo = Track("TestBoss");
            BossEnemy boss = bossGo.AddComponent<BossEnemy>();
            HealthComponent bossHealth = bossGo.GetComponent<HealthComponent>();
            RuneClashController.RegisterBoss(boss);

            GameObject attackerGo = Track("TestAttacker");
            SoulLightController soul = SoulLightController.GetOrAdd(attackerGo);
            float startSoul = soul.CurrentSoulLight;

            bool openedFired = false;
            bool endedSucceeded = false;
            bool resolvedFired = false;
            boss.ClashWindowOpened += (_, g, _) => openedFired = g == RuneGlyph.Ring;
            boss.ClashWindowEnded += (_, _, ok) => endedSucceeded = ok;
            RuneClashController.ClashResolved += (b, g) => resolvedFired = b == boss && g == RuneGlyph.Ring;

            boss.OpenClashWindow(RuneGlyph.Ring, 1.25f);
            Assert.IsTrue(openedFired);
            Assert.IsTrue(boss.IsClashWindowActive);
            Assert.IsTrue(RuneClashController.HasActiveClashWindow(out BossEnemy activeBoss, out RuneGlyph glyph, out float rem));
            Assert.AreSame(boss, activeBoss);
            Assert.AreEqual(RuneGlyph.Ring, glyph);
            Assert.Greater(rem, 0f);

            Assert.IsFalse(RuneClashController.TryResolveClash(RuneGlyph.Slash, attackerGo, out _, out _));
            Assert.IsTrue(boss.IsClashWindowActive);

            Assert.IsTrue(RuneClashController.TryResolveClash(RuneGlyph.Ring, attackerGo, out BossEnemy clashed, out string feedback));
            Assert.AreSame(boss, clashed);
            Assert.IsNotEmpty(feedback);
            Assert.IsTrue(endedSucceeded);
            Assert.IsTrue(resolvedFired);
            Assert.IsFalse(boss.IsClashWindowActive);
            Assert.IsTrue(boss.IsClashStaggered);
            Assert.AreEqual(Mathf.Min(SoulLightController.MaxSoulLight, startSoul + SoulLightController.RuneClashGain), soul.CurrentSoulLight, 0.001f);

            float hpBefore = bossHealth.CurrentHealth;
            bossHealth.TakeDamage(new DamageInfo(10f, attackerGo, bossGo.transform.position));
            Assert.AreEqual(12.5f, hpBefore - bossHealth.CurrentHealth, 0.01f);

            RuneClashController.UnregisterBoss(boss);
        }

        [Test]
        public void SoulLightController_BulletTimeCapsDrainsRespectsPauseAndWeaponChange()
        {
            GameObject playerGo = Track("SoulLightPlayer");
            PlayerController player = playerGo.AddComponent<PlayerController>();
            InvokeAwake(player);
            player.InLockedCombat = true;
            SoulLightController soul = SoulLightController.GetOrAdd(playerGo);
            InvokeAwake(soul);
            InvokeAwake(player.Combat);

            Assert.AreEqual(40f, soul.CurrentSoulLight, 0.001f);
            Assert.IsTrue(soul.TryBeginBulletTime());
            Assert.IsTrue(soul.IsBulletTimeActive);
            Assert.AreEqual(SoulLightController.BulletTimeScale, Time.timeScale, 0.001f);
            Assert.AreEqual(0.02f * SoulLightController.BulletTimeScale, Time.fixedDeltaTime, 0.0005f);

            // External pause takes ownership without SoulLight overwriting 0.
            Time.timeScale = 0f;
            soul.Tick(0.05f);
            Assert.IsFalse(soul.IsBulletTimeActive);
            Assert.AreEqual(0f, Time.timeScale, 0.0001f);

            // Resuming to a stale slowed scale gets restored cleanly to 1f.
            Time.timeScale = SoulLightController.BulletTimeScale;
            soul.Tick(0.02f);
            Assert.AreEqual(1f, Time.timeScale, 0.001f);
            Assert.AreEqual(0.02f, Time.fixedDeltaTime, 0.0005f);

            // Max duration cap (1.5s) ends bullet-time even if Soul Light remains.
            soul.AddSoulLight(100f);
            Assert.IsTrue(soul.TryBeginBulletTime());
            soul.Tick(1.5f);
            Assert.IsFalse(soul.IsBulletTimeActive);
            Assert.AreEqual(1f, Time.timeScale, 0.001f);

            // Weapon unequip/swap ends active bullet-time.
            Assert.IsTrue(soul.TryBeginBulletTime());
            player.Combat.UnequipCurrentWeapon();
            Assert.IsFalse(soul.IsBulletTimeActive);
            Assert.AreEqual(1f, Time.timeScale, 0.001f);

            // Depleting Soul Light ends bullet-time and blocks reactivation below MinActivationCost.
            soul.AddSoulLight(100f);
            Assert.IsTrue(soul.TryBeginBulletTime());
            soul.Tick(1.4f);
            soul.EndBulletTime();
            Assert.IsTrue(soul.TryBeginBulletTime());
            soul.Tick(1.4f);
            soul.EndBulletTime();
            Assert.IsTrue(soul.TryBeginBulletTime());
            soul.Tick(1.4f);
            Assert.IsFalse(soul.IsBulletTimeActive);
            Assert.Less(soul.CurrentSoulLight, SoulLightController.MinActivationCost);
            Assert.IsFalse(soul.TryBeginBulletTime());
            Assert.AreEqual(1f, Time.timeScale, 0.001f);

            // Destroying/disabling restores Time.timeScale.
            soul.AddSoulLight(50f);
            Assert.IsTrue(soul.TryBeginBulletTime());
            soul.enabled = false;
            typeof(SoulLightController)
                .GetMethod("OnDisable", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.Invoke(soul, null);
            Assert.IsFalse(soul.IsBulletTimeActive);
            Assert.AreEqual(1f, Time.timeScale, 0.001f);
        }

        [Test]
        public void PerfectDash_GrantsSoulLightAndRespectsDedupCooldown()
        {
            GameObject playerGo = Track("DashPlayer");
            playerGo.AddComponent<CharacterController>();
            PlayerMovement movement = playerGo.AddComponent<PlayerMovement>();
            SoulLightController soul = SoulLightController.GetOrAdd(playerGo);
            float initial = soul.CurrentSoulLight;

            int firedCount = 0;
            movement.OnPerfectDash += _ => firedCount++;

            Assert.IsTrue(movement.TryTriggerPerfectDash(Vector3.forward * 2f));
            Assert.AreEqual(1, firedCount);
            Assert.AreEqual(1, movement.PerfectDashCount);
            Assert.AreEqual(initial + SoulLightController.PerfectDashGain, soul.CurrentSoulLight, 0.001f);

            // Immediate repeat within 0.65s dedup window must be rejected.
            Assert.IsFalse(movement.TryTriggerPerfectDash(Vector3.right * 2f));
            Assert.AreEqual(1, firedCount);
            Assert.AreEqual(1, movement.PerfectDashCount);
            Assert.AreEqual(initial + SoulLightController.PerfectDashGain, soul.CurrentSoulLight, 0.001f);
        }
    }
}
