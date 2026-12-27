using System;
using LightSouls.Combat.Audio;
using LightSouls.Common;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LightSouls.MapGeneration.Tests
{
    public sealed class CombatAudioTests
    {
        private GameObject _host;

        [TearDown]
        public void TearDown()
        {
            if (_host != null)
            {
                Object.DestroyImmediate(_host);
                _host = null;
            }
        }

        [Test]
        public void ProceduralSoundBank_AllCuesAreFiniteNonSilentClampedAndDeterministic()
        {
            foreach (SoundCueId cue in Enum.GetValues(typeof(SoundCueId)))
            {
                float[] a = ProceduralSoundBank.GenerateSamples(cue, ProceduralSoundBank.DefaultSampleRate);
                float[] b = ProceduralSoundBank.GenerateSamples(cue, ProceduralSoundBank.DefaultSampleRate);

                Assert.Greater(a.Length, 64, $"Cue {cue} buffer too short.");
                Assert.AreEqual(a.Length, b.Length, $"Cue {cue} length not deterministic.");

                double sumSq = 0.0;
                for (int i = 0; i < a.Length; i++)
                {
                    float s = a[i];
                    Assert.IsFalse(float.IsNaN(s) || float.IsInfinity(s), $"Cue {cue} produced NaN/Inf at {i}.");
                    Assert.GreaterOrEqual(s, -1f, $"Cue {cue} clipped below -1 at {i}.");
                    Assert.LessOrEqual(s, 1f, $"Cue {cue} clipped above +1 at {i}.");
                    Assert.AreEqual(s, b[i], 0f, $"Cue {cue} is not deterministic at {i}.");
                    sumSq += s * s;
                }

                double rms = Math.Sqrt(sumSq / a.Length);
                Assert.Greater(rms, 0.005, $"Cue {cue} is nearly silent (rms={rms:F5}).");
            }
        }

        [Test]
        public void ComputeChannelVolume_ScalesAndClampsProperly()
        {
            Assert.AreEqual(0.24f, CombatAudioManager.ComputeChannelVolume(0.8f, 0.6f, 0.5f), 1e-5f);
            Assert.AreEqual(0f, CombatAudioManager.ComputeChannelVolume(-1f, 1f, 1f), 1e-5f);
            Assert.AreEqual(1f, CombatAudioManager.ComputeChannelVolume(2f, 2f, 2f), 1e-5f);
            Assert.AreEqual(0f, CombatAudioManager.ComputeChannelVolume(float.NaN, 1f, 1f), 1e-5f);
        }

        [Test]
        public void CombatAudioManager_CooldownThrottleBlocksRapidSpam()
        {
            _host = new GameObject("AudioManager_CooldownTest");
            var manager = _host.AddComponent<CombatAudioManager>();
            manager.EnsureInitialized();

            Assert.IsTrue(manager.PlayCue(SoundCueId.ImpactHit, 1f, 10.00f));
            Assert.IsFalse(manager.PlayCue(SoundCueId.ImpactHit, 1f, 10.01f));
            Assert.IsFalse(manager.PlayCue(SoundCueId.ImpactHit, 1f, 10.04f));
            Assert.IsTrue(manager.PlayCue(SoundCueId.ImpactHit, 1f, 10.05f));

            Assert.AreEqual(2, manager.TotalPlayedCount);
            Assert.AreEqual(2, manager.TotalThrottledCount);
        }

        [Test]
        public void CombatAudioManager_VoicePoolBoundsAndPriorityStealing()
        {
            _host = new GameObject("AudioManager_PoolTest");
            var manager = _host.AddComponent<CombatAudioManager>();
            manager.EnsureInitialized();

            SoundCueId[] fillCues =
            {
                SoundCueId.ElementVoid, SoundCueId.ElementFire, SoundCueId.ElementIce, SoundCueId.ElementLightning,
                SoundCueId.EnemyDefeated, SoundCueId.SwordSlash, SoundCueId.RuneCastFail, SoundCueId.ImpactHit,
                SoundCueId.ElementVoid, SoundCueId.ElementFire, SoundCueId.ElementIce, SoundCueId.ElementLightning
            };

            float now = 50f;
            for (int i = 0; i < fillCues.Length; i++)
            {
                if (i == 8) now = 50.09f; // Past cooldowns while 0.24..0.42s voices remain active.
                Assert.IsTrue(manager.PlayCue(fillCues[i], 0.5f, now), $"Failed filling voice {i} ({fillCues[i]})");
            }

            Assert.AreEqual(CombatAudioManager.VoicePoolSize, manager.CountActiveVoices(now));

            // Higher-priority cue (RuneCastSuccess, prio 10) must steal a lower-priority voice rather than drop.
            Assert.IsTrue(manager.PlayCue(SoundCueId.RuneCastSuccess, 1f, now + 0.01f));
            Assert.AreEqual(1, manager.TotalStolenCount);
            Assert.AreEqual(CombatAudioManager.VoicePoolSize, manager.CountActiveVoices(now + 0.01f));
        }
    }
}
