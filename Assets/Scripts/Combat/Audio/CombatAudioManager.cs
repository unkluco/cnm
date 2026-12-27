using System;
using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Combat.Audio
{
    /// <summary>
    /// Fixed-pool AudioSource manager with per-cue cooldown throttling, priority voice stealing,
    /// subtle pitch jitter, equal-power dual-source music crossfade, and GameSettings binding.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CombatAudioManager : MonoBehaviour
    {
        public const int VoicePoolSize = 12;
        public const float DefaultCueCooldownSeconds = SoundCueMetadata.MinSfxCooldownSeconds;
        public const float MusicCrossfadeSeconds = 0.85f;
        private const float BaseMusicGain = 0.45f;

        private readonly AudioSource[] _voices = new AudioSource[VoicePoolSize];
        private readonly float[] _voiceEndTimes = new float[VoicePoolSize];
        private readonly float[] _voiceStartedAt = new float[VoicePoolSize];
        private readonly int[] _voicePriorities = new int[VoicePoolSize];
        private readonly float[] _lastCueTimes = new float[SoundCueMetadata.CueCount];

        private ProceduralSoundBank _bank;
        private AudioSource _ambientSource;
        private AudioSource _combatSource;
        private AudioLowPassFilter _lowPassFilter;
        private bool _initialized;
        private bool _combatMusicActive;
        private float _combatBlend;
        private float _lowPassCutoff = 22000f;
        private uint _pitchRng = 0x517CC1B7u;

        public static CombatAudioManager ActiveInstance { get; private set; }
        public int ActiveVoiceCount => CountActiveVoices(Time.unscaledTime);
        public int TotalPlayedCount { get; private set; }
        public int TotalThrottledCount { get; private set; }
        public int TotalStolenCount { get; private set; }
        public int TotalDroppedCount { get; private set; }
        public bool IsCombatMusicActive => _combatMusicActive;
        public float CombatMusicBlend => _combatBlend;
        public float CurrentLowPassCutoff => _lowPassCutoff;
        public bool ExternalMusicDirectorActive { get; set; }
        public float EffectiveMusicBaseGain => ComputeChannelVolume(GameSettings.MasterVolume, GameSettings.MusicVolume, BaseMusicGain);
        public int CachedClipCount => _bank != null ? _bank.ActiveClipCount : 0;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            ActiveInstance = null;
        }

        private void Awake()
        {
            EnsureInitialized();
            ActiveInstance = this;
        }

        private void OnEnable()
        {
            GameSettings.Changed += ApplyVolumeSettings;
            ApplyVolumeSettings();
        }

        private void OnDisable()
        {
            GameSettings.Changed -= ApplyVolumeSettings;
        }

        private void OnDestroy()
        {
            GameSettings.Changed -= ApplyVolumeSettings;
            if (_bank != null)
            {
                _bank.Dispose();
                _bank = null;
            }
            if (ActiveInstance == this)
            {
                ActiveInstance = null;
            }
        }

        private void Update()
        {
            TickMusicCrossfade(Time.unscaledDeltaTime);
        }

        public void EnsureInitialized()
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;
            _bank = new ProceduralSoundBank();

            for (int i = 0; i < _lastCueTimes.Length; i++)
            {
                _lastCueTimes[i] = -999f;
            }

            for (int i = 0; i < VoicePoolSize; i++)
            {
                var source = gameObject.AddComponent<AudioSource>();
                source.playOnAwake = false;
                source.loop = false;
                source.spatialBlend = 0f;
                _voices[i] = source;
                _voiceEndTimes[i] = -1f;
                _voiceStartedAt[i] = -1f;
                _voicePriorities[i] = -1;
            }

            _ambientSource = gameObject.AddComponent<AudioSource>();
            _ambientSource.playOnAwake = false;
            _ambientSource.loop = true;
            _ambientSource.spatialBlend = 0f;
            _ambientSource.clip = _bank.GetOrCreateClip(SoundCueId.MusicAmbient);

            _combatSource = gameObject.AddComponent<AudioSource>();
            _combatSource.playOnAwake = false;
            _combatSource.loop = true;
            _combatSource.spatialBlend = 0f;
            _combatSource.clip = _bank.GetOrCreateClip(SoundCueId.MusicCombat);

            _lowPassFilter = GetComponent<AudioLowPassFilter>();
            if (_lowPassFilter == null)
            {
                _lowPassFilter = gameObject.AddComponent<AudioLowPassFilter>();
            }
            _lowPassFilter.cutoffFrequency = _lowPassCutoff;

            ApplyVolumeSettings();
            if (Application.isPlaying)
            {
                _ambientSource.Play();
                _combatSource.Play();
            }
        }

        public static float ComputeChannelVolume(float master, float channel, float cueScale = 1f)
        {
            float m = float.IsNaN(master) ? 0f : Mathf.Clamp01(master);
            float c = float.IsNaN(channel) ? 0f : Mathf.Clamp01(channel);
            float s = float.IsNaN(cueScale) ? 0f : Mathf.Clamp01(cueScale);
            return m * c * s;
        }

        public void SetLowPassCutoff(float cutoffHz)
        {
            if (float.IsNaN(cutoffHz) || float.IsInfinity(cutoffHz))
            {
                return;
            }
            _lowPassCutoff = Mathf.Clamp(cutoffHz, 400f, 22000f);
            if (_lowPassFilter != null)
            {
                _lowPassFilter.cutoffFrequency = _lowPassCutoff;
            }
        }

        public bool PlayCue(SoundCueId cue, float volumeScale = 1f, float? explicitTime = null)
        {
            return PlayCueInternal(cue, volumeScale, null, explicitTime);
        }

        public bool PlayCueWithPitch(SoundCueId cue, float volumeScale, float pitchMultiplier, float? explicitTime = null)
        {
            float clampedPitch = (float.IsNaN(pitchMultiplier) || float.IsInfinity(pitchMultiplier))
                ? 1f
                : Mathf.Clamp(pitchMultiplier, 0.5f, 2.0f);
            return PlayCueInternal(cue, volumeScale, clampedPitch, explicitTime);
        }

        private bool PlayCueInternal(SoundCueId cue, float volumeScale, float? pitchOverride, float? explicitTime)
        {
            EnsureInitialized();

            SoundCueSpec spec = SoundCueMetadata.GetSpec(cue);
            if (spec.IsMusic)
            {
                SetCombatMusicActive(cue == SoundCueId.MusicCombat);
                return true;
            }

            int cueIndex = (int)cue;
            if (cueIndex < 0 || cueIndex >= _lastCueTimes.Length)
            {
                return false;
            }

            float now = explicitTime.HasValue ? explicitTime.Value : Time.unscaledTime;
            float cooldown = Mathf.Max(DefaultCueCooldownSeconds, spec.CooldownSeconds);
            if (now - _lastCueTimes[cueIndex] < cooldown)
            {
                TotalThrottledCount++;
                return false;
            }

            int slot = AcquireVoiceSlot(spec.Priority, now, out bool stole);
            if (slot < 0)
            {
                TotalDroppedCount++;
                return false;
            }

            AudioClip clip = _bank.GetOrCreateClip(cue);
            if (clip == null)
            {
                return false;
            }

            if (stole)
            {
                TotalStolenCount++;
            }

            _lastCueTimes[cueIndex] = now;
            _voiceStartedAt[slot] = now;
            _voiceEndTimes[slot] = now + clip.length;
            _voicePriorities[slot] = spec.Priority;

            AudioSource source = _voices[slot];
            if (source != null)
            {
                source.Stop();
                source.clip = clip;
                source.pitch = pitchOverride.HasValue
                    ? pitchOverride.Value
                    : (spec.PitchJitter ? NextPitchJitter() : 1f);
                source.volume = ComputeChannelVolume(GameSettings.MasterVolume, GameSettings.SfxVolume, volumeScale);
                source.Play();
            }

            TotalPlayedCount++;
            return true;
        }

        public void SetCombatMusicActive(bool active)
        {
            _combatMusicActive = active;
        }

        public void TickMusicCrossfade(float unscaledDeltaTime)
        {
            EnsureInitialized();
            float target = _combatMusicActive ? 1f : 0f;
            if (unscaledDeltaTime > 0f && !float.IsNaN(unscaledDeltaTime))
            {
                float step = unscaledDeltaTime / Mathf.Max(0.05f, MusicCrossfadeSeconds);
                _combatBlend = Mathf.MoveTowards(_combatBlend, target, step);
            }
            ApplyVolumeSettings();
        }

        public void ApplyVolumeSettings()
        {
            if (!_initialized)
            {
                return;
            }

            float musicBase = EffectiveMusicBaseGain;
            float angle = _combatBlend * Mathf.PI * 0.5f;
            if (_ambientSource != null)
            {
                _ambientSource.volume = ExternalMusicDirectorActive ? 0f : musicBase * Mathf.Cos(angle);
            }
            if (_combatSource != null)
            {
                _combatSource.volume = ExternalMusicDirectorActive ? 0f : musicBase * Mathf.Sin(angle);
            }
        }

        public int CountActiveVoices(float now)
        {
            int active = 0;
            for (int i = 0; i < VoicePoolSize; i++)
            {
                if (_voiceEndTimes[i] > now)
                {
                    active++;
                }
            }
            return active;
        }

        private int AcquireVoiceSlot(int priority, float now, out bool stole)
        {
            stole = false;
            for (int i = 0; i < VoicePoolSize; i++)
            {
                if (_voiceEndTimes[i] <= now)
                {
                    return i;
                }
            }

            int bestIndex = -1;
            int lowestPriority = int.MaxValue;
            float oldestStart = float.MaxValue;

            for (int i = 0; i < VoicePoolSize; i++)
            {
                int p = _voicePriorities[i];
                if (p < lowestPriority || (p == lowestPriority && _voiceStartedAt[i] < oldestStart))
                {
                    lowestPriority = p;
                    oldestStart = _voiceStartedAt[i];
                    bestIndex = i;
                }
            }

            if (bestIndex >= 0 && priority >= lowestPriority)
            {
                stole = true;
                return bestIndex;
            }

            return -1;
        }

        private float NextPitchJitter()
        {
            _pitchRng ^= _pitchRng << 13;
            _pitchRng ^= _pitchRng >> 17;
            _pitchRng ^= _pitchRng << 5;
            float unit = (_pitchRng & 0x00FFFFFFu) / 16777215f;
            return Mathf.Lerp(0.94f, 1.06f, unit);
        }
    }
}
