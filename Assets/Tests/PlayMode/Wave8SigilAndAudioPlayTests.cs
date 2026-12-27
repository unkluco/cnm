using System;
using System.Collections;
using System.IO;
using LightSouls.Combat.Audio;
using LightSouls.Combat.Juice;
using LightSouls.Combat.Runes;
using LightSouls.Combat.UI;
using LightSouls.Common;
using LightSouls.Common.Localization;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LightSouls.Stability.Tests
{
    public sealed class Wave8SigilAndAudioPlayTests
    {
        private GameObject _host;
        private string _tempDir;
        private float _prevMaster;
        private float _prevMusic;
        private float _prevSfx;
        private bool _prevVibration;

        [SetUp]
        public void SetUp()
        {
            _prevMaster = GameSettings.MasterVolume;
            _prevMusic = GameSettings.MusicVolume;
            _prevSfx = GameSettings.SfxVolume;
            _prevVibration = GameSettings.VibrationEnabled;
            _tempDir = Path.Combine(Path.GetTempPath(), "LightSoulsWave8Play_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            MobileHapticFeedback.ResetForTests();
            RuneInkSkinCatalog.ResetForTests();
            PersonalSigilStore.ResetEventsForTests();
            RunState.ClearCooldowns();
            LocalizationService.ResetForTests();
        }

        [TearDown]
        public void TearDown()
        {
            if (_host != null)
            {
                Object.Destroy(_host);
                _host = null;
            }
            if (!string.IsNullOrEmpty(_tempDir) && Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
            GameSettings.SetMasterVolume(_prevMaster);
            GameSettings.SetMusicVolume(_prevMusic);
            GameSettings.SetSfxVolume(_prevSfx);
            GameSettings.SetVibrationEnabled(_prevVibration);
            MobileHapticFeedback.ResetForTests();
            RuneInkSkinCatalog.ResetForTests();
            PersonalSigilStore.ResetEventsForTests();
            RunState.ClearCooldowns();
            LocalizationService.ResetForTests();
        }

        [UnityTest]
        public IEnumerator InteractiveAudioDirector_Transitions4Tiers_LowPassSlowMo_AndPentatonicCombo()
        {
            _host = new GameObject("Wave8AudioDirectorTest");
            var audio = _host.AddComponent<CombatAudioManager>();
            var director = _host.AddComponent<InteractiveCombatAudioDirector>();
            yield return null;

            director.EnsureInitialized(audio);
            Assert.IsTrue(audio.ExternalMusicDirectorActive);

            // Tier 1: Combat
            director.UpdateCombatContext(inCombat: true, bossPhase2: false, playerHpRatio: 1f);
            for (int i = 0; i < 15; i++) director.Tick(0.1f);
            Assert.AreEqual(CombatAudioIntensityTier.Combat, director.CurrentTier);
            Assert.Greater(director.GetLayerWeight((int)CombatAudioIntensityTier.Combat), 0.9f);

            // Tier 2: Boss Phase 2
            director.UpdateCombatContext(inCombat: true, bossPhase2: true, playerHpRatio: 0.9f);
            for (int i = 0; i < 15; i++) director.Tick(0.1f);
            Assert.AreEqual(CombatAudioIntensityTier.BossPhase2, director.CurrentTier);
            Assert.Greater(director.GetLayerWeight((int)CombatAudioIntensityTier.BossPhase2), 0.9f);

            // Tier 3: Low-HP Heartbeat overlay
            director.UpdateCombatContext(inCombat: true, bossPhase2: true, playerHpRatio: 0.2f);
            for (int i = 0; i < 15; i++) director.Tick(0.1f);
            Assert.AreEqual(CombatAudioIntensityTier.LowHpHeartbeat, director.CurrentTier);
            Assert.Greater(director.GetLayerWeight((int)CombatAudioIntensityTier.LowHpHeartbeat), 0.7f);

            // Tier 0: Explore
            director.UpdateCombatContext(inCombat: false, bossPhase2: false, playerHpRatio: 1f);
            for (int i = 0; i < 15; i++) director.Tick(0.1f);
            Assert.AreEqual(CombatAudioIntensityTier.Explore, director.CurrentTier);
            Assert.Greater(director.GetLayerWeight((int)CombatAudioIntensityTier.Explore), 0.9f);

            // Slow-mo low-pass sweep
            director.SetSlowMoActive(true);
            for (int i = 0; i < 15; i++) director.Tick(0.1f);
            Assert.Less(director.CurrentLowPassCutoff, 1500f);
            Assert.AreEqual(director.CurrentLowPassCutoff, audio.CurrentLowPassCutoff, 1f);

            director.SetSlowMoActive(false);
            for (int i = 0; i < 15; i++) director.Tick(0.1f);
            Assert.Greater(director.CurrentLowPassCutoff, 20000f);

            // Pentatonic combo escalation 1x..5x
            float prevPitch = 0f;
            for (int i = 1; i <= 5; i++)
            {
                float pitch = director.RecordPerfectInkCast(true, audio, explicitTime: 100f + i);
                Assert.Greater(pitch, prevPitch);
                prevPitch = pitch;
                Assert.AreEqual(i, director.PerfectInkStreak);
            }
            Assert.AreEqual(1f, director.RecordPerfectInkCast(false, audio), 1e-5f);
            Assert.AreEqual(0, director.PerfectInkStreak);
        }

        [UnityTest]
        public IEnumerator InkSkins_HapticsNoOpInBatchmode_AndViEnLocalizationParity()
        {
            yield return null;

            Assert.AreEqual(5, RuneInkSkinCatalog.SkinCount);
            Assert.IsTrue(RuneInkSkinCatalog.IsUnlocked(RuneInkSkinId.AshInk, null));
            Assert.IsFalse(RuneInkSkinCatalog.IsUnlocked(RuneInkSkinId.FlameScript, _ => false));
            Assert.IsFalse(RuneInkSkinCatalog.TrySelectSkin(RuneInkSkinId.FlameScript, _ => false, persist: false));
            Assert.IsTrue(RuneInkSkinCatalog.TrySelectSkin(RuneInkSkinId.VoidRift, id => id == "boss_slayer", persist: false));
            Assert.AreEqual(RuneInkSkinId.VoidRift, RuneInkSkinCatalog.SelectedSkin);

            GameSettings.SetVibrationEnabled(true);
            Assert.IsFalse(MobileHapticFeedback.TryTrigger(HapticPattern.HeavyClash, 10f));
            Assert.AreEqual(0, MobileHapticFeedback.TotalTriggeredCount);

            var vi = LocalizationService.LoadTableRaw(AppLanguage.Vi, out int viDups);
            var en = LocalizationService.LoadTableRaw(AppLanguage.En, out int enDups);
            Assert.AreEqual(0, viDups);
            Assert.AreEqual(0, enDups);
            Assert.AreEqual(vi.Count, en.Count);
            Assert.IsTrue(vi.ContainsKey("sigil.forge.title"));
            Assert.IsTrue(en.ContainsKey("soulgem.quick_sigil.name"));
            Assert.IsTrue(vi.ContainsKey("inkskin.void_rift.name"));
            Assert.IsTrue(en.ContainsKey("audio.tier.boss_phase2"));
        }

        [UnityTest]
        public IEnumerator PersonalSigilForgeUI_EnrollsSavesAndTriggersUltimateEventInPlayMode()
        {
            var bankAsset = Resources.Load<TextAsset>("RuneCasting/RuneReferences");
            Assert.IsNotNull(bankAsset);
            var bank = new RuneReferenceBank(bankAsset.bytes);

            string storePath = Path.Combine(_tempDir, "play_sigil.json");
            var store = new PersonalSigilStore(storePath);

            var ui = PersonalSigilForgeUI.Create(null, store, bank);
            _host = ui.gameObject;
            yield return null;

            ui.Open();
            Assert.IsTrue(ui.IsOpen);
            ui.SetTraits(formIndex: 2, elementIndex: 1, bonusIndex: 0);

            // Pick a vector guaranteed to stay well below 0.82 against canonical bank.
            var rng = new System.Random(2026);
            float[] anchor = null;
            for (int attempt = 0; attempt < 128; attempt++)
            {
                var candidate = new float[RuneReferenceBank.Dimension];
                for (int d = 0; d < candidate.Length; d++) candidate[d] = (float)(rng.NextDouble() * 2.0 - 1.0);
                if (RuneReferenceBank.TryNormalize(candidate, out float[] unit) &&
                    bank.MaxSimilarity(unit, out _) < 0.55f)
                {
                    anchor = unit;
                    break;
                }
            }
            Assert.IsNotNull(anchor);

            for (int i = 0; i < 3; i++)
            {
                Assert.IsTrue(ui.TrySubmitEmbedding(anchor));
            }
            Assert.AreEqual(3, ui.SampleCount);

            PersonalSigilRecord forged = null;
            ui.SigilForged += rec => forged = rec;
            Assert.IsTrue(ui.ForgeAndSave(out SigilEnrollmentResult res));
            Assert.IsTrue(res.Succeeded);
            Assert.IsNotNull(forged);
            Assert.IsTrue(File.Exists(storePath));

            int triggered = 0;
            PersonalSigilStore.PersonalSigilTriggered += _ => triggered++;
            Assert.IsTrue(PersonalSigilStore.TryTriggerPersonalSigil(_host, forged, 0.92f, out _));
            Assert.AreEqual(1, triggered);
            Assert.IsFalse(PersonalSigilStore.TryTriggerPersonalSigil(_host, forged, 0.95f, out _));
        }
    }
}
