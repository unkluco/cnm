using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LightSouls.Combat;
using LightSouls.Common;
using LightSouls.Common.Localization;
using LightSouls.Game.Progression;
using LightSouls.Game.Replay;
using LightSouls.Game.UI;
using LightSouls.MapGeneration;
using LightSouls.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LightSouls.Stability.Tests
{
    public sealed class Wave10EchoAndCodexPlayTests
    {
        private static PlayerController Player() => Object.FindAnyObjectByType<PlayerController>();

        private static IEnumerator WaitFor(Func<bool> ready, string message, float max = 20f)
        {
            float until = Time.realtimeSinceStartup + max;
            while (!ready() && Time.realtimeSinceStartup < until) yield return null;
            Assert.IsTrue(ready(), message);
        }

        private static IEnumerator LoadDungeon()
        {
            Time.timeScale = 1f;
            yield return SceneManager.LoadSceneAsync(SceneNames.Game);
            yield return WaitFor(() => Player() != null && Object.FindAnyObjectByType<DungeonGenerator>()?.IsGenerated == true,
                "Dungeon did not finish generating.", 35f);
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            Time.timeScale = 1f;
            GameSettings.SetSoulEchoGhostEnabled(true);
            LocalizationService.ResetForTests();
            RunState.Reset();
            yield return SceneManager.LoadSceneAsync(SceneNames.MainMenu);
        }

        [UnityTest]
        public IEnumerator SoulEchoGhostPlayer_InterpolatesPath_FiresRuneGlow_AndRespectsSettingsToggle()
        {
            yield return LoadDungeon();

            var go = new GameObject("PlayModeGhostPlayer");
            var ghost = go.AddComponent<SoulEchoGhostPlayer>();
            try
            {
                var kf = new List<SoulEchoKeyframe>
                {
                    new SoulEchoKeyframe(0f, 0f, 0f, 0f),
                    new SoulEchoKeyframe(1.0f, 4f, 2f, 90f),
                    new SoulEchoKeyframe(2.0f, 8f, 0f, 180f)
                };
                var ev = new List<SoulEchoEvent>
                {
                    new SoulEchoEvent(0.5f, SoulEchoEventKind.PerfectInkCast, 2, 1)
                };
                byte[] payload = SoulEchoCodec.Encode(202610, kf, ev);

                Assert.IsTrue(ghost.LoadPayload(payload, out string err), err);
                ghost.StartPlayback(0.2f);
                yield return null;

                ghost.Advance(0.6f);
                Assert.Greater(ghost.CurrentPosition.x, 1.5f);
                Assert.AreEqual(1, ghost.EmittedRuneEventCount);
                Assert.AreEqual(2, ghost.LastEmittedGlyphId);

                GameSettings.SetSoulEchoGhostEnabled(false);
                Assert.IsFalse(ghost.IsVisualVisible);
                GameSettings.SetSoulEchoGhostEnabled(true);
                Assert.IsTrue(ghost.IsVisualVisible);
            }
            finally
            {
                Object.Destroy(go);
            }
        }

        [UnityTest]
        public IEnumerator FallenGravestone_MaxOnePerRoom_SummonsAllyForDuration_WithoutJammingRoomDoorClear()
        {
            yield return LoadDungeon();
            var generator = Object.FindAnyObjectByType<DungeonGenerator>();
            var spawner = Object.FindAnyObjectByType<EnemySpawner>();
            var player = Player();
            player.SetInputActive(false);

            RoomModule combatRoom = generator.SpawnedRooms.First(r => r.RoomType == RoomType.Normal || r.RoomType == RoomType.Combat);
            Assert.IsTrue(combatRoom.LifecycleController.EnterCombat());
            yield return null;

            int enemiesBefore = spawner.AliveEnemyCount;
            FallenGravestoneController grave = FallenGravestoneController.TrySpawnInRoom(
                combatRoom,
                new FallenGravestoneRecord
                {
                    dungeonId = "crypt",
                    epitaphCode = "last_stand",
                    causeCode = "enemy_swarm",
                    posX = combatRoom.GetCurrentWorldBounds().center.x,
                    posZ = combatRoom.GetCurrentWorldBounds().center.z
                },
                15f);
            Assert.NotNull(grave);
            Assert.IsNull(FallenGravestoneController.TrySpawnInRoom(combatRoom, new FallenGravestoneRecord(), 15f));

            grave.Interact(player.gameObject);
            Assert.IsTrue(grave.IsSummonActive);
            Assert.AreEqual(enemiesBefore, spawner.AliveEnemyCount, "Soul Echo Ally must not inflate EnemySpawner alive count.");

            // Clearing the room must immediately unlock doors and dismiss the ally cleanly.
            Assert.IsTrue(combatRoom.LifecycleController.ClearRoom());
            yield return null;
            Assert.AreEqual(RoomLifecycleState.Cleared, combatRoom.LifecycleController.State);
            Assert.IsFalse(grave.IsSummonActive, "Summoned ally must despawn when room clears.");
        }

        [UnityTest]
        public IEnumerator BestiaryOverlay_And_RunChronicleCard_RenderLocalizedAndHookGameResultScreen()
        {
            yield return LoadDungeon();
            string tmpPath = Path.Combine(Path.GetTempPath(), "ls_play_bestiary_" + Guid.NewGuid().ToString("N") + ".json");
            var tracker = new BestiaryTracker(tmpPath);
            BestiaryOverlay bestiary = BestiaryOverlay.CreateOrFind();
            RunChronicleCardUI card = RunChronicleCardUI.CreateOrFind();
            try
            {
                tracker.RecordSpecialEnemyKill(LightSouls.Combat.Enemies.SpecialEnemyKind.EmberMage);
                tracker.RecordSpecialEnemyKill(LightSouls.Combat.Enemies.SpecialEnemyKind.EmberMage);
                tracker.RecordSpecialEnemyKill(LightSouls.Combat.Enemies.SpecialEnemyKind.EmberMage);

                LocalizationService.SetLanguage(AppLanguage.En, persist: false);
                bestiary.Open(tracker);
                yield return null;
                Assert.IsTrue(bestiary.IsOpen);
                Assert.AreEqual(15, bestiary.RenderedEntryCount);
                bestiary.SelectEntry("enemy.ember_mage");
                StringAssert.Contains("Weakness", bestiary.SelectedDetailText);
                bestiary.Close();

                RunChronicleData chronicle = RunChronicleBuilder.Build(new RunChronicleInput
                {
                    Seed = 4242,
                    Victory = true,
                    TotalRuneCasts = 10,
                    PerfectInkCasts = 9,
                    RuneClashSuccesses = 3,
                    RuneClashAttempts = 3,
                    BestFusionId = "frost_shock",
                    BestFusionCount = 3,
                    DefeatedBossIds = new List<string> { "varkhan" },
                    CovenantIds = new List<string> { "blood_ink" },
                    Score = 2500
                });
                card.Open(chronicle);
                yield return null;
                Assert.IsTrue(card.IsOpen);
                Assert.AreEqual("S", card.RenderedGrade);
                string shared = card.TriggerShare();
                StringAssert.StartsWith("LS1|S|4242|", shared);
                card.Close();

                GameResultScreen resultScreen = Object.FindAnyObjectByType<GameResultScreen>();
                Assert.NotNull(resultScreen);
                RunChronicleCardUI.AttachToResultScreen(resultScreen, chronicle);
                resultScreen.ShowVictory();
                yield return null;
                Assert.IsTrue(GameResultScreen.IsOpen);
                StringAssert.Contains("4242", resultScreen.CurrentChronicleSummary);
                resultScreen.Hide();
                Assert.IsFalse(GameResultScreen.IsOpen);
                Assert.AreEqual(1f, Time.timeScale, 0.01f);
            }
            finally
            {
                if (bestiary != null) Object.Destroy(bestiary.gameObject);
                if (card != null) Object.Destroy(card.gameObject);
                if (File.Exists(tmpPath)) File.Delete(tmpPath);
            }
        }
    }
}
