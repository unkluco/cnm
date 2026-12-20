using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using LightSouls.Combat.Audio;
using LightSouls.Common;
using LightSouls.Common.Localization;
using LightSouls.Game;
using LightSouls.Game.Onboarding;
using LightSouls.Game.Progression;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LightSouls.Stability.Tests
{
    public sealed class MultiSceneSmokePlayTests
    {
        private readonly List<string> _exceptions = new List<string>();
        private readonly List<GameObject> _created = new List<GameObject>();

        private void HandleLog(string condition, string stackTrace, LogType type)
        {
            if (type == LogType.Exception)
            {
                _exceptions.Add(condition);
            }
        }

        [SetUp]
        public void SetUp()
        {
            _exceptions.Clear();
            Application.logMessageReceived += HandleLog;
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceived -= HandleLog;
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null)
                {
                    Object.Destroy(_created[i]);
                }
            }
            _created.Clear();
            Time.timeScale = 1f;
            LocalizationService.ResetForTests();
        }

        [UnityTest]
        public IEnumerator MultiSceneTransition_LoadsMainMenuLobbyGameAndRestoresCleanState()
        {
            string[] scenes = { SceneNames.MainMenu, SceneNames.Lobby, SceneNames.Game, SceneNames.MainMenu };
            try
            {
                for (int i = 0; i < scenes.Length; i++)
                {
                    Time.timeScale = 1f;
                    RunState.Reset();
                    yield return SceneManager.LoadSceneAsync(scenes[i]);
                    yield return null;
                    yield return null;
                    Assert.AreEqual(scenes[i], SceneManager.GetActiveScene().name);
                    Assert.AreEqual(1f, Time.timeScale, 1e-4f, $"Time.timeScale drifted after loading {scenes[i]}");
                }
            }
            finally
            {
                Time.timeScale = 1f;
            }

            Assert.IsEmpty(_exceptions, "Unhandled exceptions during multi-scene transition:\n" + string.Join("\n", _exceptions));
        }

        [UnityTest]
        public IEnumerator AllWaveSystems_CoexistAndTearDownWithoutExceptions()
        {
            LocalizationService.SetLanguage(AppLanguage.En, persist: false);
            Assert.AreEqual("Play", LocalizationService.Get("menu.play"));
            LocalizationService.SetLanguage(AppLanguage.Vi, persist: false);
            Assert.AreEqual("Chơi ngay", LocalizationService.Get("menu.play"));

            var audioGo = new GameObject("Smoke_Audio");
            _created.Add(audioGo);
            var audio = audioGo.AddComponent<CombatAudioManager>();
            audio.EnsureInitialized();
            audio.PlayCue(SoundCueId.UiClick, 0.8f);
            audio.SetCombatMusicActive(true);
            audio.TickMusicCrossfade(0.25f);

            var onboardGo = new GameObject("Smoke_Onboarding");
            _created.Add(onboardGo);
            var controller = onboardGo.AddComponent<RuneOnboardingController>();
            var overlay = onboardGo.AddComponent<RuneOnboardingOverlay>();
            controller.Initialize(new InMemoryOnboardingStore(false));
            overlay.Bind(controller);
            Assert.IsTrue(overlay.IsVisible);
            controller.SkipOnboarding();
            Assert.IsFalse(overlay.IsVisible);

            string tempPath = Path.Combine(Path.GetTempPath(), "ls_smoke_prog_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var tracker = new RuneMasteryTracker(tempPath);
                tracker.RecordRoomCleared();
                Assert.AreEqual(1, tracker.State.roomsCleared);
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }

            var teleGo = new GameObject("Smoke_TelemetryOverlay");
            _created.Add(teleGo);
            var telemetryOverlay = teleGo.AddComponent<PitchTelemetryOverlay>();
            telemetryOverlay.SetVisible(true);
            yield return null;
            Assert.IsTrue(telemetryOverlay.IsVisible);
            telemetryOverlay.SetVisible(false);
            Assert.IsFalse(telemetryOverlay.IsVisible);

            Assert.AreEqual(1f, Time.timeScale, 1e-4f);
            Assert.IsEmpty(_exceptions, "Unhandled exceptions while coexisting Wave 1-6 systems:\n" + string.Join("\n", _exceptions));
        }
    }
}
