using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using LightSouls.Combat;
using LightSouls.Combat.Director;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Juice;
using LightSouls.Combat.Runes;
using LightSouls.Combat.UI;
using LightSouls.Common;
using LightSouls.Game;
using LightSouls.MapGeneration;
using LightSouls.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LightSouls.Stability.Tests
{
    public class LiveWiringPlayTests
    {
        private readonly List<GameObject> _created = new List<GameObject>();

        private static IEnumerator WaitFor(Func<bool> predicate, string message, float seconds = 30f)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (!predicate() && Time.realtimeSinceStartup < end)
            {
                yield return null;
            }
            Assert.IsTrue(predicate(), message);
            yield return null;
        }

        private static IEnumerator LoadGame()
        {
            Time.timeScale = 1f;
            CombatJuiceSettings.ResetForTests();
            RunState.Reset();
            RunState.SelectedDungeonId = "dungeon.standard";
            yield return SceneManager.LoadSceneAsync(SceneNames.Game);
            yield return WaitFor(
                () => Object.FindAnyObjectByType<PlayerController>() != null &&
                      Object.FindAnyObjectByType<RuneCastingHud>() != null &&
                      Object.FindAnyObjectByType<DungeonGenerator>()?.IsGenerated == true &&
                      Object.FindAnyObjectByType<GameBootstrap>() != null,
                "Game scene failed to initialize for LiveWiringPlayTests");
        }

        private GameObject Track(GameObject go)
        {
            _created.Add(go);
            return go;
        }

        [UnityTearDown]
        public IEnumerator Cleanup()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null)
                {
                    Object.Destroy(_created[i]);
                }
            }
            _created.Clear();
            Time.timeScale = 1f;
            CombatJuiceSettings.ResetForTests();
            RunState.Reset();
            yield return SceneManager.LoadSceneAsync(SceneNames.MainMenu);
        }

        [UnityTest]
        public IEnumerator RuneCastingHud_InvalidStrokeShowsVietnameseFeedbackFromFormatter_AndSupportsOpenSetOptIn()
        {
            yield return LoadGame();
            var hud = Object.FindAnyObjectByType<RuneCastingHud>();
            Assert.NotNull(hud);
            Assert.AreSame(hud, RuneCastingHud.ActiveInstance);
            Assert.IsTrue(hud.UseOpenSetProfile, "Open-set profile should be active by default.");
            Assert.IsTrue(hud.OpenSetProfileActive, "Real LSOO open-set profile should load by default.");
            Assert.IsTrue(hud.IsFloat16Quantized, "Live runtime classifier should use FP16 weight quantization.");

            bool submitted = hud.SubmitStroke(new[] { Vector2.one * 0.5f });
            Assert.IsFalse(submitted);
            RuneFeedbackMessage expected = RuneFeedbackFormatter.FormatMatch(new RuneMatch(RuneRecognitionStatus.TooShort));
            Assert.AreEqual(RuneRecognitionStatus.TooShort, hud.LastMatch.Status);
            Assert.AreEqual(expected.Title, hud.LastFeedback.Title);
            Assert.AreEqual(expected.Hint, hud.LastFeedback.Hint);
            Assert.IsTrue(hud.LastFeedback.IsError);
            StringAssert.Contains(expected.Title, hud.CurrentStatusText);
            StringAssert.Contains(expected.Hint, hud.CurrentStatusText);

            hud.SetOpenSetProfileEnabled(false);
            Assert.IsFalse(hud.UseOpenSetProfile);
            Assert.IsFalse(hud.OpenSetProfileActive);
            hud.SetOpenSetProfileEnabled(true);
            Assert.IsTrue(hud.UseOpenSetProfile);
            Assert.IsTrue(hud.OpenSetProfileActive, "Real LSOO open-set profile should re-enable cleanly.");
        }

        [UnityTest]
        public IEnumerator GameCameraFollow_TraumaShakeDecaysToExactFollowPositionWithZeroDrift()
        {
            var target = Track(new GameObject("ShakeTarget"));
            target.transform.position = new Vector3(4f, 0f, -3f);

            var camGo = Track(new GameObject("ShakeCamera"));
            var follow = camGo.AddComponent<GameCameraFollow>();
            follow.SetTraumaShakerEnabled(true);
            follow.SetTarget(target.transform, snap: true);

            yield return null;
            Assert.IsTrue(follow.IsTraumaShakerEnabled);
            Assert.NotNull(follow.TraumaShaker);

            Vector3 restingPosition = follow.FollowPosition;
            Quaternion restingRotation = camGo.transform.rotation;

            CombatImpactFeedback.Emit(target.transform.position, 1.0f);
            Assert.Greater(follow.TraumaShaker.CurrentTrauma, 0.2f);
            yield return null;
            yield return null;

            float waitDeadline = Time.realtimeSinceStartup + 2.0f;
            while (follow.TraumaShaker.CurrentTrauma > 0f && Time.realtimeSinceStartup < waitDeadline)
            {
                yield return null;
            }

            Assert.AreEqual(0f, follow.TraumaShaker.CurrentTrauma, 1e-5f);
            Assert.IsFalse(follow.TraumaShaker.enabled);
            Assert.Less(Vector3.Distance(restingPosition, camGo.transform.position), 0.0001f, "Camera must return with zero positional drift.");
            Assert.Less(Quaternion.Angle(restingRotation, camGo.transform.rotation), 0.01f, "Camera must return with zero rotational drift.");
        }

        [UnityTest]
        public IEnumerator GameBootstrap_HitStopRespectsPauseAndRestoresTimeScale()
        {
            yield return LoadGame();
            var bootstrap = Object.FindAnyObjectByType<GameBootstrap>();
            var pauseMenu = Object.FindAnyObjectByType<PauseMenuController>();
            Assert.NotNull(bootstrap);
            Assert.NotNull(bootstrap.HitStopController);

            var player = Object.FindAnyObjectByType<PlayerController>();
            Assert.NotNull(player);

            // Light impact below threshold should not trigger hit-stop.
            CombatImpactFeedback.Emit(player.transform.position, 0.2f);
            Assert.IsFalse(bootstrap.HitStopController.IsHitStopActive);
            Assert.AreEqual(1f, Time.timeScale, 1e-5f);

            // Heavy impact triggers capped hit-stop and restores cleanly.
            CombatImpactFeedback.Emit(player.transform.position, 0.95f);
            Assert.IsTrue(bootstrap.HitStopController.IsHitStopActive);
            Assert.Less(Time.timeScale, 1f);

            yield return WaitFor(() => !bootstrap.HitStopController.IsHitStopActive, "Hit-stop did not end", 1f);
            Assert.AreEqual(1f, Time.timeScale, 1e-5f);

            // Pause mid-hit-stop must keep Time.timeScale == 0 and recover 1f on resume.
            if (pauseMenu != null)
            {
                CombatImpactFeedback.Emit(player.transform.position, 1.0f);
                Assert.IsTrue(bootstrap.HitStopController.IsHitStopActive);
                pauseMenu.Pause();
                Assert.IsTrue(pauseMenu.IsPaused);
                Assert.IsFalse(bootstrap.HitStopController.IsHitStopActive);
                Assert.AreEqual(0f, Time.timeScale, 1e-5f);

                // Impact emitted during pause must be ignored.
                CombatImpactFeedback.Emit(player.transform.position, 1.0f);
                Assert.IsFalse(bootstrap.HitStopController.IsHitStopActive);
                Assert.AreEqual(0f, Time.timeScale, 1e-5f);

                pauseMenu.Resume();
                Assert.IsFalse(pauseMenu.IsPaused);
                Assert.AreEqual(1f, Time.timeScale, 1e-5f);
            }
        }

        [UnityTest]
        public IEnumerator GameBootstrap_CombatRoomAutoAttachesRoomCombatDirectorBridgeAndAdapters()
        {
            yield return LoadGame();
            var bootstrap = Object.FindAnyObjectByType<GameBootstrap>();
            var generator = Object.FindAnyObjectByType<DungeonGenerator>();
            Assert.NotNull(bootstrap);
            Assert.NotNull(generator);
            Assert.Greater(bootstrap.BoundDirectorBridgeCount, 0, "Combat rooms should have RoomCombatDirectorBridge auto-bound.");

            RoomModule combatRoom = generator.SpawnedRooms.FirstOrDefault(
                r => r != null && r.LifecycleController != null && r.LifecycleController.RequiresCombatLock && r.RoomType != RoomType.Exit);
            Assert.NotNull(combatRoom, "Expected at least one non-boss combat room.");

            var bridge = combatRoom.GetComponent<RoomCombatDirectorBridge>();
            Assert.NotNull(bridge, "Combat room must carry a RoomCombatDirectorBridge.");
            Assert.AreSame(combatRoom.LifecycleController, bridge.BoundRoom);

            // Enter combat and confirm enemies spawned in that room get DirectedEnemyAdapter attached.
            Assert.IsTrue(combatRoom.LifecycleController.EnterCombat());
            yield return null;
            yield return null;

            Assert.NotNull(bridge.Director, "Bridge should ensure a CombatDirector when combat starts.");
            Assert.Greater(bridge.AttachedEnemyCount, 0, "Enemies spawned on room entry should auto-attach DirectedEnemyAdapter.");
        }
    }
}
