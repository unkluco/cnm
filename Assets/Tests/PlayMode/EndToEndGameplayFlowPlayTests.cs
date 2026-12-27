using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using LightSouls.Combat;
using LightSouls.Combat.Runes;
using LightSouls.Combat.UI;
using LightSouls.Common;
using LightSouls.Game;
using LightSouls.Game.Audio;
using LightSouls.Game.Onboarding;
using LightSouls.Lobby;
using LightSouls.MapGeneration;
using LightSouls.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LightSouls.Stability.Tests
{
    /// <summary>
    /// Real end-to-end scene flow PlayMode test verifying production auto-wiring across
    /// MainMenu -> Lobby (Daily Run) -> Game -> Defeat/Chronicle/Queue -> MainMenu
    /// without manually instantiating any feature managers.
    /// </summary>
    public sealed class EndToEndGameplayFlowPlayTests
    {
        private const string TestPlayerId = "e2e-p1";
        private readonly List<string> _exceptions = new List<string>();

        private void HandleLog(string condition, string stackTrace, LogType type)
        {
            if (type == LogType.Exception)
            {
                _exceptions.Add(condition + "\n" + stackTrace);
            }
        }

        private static IEnumerator WaitFor(Func<bool> predicate, string message, float seconds = 25f)
        {
            float deadline = Time.realtimeSinceStartup + seconds;
            while (!predicate() && Time.realtimeSinceStartup < deadline)
            {
                yield return null;
            }
            Assert.IsTrue(predicate(), message);
            yield return null;
        }

        private static void CleanupTestAccountStorage()
        {
            string onboardingKey = AccountStorageScope.GetAccountPrefKey(
                PlayerPrefsOnboardingStore.CompletedPrefKey,
                TestPlayerId);
            PlayerPrefs.DeleteKey(onboardingKey);
            PlayerPrefs.Save();

            string samplePath = AccountStorageScope.GetAccountFilePath("player_progression.json", TestPlayerId);
            string accountDir = Path.GetDirectoryName(samplePath);
            if (!string.IsNullOrEmpty(accountDir) && Directory.Exists(accountDir))
            {
                try
                {
                    Directory.Delete(accountDir, recursive: true);
                }
                catch (Exception)
                {
                    // Best-effort cleanup of test files.
                }
            }
        }

        [SetUp]
        public void SetUp()
        {
            _exceptions.Clear();
            Application.logMessageReceived += HandleLog;
            Time.timeScale = 1f;
            Time.fixedDeltaTime = SceneLoader.DefaultFixedDeltaTime;
            RunState.Reset();
            AscensionRunState.Reset();
            LiveFeatureHub.ClearAccountSession();
            CleanupTestAccountStorage();
            LiveFeatureHub.SetTestAccountSession(TestPlayerId, "e2e_user", "E2E Player", "e2e-test-token");
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceived -= HandleLog;
            LiveFeatureHub.ClearAccountSession();
            CleanupTestAccountStorage();
            Time.timeScale = 1f;
            Time.fixedDeltaTime = SceneLoader.DefaultFixedDeltaTime;
            RunState.Reset();
            AscensionRunState.Reset();
        }

        [UnityTest]
        public IEnumerator FullFlow_MainMenuToLobbyDailyRunToGameDefeatAndReturnToMainMenu()
        {
            // 1. MainMenu boot check
            yield return SceneManager.LoadSceneAsync(SceneNames.MainMenu);
            yield return WaitFor(
                () => LiveFeatureHub.Instance != null &&
                      SceneManager.GetActiveScene().name == SceneNames.MainMenu,
                "LiveFeatureHub failed to auto-boot on MainMenu.");

            LiveFeatureHub hub = LiveFeatureHub.Instance;
            Assert.AreEqual(TestPlayerId, hub.MasteryTracker.OwnerPlayerId, "MasteryTracker must be bound to active test account.");
            Assert.AreEqual(TestPlayerId, hub.BestiaryTracker.OwnerPlayerId, "BestiaryTracker must be bound to active test account.");
            Assert.AreEqual(1f, Time.timeScale, 1e-4f);

            // 2. MainMenu -> Lobby, verify LiveFeatureHub wired Daily Run & Ascension buttons, start Daily Run
            SceneLoader.StartNewRun();
            yield return WaitFor(
                () => SceneManager.GetActiveScene().name == SceneNames.Lobby &&
                      LobbyController.Instance != null &&
                      LobbyController.Instance.DungeonSelectUI != null,
                "Lobby failed to load with DungeonSelectUI.");

            DungeonSelectUI dungeonSelect = LobbyController.Instance.DungeonSelectUI;
            dungeonSelect.Open(LobbyController.Instance.gameObject);
            yield return null;

            Assert.IsTrue(dungeonSelect.IsOpen, "DungeonSelectUI should open cleanly in Lobby.");
            Assert.NotNull(dungeonSelect.DailyRunButton, "Daily Run button should exist in Lobby journal.");
            Assert.NotNull(dungeonSelect.AscensionButton, "Ascension button should exist in Lobby journal.");
            Assert.NotNull(dungeonSelect.DailyLeaderboardButton, "Daily Leaderboard button should exist in Lobby journal.");
            Assert.NotNull(dungeonSelect.BestiaryButton, "Bestiary button should exist in Lobby journal.");
            Assert.NotNull(dungeonSelect.PersonalSigilButton, "Personal Sigil button should exist in Lobby journal.");
            Assert.NotNull(DungeonSelectUI.OnDailyRunRequested, "LiveFeatureHub must wire DungeonSelectUI.OnDailyRunRequested.");
            Assert.NotNull(DungeonSelectUI.OnAscensionRunRequested, "LiveFeatureHub must wire DungeonSelectUI.OnAscensionRunRequested.");

            Assert.IsTrue(dungeonSelect.TriggerDailyRun(), "Triggering Daily Run from Lobby UI should succeed.");
            int expectedDailySeed = hub.ActiveDailySeed;
            Assert.IsTrue(hub.IsDailyRunActive, "DailyRunSessionController should be active after starting Daily Run.");
            Assert.Greater(expectedDailySeed, 0, "Daily Run seed must be positive.");

            // 3. Wait for Game scene generation and verify live production wiring
            yield return WaitFor(
                () => SceneManager.GetActiveScene().name == SceneNames.Game &&
                      Object.FindAnyObjectByType<DungeonGenerator>()?.IsGenerated == true &&
                      Object.FindAnyObjectByType<PlayerController>() != null &&
                      Object.FindAnyObjectByType<GameBootstrap>() != null &&
                      Object.FindAnyObjectByType<RuneCastingHud>() != null,
                "Game scene failed to initialize after starting Daily Run from Lobby.");

            var generator = Object.FindAnyObjectByType<DungeonGenerator>();
            var player = Object.FindAnyObjectByType<PlayerController>();
            var bootstrap = Object.FindAnyObjectByType<GameBootstrap>();
            var runeHud = Object.FindAnyObjectByType<RuneCastingHud>();

            Assert.AreSame(hub, LiveFeatureHub.Instance, "LiveFeatureHub must persist via DontDestroyOnLoad.");
            Assert.AreEqual(expectedDailySeed, generator.CurrentDungeonSeed, "DungeonGenerator must use Daily Run seed override.");
            Assert.NotNull(generator.CurrentLayout);
            Assert.AreEqual(expectedDailySeed, generator.CurrentLayout.seed, "Generated layout seed must match Daily Run seed.");

            Assert.IsTrue(runeHud.UseOpenSetProfile, "RuneCastingHud should enable open-set profile by default.");
            Assert.IsTrue(runeHud.OpenSetProfileActive, "RuneCastingHud should load LSOO open-set profile by default.");
            Assert.IsTrue(runeHud.IsFloat16Quantized, "RuneCastingHud should run FP16 quantized classifier by default.");

            Assert.NotNull(GameAudioBridge.Instance, "GameAudioBridge should auto-boot.");
            Assert.Greater(GameAudioBridge.Instance.BoundRoomCount, 0, "GameAudioBridge must bind to DungeonGenerator rooms via OnDungeonGenerated.");

            RuneOnboardingController onboarding = bootstrap.OnboardingController ?? Object.FindAnyObjectByType<RuneOnboardingController>();
            Assert.NotNull(onboarding, "RuneOnboardingController should be active for a fresh account.");
            Assert.IsFalse(onboarding.IsCompleted, "Fresh test account should start with incomplete onboarding.");

            // 4. Record rune cast, enemy defeat, room clear and verify trackers increment
            int initialSlashCasts = hub.MasteryTracker.GetCastCount(RuneGlyph.Slash);
            int initialRoomsCleared = hub.MasteryTracker.State.roomsCleared;
            int initialChargerKills = hub.BestiaryTracker.GetKillCount("enemy.charger");

            hub.RecordRuneCast(RuneGlyph.Slash, isPerfectInk: true);
            hub.RecordEnemyDefeated(0, "enemy.charger", enemyKind: 1);
            hub.RecordRoomCleared(0, 1, Mathf.RoundToInt(player.CurrentHealth), 250, expectedDailySeed);

            Assert.AreEqual(initialSlashCasts + 1, hub.MasteryTracker.GetCastCount(RuneGlyph.Slash), "MasteryTracker must increment rune cast count.");
            Assert.AreEqual(initialRoomsCleared + 1, hub.MasteryTracker.State.roomsCleared, "MasteryTracker must increment cleared rooms.");
            Assert.AreEqual(initialChargerKills + 1, hub.BestiaryTracker.GetKillCount("enemy.charger"), "BestiaryTracker must increment enemy kill count.");

            // 5. Trigger player defeat -> verify chronicle attached, daily finalized & queued with ownerPlayerId
            var health = player.GetComponent<HealthComponent>();
            Assert.NotNull(health);
            health.TakeDamage(new DamageInfo(health.MaxHealth * 10f, player.gameObject, player.transform.position));

            yield return WaitFor(
                () => GameResultScreen.IsOpen &&
                      hub.LastCompletionTask != null &&
                      hub.LastCompletionTask.IsCompleted,
                "Defeat flow did not open GameResultScreen and finish Daily Run completion.",
                seconds: 25f);

            Assert.GreaterOrEqual(hub.MasteryTracker.State.dailyRunsCompleted, 1, "MasteryTracker must record Daily Run completion.");
            Assert.IsFalse(string.IsNullOrEmpty(hub.DailySession.LastFinalDigest), "DailyRunSessionController must finalize replay digest.");
            Assert.GreaterOrEqual(hub.PendingDailyQueueCount, 1, "Offline Daily Run replay must be queued.");
            Assert.IsTrue(
                hub.HasQueuedDailySubmissionForOwner(TestPlayerId),
                "Queued Daily Run replay must be tagged with active ownerPlayerId.");

            var resultScreen = Object.FindAnyObjectByType<GameResultScreen>(FindObjectsInactive.Include);
            Assert.NotNull(resultScreen);
            Assert.IsFalse(
                string.IsNullOrEmpty(resultScreen.CurrentChronicleSummary),
                "RunChronicleCardUI must attach formatted summary to GameResultScreen.");
            StringAssert.Contains(expectedDailySeed.ToString(), resultScreen.CurrentChronicleSummary);

            // 6. Return to MainMenu -> verify timeScale, fixedDeltaTime, and zero exceptions
            SceneLoader.LoadMainMenu();
            yield return WaitFor(
                () => SceneManager.GetActiveScene().name == SceneNames.MainMenu,
                "Failed to return to MainMenu.");

            Assert.AreEqual(1f, Time.timeScale, 1e-4f, "Time.timeScale must reset to 1f on return to MainMenu.");
            Assert.AreEqual(0.02f, Time.fixedDeltaTime, 1e-5f, "Time.fixedDeltaTime must reset to 0.02f on return to MainMenu.");
            Assert.IsEmpty(_exceptions, "Unhandled exceptions during E2E gameplay flow:\n" + string.Join("\n---\n", _exceptions));
        }
    }
}
