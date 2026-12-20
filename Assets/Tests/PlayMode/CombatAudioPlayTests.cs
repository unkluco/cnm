using System.Collections;
using LightSouls.Combat.Audio;
using LightSouls.Common;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace LightSouls.Stability.Tests
{
    public sealed class CombatAudioPlayTests
    {
        private GameObject _host;
        private float _prevMaster;
        private float _prevMusic;
        private float _prevSfx;

        [SetUp]
        public void SetUp()
        {
            _prevMaster = GameSettings.MasterVolume;
            _prevMusic = GameSettings.MusicVolume;
            _prevSfx = GameSettings.SfxVolume;
        }

        [TearDown]
        public void TearDown()
        {
            if (_host != null)
            {
                Object.Destroy(_host);
                _host = null;
            }
            GameSettings.SetMasterVolume(_prevMaster);
            GameSettings.SetMusicVolume(_prevMusic);
            GameSettings.SetSfxVolume(_prevSfx);
        }

        [UnityTest]
        public IEnumerator CombatAudioManager_CrossfadesMusicAppliesSettingsAndDisposesCleanly()
        {
            _host = new GameObject("CombatAudioPlayTest");
            var manager = _host.AddComponent<CombatAudioManager>();
            yield return null;

            GameSettings.SetMasterVolume(0.8f);
            GameSettings.SetMusicVolume(0.6f);
            GameSettings.SetSfxVolume(0.7f);

            Assert.IsTrue(manager.PlayCue(SoundCueId.SwordSlash, 0.9f));
            Assert.IsTrue(manager.PlayCue(SoundCueId.ElementFire, 0.8f));
            Assert.IsTrue(manager.PlayCue(SoundCueId.Dash, 0.85f));
            Assert.GreaterOrEqual(manager.TotalPlayedCount, 3);
            Assert.LessOrEqual(manager.ActiveVoiceCount, CombatAudioManager.VoicePoolSize);

            Assert.AreEqual(0f, manager.CombatMusicBlend, 0.05f);
            manager.SetCombatMusicActive(true);
            for (int i = 0; i < 12; i++)
            {
                manager.TickMusicCrossfade(0.1f);
            }
            Assert.AreEqual(1f, manager.CombatMusicBlend, 1e-4f);

            manager.SetCombatMusicActive(false);
            for (int i = 0; i < 12; i++)
            {
                manager.TickMusicCrossfade(0.1f);
            }
            Assert.AreEqual(0f, manager.CombatMusicBlend, 1e-4f);

            Assert.Greater(manager.CachedClipCount, 0);
            Object.Destroy(_host);
            _host = null;
            yield return null;

            Assert.IsNull(CombatAudioManager.ActiveInstance);
        }
    }
}
