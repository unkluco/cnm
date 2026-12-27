using System;
using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Combat.Audio
{
    public enum CombatAudioIntensityTier
    {
        Explore = 0,
        Combat = 1,
        BossPhase2 = 2,
        LowHpHeartbeat = 3
    }

    /// <summary>
    /// 4-layer adaptive combat music director with dspTime-synced stems, unscaled-time exponential
    /// crossfades, slow-mo low-pass filter sweep, and major pentatonic combo pitch feedback.
    /// Zero GC allocations in Update().
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class InteractiveCombatAudioDirector : MonoBehaviour
    {
        public const int LayerCount = 4;
        public const float NormalCutoffHz = 22000f;
        public const float SlowMoCutoffHz = 950f;
        public const float LowHpThresholdRatio = 0.30f;
        public const int MinComboStreak = 1;
        public const int MaxComboStreak = 5;
        public const float LayerFadeRate = 5.5f;
        public const float CutoffFadeRate = 10.0f;

        // Major pentatonic semitones: {0, 2, 4, 7, 9}
        private static readonly float[] PentatonicPitchTable =
        {
            1f,
            Mathf.Pow(2f, 2f / 12f),
            Mathf.Pow(2f, 4f / 12f),
            Mathf.Pow(2f, 7f / 12f),
            Mathf.Pow(2f, 9f / 12f)
        };

        private readonly AudioSource[] _layerSources = new AudioSource[LayerCount];
        private readonly AudioClip[] _layerClips = new AudioClip[LayerCount];
        private readonly float[] _layerWeights = { 1f, 0f, 0f, 0f };
        private readonly float[] _targetWeights = { 1f, 0f, 0f, 0f };

        private CombatAudioManager _audioManager;
        private AudioLowPassFilter _lowPassFilter;
        private bool _initialized;

        public CombatAudioIntensityTier CurrentTier { get; private set; } = CombatAudioIntensityTier.Explore;
        public bool IsSlowMoActive { get; private set; }
        public float CurrentLowPassCutoff { get; private set; } = NormalCutoffHz;
        public int PerfectInkStreak { get; private set; }

        private void Awake()
        {
            EnsureInitialized();
        }

        private void OnEnable()
        {
            GameSettings.Changed += ApplyLayerVolumes;
            ApplyLayerVolumes();
        }

        private void OnDisable()
        {
            GameSettings.Changed -= ApplyLayerVolumes;
        }

        private void OnDestroy()
        {
            GameSettings.Changed -= ApplyLayerVolumes;
            if (_audioManager != null)
            {
                _audioManager.ExternalMusicDirectorActive = false;
            }

            for (int i = 0; i < LayerCount; i++)
            {
                AudioClip clip = _layerClips[i];
                if (clip != null)
                {
                    if (Application.isPlaying)
                    {
                        Destroy(clip);
                    }
                    else
                    {
                        DestroyImmediate(clip);
                    }
                    _layerClips[i] = null;
                }
            }
        }

        private void Update()
        {
            Tick(Time.unscaledDeltaTime);
        }

        public void EnsureInitialized(CombatAudioManager audioManager = null)
        {
            if (audioManager != null && _audioManager != audioManager)
            {
                _audioManager = audioManager;
                _audioManager.ExternalMusicDirectorActive = true;
            }

            if (_initialized)
            {
                if (_audioManager != null)
                {
                    _audioManager.ExternalMusicDirectorActive = true;
                    _audioManager.ApplyVolumeSettings();
                    _audioManager.SetLowPassCutoff(CurrentLowPassCutoff);
                }
                return;
            }

            _initialized = true;
            if (_audioManager == null)
            {
                _audioManager = GetComponent<CombatAudioManager>();
            }
            if (_audioManager != null)
            {
                _audioManager.ExternalMusicDirectorActive = true;
                _audioManager.ApplyVolumeSettings();
            }

            _lowPassFilter = GetComponent<AudioLowPassFilter>();
            if (_lowPassFilter == null)
            {
                _lowPassFilter = gameObject.AddComponent<AudioLowPassFilter>();
            }
            _lowPassFilter.cutoffFrequency = CurrentLowPassCutoff;

            int sr = ProceduralSoundBank.DefaultSampleRate;
            _layerClips[0] = CreateClip("LS_Layer_Explore", ProceduralSoundBank.GenerateSamples(SoundCueId.MusicAmbient, sr), sr);
            _layerClips[1] = CreateClip("LS_Layer_Combat", ProceduralSoundBank.GenerateSamples(SoundCueId.MusicCombat, sr), sr);
            _layerClips[2] = CreateClip("LS_Layer_BossPhase2", GenerateBossPhase2Samples(sr, 2.0f), sr);
            _layerClips[3] = CreateClip("LS_Layer_LowHpHeartbeat", GenerateHeartbeatSamples(sr, 1.0f), sr);

            double startDsp = AudioSettings.dspTime + 0.05;
            bool scheduleAudio = Application.isPlaying && !Application.isBatchMode;

            for (int i = 0; i < LayerCount; i++)
            {
                var src = gameObject.AddComponent<AudioSource>();
                src.playOnAwake = false;
                src.loop = true;
                src.spatialBlend = 0f;
                src.clip = _layerClips[i];
                src.volume = 0f;
                _layerSources[i] = src;

                if (scheduleAudio)
                {
                    src.PlayScheduled(startDsp);
                }
            }

            ApplyLayerVolumes();
        }

        public float GetLayerWeight(int index)
        {
            if (index < 0 || index >= LayerCount)
            {
                return 0f;
            }
            return _layerWeights[index];
        }

        public void SetIntensityTier(CombatAudioIntensityTier tier)
        {
            EnsureInitialized();
            CurrentTier = tier;
            for (int i = 0; i < LayerCount; i++)
            {
                _targetWeights[i] = i == (int)tier ? 1f : 0f;
            }
        }

        public void UpdateCombatContext(bool inCombat, bool bossPhase2, float playerHpRatio)
        {
            EnsureInitialized();
            bool lowHp = !float.IsNaN(playerHpRatio) && Mathf.Clamp01(playerHpRatio) <= LowHpThresholdRatio;

            if (lowHp && !inCombat)
            {
                CurrentTier = CombatAudioIntensityTier.LowHpHeartbeat;
                _targetWeights[0] = 0.25f;
                _targetWeights[1] = 0f;
                _targetWeights[2] = 0f;
                _targetWeights[3] = 1f;
                return;
            }

            if (bossPhase2)
            {
                CurrentTier = lowHp ? CombatAudioIntensityTier.LowHpHeartbeat : CombatAudioIntensityTier.BossPhase2;
                _targetWeights[0] = 0f;
                _targetWeights[1] = 0.35f;
                _targetWeights[2] = 1f;
                _targetWeights[3] = lowHp ? 0.85f : 0f;
                return;
            }

            if (inCombat)
            {
                CurrentTier = lowHp ? CombatAudioIntensityTier.LowHpHeartbeat : CombatAudioIntensityTier.Combat;
                _targetWeights[0] = 0f;
                _targetWeights[1] = 1f;
                _targetWeights[2] = 0f;
                _targetWeights[3] = lowHp ? 0.85f : 0f;
                return;
            }

            CurrentTier = CombatAudioIntensityTier.Explore;
            _targetWeights[0] = 1f;
            _targetWeights[1] = 0f;
            _targetWeights[2] = 0f;
            _targetWeights[3] = 0f;
        }

        public void SetSlowMoActive(bool active)
        {
            IsSlowMoActive = active;
        }

        public void Tick(float unscaledDeltaTime)
        {
            if (!_initialized)
            {
                return;
            }

            if (unscaledDeltaTime > 0f && !float.IsNaN(unscaledDeltaTime) && !float.IsInfinity(unscaledDeltaTime))
            {
                float layerAlpha = 1f - Mathf.Exp(-LayerFadeRate * unscaledDeltaTime);
                for (int i = 0; i < LayerCount; i++)
                {
                    _layerWeights[i] = Mathf.Lerp(_layerWeights[i], _targetWeights[i], layerAlpha);
                }

                float targetCutoff = IsSlowMoActive ? SlowMoCutoffHz : NormalCutoffHz;
                float cutoffAlpha = 1f - Mathf.Exp(-CutoffFadeRate * unscaledDeltaTime);
                CurrentLowPassCutoff = Mathf.Lerp(CurrentLowPassCutoff, targetCutoff, cutoffAlpha);
            }

            ApplyLayerVolumes();
            if (_lowPassFilter != null)
            {
                _lowPassFilter.cutoffFrequency = CurrentLowPassCutoff;
            }
            if (_audioManager != null)
            {
                _audioManager.SetLowPassCutoff(CurrentLowPassCutoff);
            }
        }

        public static float GetPentatonicPitch(int streak)
        {
            int clamped = Mathf.Clamp(streak, MinComboStreak, MaxComboStreak);
            return PentatonicPitchTable[clamped - 1];
        }

        public float RecordPerfectInkCast(bool isPerfect, CombatAudioManager audioManager = null, float? explicitTime = null)
        {
            if (!isPerfect)
            {
                PerfectInkStreak = 0;
                return 1f;
            }

            PerfectInkStreak = Mathf.Min(MaxComboStreak, PerfectInkStreak + 1);
            float pitch = GetPentatonicPitch(PerfectInkStreak);
            CombatAudioManager targetAudio = audioManager != null ? audioManager : _audioManager;
            if (targetAudio != null)
            {
                targetAudio.PlayCueWithPitch(SoundCueId.RuneCastSuccess, 0.90f, pitch, explicitTime);
            }
            return pitch;
        }

        private void ApplyLayerVolumes()
        {
            if (!_initialized)
            {
                return;
            }

            float musicBase = _audioManager != null
                ? _audioManager.EffectiveMusicBaseGain
                : CombatAudioManager.ComputeChannelVolume(GameSettings.MasterVolume, GameSettings.MusicVolume, 0.45f);

            for (int i = 0; i < LayerCount; i++)
            {
                AudioSource src = _layerSources[i];
                if (src != null)
                {
                    src.volume = _layerWeights[i] * musicBase;
                }
            }
        }

        private static AudioClip CreateClip(string name, float[] samples, int sampleRate)
        {
            var clip = AudioClip.Create(name, samples.Length, 1, sampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }

        private static float[] GenerateBossPhase2Samples(int sampleRate, float duration)
        {
            int length = Mathf.Max(512, Mathf.RoundToInt(sampleRate * duration));
            var buffer = new float[length];
            double twoPi = Math.PI * 2.0;
            double bassCycles = Math.Round(55.0 * duration);
            double minorThirdCycles = Math.Round(174.61 * duration);
            double fifthCycles = Math.Round(164.81 * duration);

            for (int i = 0; i < length; i++)
            {
                double u = i / (double)length;
                double beat = (u * 8.0) % 1.0;
                double env = Math.Exp(-beat * 7.5);
                double kick = Math.Sin(twoPi * (48.0 * duration) * u + env * 2.0) * env * 0.50;
                double bass = Math.Sin(twoPi * bassCycles * u) * (0.30 + 0.25 * env);
                double drone = (Math.Sin(twoPi * minorThirdCycles * u) + Math.Sin(twoPi * fifthCycles * u)) * 0.14 * (0.5 + 0.5 * env);
                buffer[i] = SoftLimit((float)((kick + bass + drone) * 0.78));
            }
            return buffer;
        }

        private static float[] GenerateHeartbeatSamples(int sampleRate, float duration)
        {
            int length = Mathf.Max(512, Mathf.RoundToInt(sampleRate * duration));
            var buffer = new float[length];
            double twoPi = Math.PI * 2.0;

            for (int i = 0; i < length; i++)
            {
                double u = i / (double)length;
                double lubEnv = u < 0.22 ? Math.Exp(-u * 26.0) : 0.0;
                double dubPos = u - 0.24;
                double dubEnv = (dubPos >= 0.0 && dubPos < 0.26) ? Math.Exp(-dubPos * 22.0) : 0.0;

                double lub = Math.Sin(twoPi * 52.0 * u) * lubEnv * 0.85;
                double dub = Math.Sin(twoPi * 44.0 * u) * dubEnv * 0.65;
                buffer[i] = SoftLimit((float)(lub + dub));
            }
            return buffer;
        }

        private static float SoftLimit(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
            {
                return 0f;
            }
            return Mathf.Clamp((float)Math.Tanh(value * 1.2), -0.98f, 0.98f);
        }
    }
}
