using System;
using UnityEngine;

namespace LightSouls.Combat.Audio
{
    /// <summary>
    /// Deterministic, zero-dependency procedural PCM synthesizer using AudioClip.Create.
    /// Applies soft tanh limiting and edge fades so every cue stays strictly inside [-1, 1] with zero clicks.
    /// </summary>
    public sealed class ProceduralSoundBank : IDisposable
    {
        public const int DefaultSampleRate = 22050;

        private readonly int _sampleRate;
        private readonly AudioClip[] _clips = new AudioClip[SoundCueMetadata.CueCount];
        private bool _disposed;

        public int SampleRate => _sampleRate;

        public int ActiveClipCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < _clips.Length; i++)
                {
                    if (_clips[i] != null)
                    {
                        count++;
                    }
                }
                return count;
            }
        }

        public ProceduralSoundBank(int sampleRate = DefaultSampleRate)
        {
            _sampleRate = Mathf.Clamp(sampleRate, 8000, 48000);
        }

        public AudioClip GetOrCreateClip(SoundCueId cue)
        {
            if (_disposed)
            {
                return null;
            }

            int index = (int)cue;
            if (index < 0 || index >= _clips.Length)
            {
                return null;
            }

            if (_clips[index] != null)
            {
                return _clips[index];
            }

            float[] samples = GenerateSamples(cue, _sampleRate);
            AudioClip clip = AudioClip.Create("LS_" + cue, samples.Length, 1, _sampleRate, false);
            clip.SetData(samples, 0);
            _clips[index] = clip;
            return clip;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            for (int i = 0; i < _clips.Length; i++)
            {
                AudioClip clip = _clips[i];
                if (clip != null)
                {
                    if (Application.isPlaying)
                    {
                        UnityEngine.Object.Destroy(clip);
                    }
                    else
                    {
                        UnityEngine.Object.DestroyImmediate(clip);
                    }
                    _clips[i] = null;
                }
            }
        }

        public static float[] GenerateSamples(SoundCueId cue, int sampleRate = DefaultSampleRate)
        {
            int sr = Mathf.Clamp(sampleRate, 8000, 48000);
            uint rng = 0x9E3779B9u ^ (uint)((int)cue * 2654435761u + 17u);

            switch (cue)
            {
                case SoundCueId.SwordSlash:
                    return SynthesizeSweepNoise(sr, 0.19f, 760f, 180f, 0.52f, 0.48f, ref rng);
                case SoundCueId.RuneCastSuccess:
                    return SynthesizeArpeggio(sr, 0.34f, new[] { 440f, 554.37f, 659.25f, 880f }, 0.58f);
                case SoundCueId.RuneCastFail:
                    return SynthesizeTone(sr, 0.22f, 210f, 125f, 0.45f, 0.25f, ref rng, true);
                case SoundCueId.ElementFire:
                    return SynthesizeSweepNoise(sr, 0.36f, 280f, 110f, 0.28f, 0.72f, ref rng);
                case SoundCueId.ElementIce:
                    return SynthesizeArpeggio(sr, 0.30f, new[] { 1046.5f, 1318.5f, 1567.98f }, 0.42f);
                case SoundCueId.ElementLightning:
                    return SynthesizeSweepNoise(sr, 0.24f, 1600f, 260f, 0.35f, 0.65f, ref rng);
                case SoundCueId.ElementVoid:
                    return SynthesizeTone(sr, 0.42f, 165f, 82f, 0.60f, 0.35f, ref rng, false);
                case SoundCueId.Dash:
                    return SynthesizeSweepNoise(sr, 0.16f, 520f, 980f, 0.20f, 0.62f, ref rng);
                case SoundCueId.ImpactHit:
                    return SynthesizeSweepNoise(sr, 0.12f, 240f, 70f, 0.65f, 0.45f, ref rng);
                case SoundCueId.EnemyDefeated:
                    return SynthesizeTone(sr, 0.32f, 310f, 92f, 0.55f, 0.22f, ref rng, true);
                case SoundCueId.UiClick:
                    return SynthesizeTone(sr, 0.06f, 880f, 660f, 0.38f, 0.04f, ref rng, false);
                case SoundCueId.Victory:
                    return SynthesizeArpeggio(sr, 0.78f, new[] { 293.66f, 369.99f, 440f, 587.33f }, 0.58f);
                case SoundCueId.Defeat:
                    return SynthesizeArpeggio(sr, 0.85f, new[] { 293.66f, 261.63f, 220f, 174.61f }, 0.52f);
                case SoundCueId.MusicAmbient:
                    return SynthesizeAmbientDrone(sr, 4.0f);
                case SoundCueId.MusicCombat:
                    return SynthesizeCombatPulse(sr, 2.0f);
                default:
                    return SynthesizeTone(sr, 0.12f, 440f, 440f, 0.3f, 0f, ref rng, false);
            }
        }

        private static float[] SynthesizeTone(
            int sampleRate,
            float duration,
            float startFreq,
            float endFreq,
            float gain,
            float noiseMix,
            ref uint rng,
            bool sawtooth)
        {
            int length = Mathf.Max(64, Mathf.RoundToInt(sampleRate * duration));
            var buffer = new float[length];
            double phase = 0.0;
            float invLen = 1f / length;

            for (int i = 0; i < length; i++)
            {
                float t = i * invLen;
                float freq = Mathf.Lerp(startFreq, endFreq, t);
                phase += (freq / sampleRate) * (Math.PI * 2.0);
                float osc = sawtooth
                    ? (float)(2.0 * ((phase / (Math.PI * 2.0)) % 1.0) - 1.0)
                    : (float)Math.Sin(phase);
                float noise = NextSignedFloat(ref rng);
                float env = Envelope(t, 0.05f, 0.25f) * (1f - t * 0.65f);
                float raw = (osc * (1f - noiseMix) + noise * noiseMix) * env * gain;
                buffer[i] = SoftLimit(raw);
            }

            return buffer;
        }

        private static float[] SynthesizeSweepNoise(
            int sampleRate,
            float duration,
            float startFreq,
            float endFreq,
            float toneGain,
            float noiseGain,
            ref uint rng)
        {
            int length = Mathf.Max(64, Mathf.RoundToInt(sampleRate * duration));
            var buffer = new float[length];
            double phase = 0.0;
            float lp = 0f;
            float invLen = 1f / length;

            for (int i = 0; i < length; i++)
            {
                float t = i * invLen;
                float freq = Mathf.Lerp(startFreq, endFreq, t);
                phase += (freq / sampleRate) * (Math.PI * 2.0);
                float osc = (float)Math.Sin(phase) * toneGain;

                float alpha = Mathf.Clamp(0.08f + (1f - t) * 0.35f, 0.04f, 0.6f);
                lp += alpha * (NextSignedFloat(ref rng) - lp);
                float env = Envelope(t, 0.04f, 0.18f) * (float)Math.Pow(1f - t, 1.35);
                buffer[i] = SoftLimit((osc + lp * noiseGain) * env);
            }

            return buffer;
        }

        private static float[] SynthesizeArpeggio(int sampleRate, float duration, float[] notes, float gain)
        {
            int length = Mathf.Max(64, Mathf.RoundToInt(sampleRate * duration));
            var buffer = new float[length];
            int noteCount = notes.Length;
            float seg = 1f / noteCount;
            double phase = 0.0;
            float invLen = 1f / length;

            for (int i = 0; i < length; i++)
            {
                float t = i * invLen;
                int idx = Mathf.Min(noteCount - 1, (int)(t / seg));
                float localT = (t - idx * seg) / seg;
                float freq = notes[idx];
                phase += (freq / sampleRate) * (Math.PI * 2.0);
                float osc = (float)(Math.Sin(phase) + 0.32 * Math.Sin(phase * 2.0));
                float noteEnv = Envelope(localT, 0.08f, 0.35f) * (1f - localT * 0.4f);
                float masterEnv = Envelope(t, 0.03f, 0.12f);
                buffer[i] = SoftLimit(osc * noteEnv * masterEnv * gain * 0.72f);
            }

            return buffer;
        }

        private static float[] SynthesizeAmbientDrone(int sampleRate, float duration)
        {
            // Seamless integer-cycle D-minor drone loop (D2=73.4, A2=110, F3=174.6 rounded to cycle multiples).
            int length = Mathf.Max(512, Mathf.RoundToInt(sampleRate * duration));
            var buffer = new float[length];
            double twoPi = Math.PI * 2.0;

            double c1 = Math.Round(73.42 * duration);
            double c2 = Math.Round(110.0 * duration);
            double c3 = Math.Round(174.61 * duration);
            double lfo = 2.0;

            for (int i = 0; i < length; i++)
            {
                double u = i / (double)length;
                double breathe = 0.68 + 0.32 * Math.Sin(twoPi * lfo * u);
                double s =
                    0.46 * Math.Sin(twoPi * c1 * u) +
                    0.34 * Math.Sin(twoPi * c2 * u) +
                    0.20 * Math.Sin(twoPi * c3 * u) * breathe;
                buffer[i] = SoftLimit((float)(s * 0.42));
            }

            return buffer;
        }

        private static float[] SynthesizeCombatPulse(int sampleRate, float duration)
        {
            // Seamless rhythmic D-minor battle pulse (120 BPM over 2.0s = 4 beats).
            int length = Mathf.Max(512, Mathf.RoundToInt(sampleRate * duration));
            var buffer = new float[length];
            double twoPi = Math.PI * 2.0;

            double bassCycles = Math.Round(73.42 * duration);
            double fifthCycles = Math.Round(110.0 * duration);
            double leadCycles = Math.Round(220.0 * duration);

            for (int i = 0; i < length; i++)
            {
                double u = i / (double)length;
                double beatPos = (u * 4.0) % 1.0;
                double eighthPos = (u * 8.0) % 1.0;
                double kickEnv = Math.Exp(-beatPos * 9.0);
                double pulseEnv = Math.Exp(-eighthPos * 6.5);

                double kick = Math.Sin(twoPi * (55.0 * duration) * u + kickEnv * 1.4) * kickEnv * 0.48;
                double bass = Math.Sin(twoPi * bassCycles * u) * (0.28 + 0.25 * pulseEnv);
                double fifth = Math.Sin(twoPi * fifthCycles * u) * 0.16 * pulseEnv;
                double lead = Math.Sin(twoPi * leadCycles * u) * 0.08 * pulseEnv;
                buffer[i] = SoftLimit((float)((kick + bass + fifth + lead) * 0.72));
            }

            return buffer;
        }

        private static float Envelope(float t, float attack, float release)
        {
            if (t < attack)
            {
                return attack > 0f ? Mathf.Clamp01(t / attack) : 1f;
            }
            if (t > 1f - release)
            {
                return release > 0f ? Mathf.Clamp01((1f - t) / release) : 1f;
            }
            return 1f;
        }

        private static float SoftLimit(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value))
            {
                return 0f;
            }
            return Mathf.Clamp((float)Math.Tanh(value * 1.2), -0.98f, 0.98f);
        }

        private static float NextSignedFloat(ref uint state)
        {
            // xorshift32 deterministic noise
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return ((state & 0x00FFFFFFu) / 8388607.5f) - 1f;
        }
    }
}
