using System;
using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Combat.Juice
{
    public enum HapticPattern
    {
        LightTap = 0,
        MediumImpact = 1,
        HeavyClash = 2,
        PerfectInk = 3,
        PersonalSigil = 4
    }

    /// <summary>
    /// Zero-plugin opt-in mobile haptic feedback facade.
    /// Strict no-op on Desktop, Editor, and Batchmode.
    /// </summary>
    public static class MobileHapticFeedback
    {
        public const float MinIntervalSeconds = 0.04f;
        private static float _lastTriggerTime = -999f;

#if UNITY_ANDROID && !UNITY_EDITOR
        private static bool _androidInitAttempted;
        private static AndroidJavaObject _vibrator;
        private static AndroidJavaClass _vibrationEffectClass;
        private static int _sdkVersion;
#endif

        public static bool IsSupportedPlatform
        {
            get
            {
                if (Application.isBatchMode)
                {
                    return false;
                }
#if UNITY_ANDROID && !UNITY_EDITOR
                return true;
#elif UNITY_IOS && !UNITY_EDITOR
                return true;
#else
                return false;
#endif
            }
        }

        public static int TotalTriggeredCount { get; private set; }
        public static HapticPattern LastRequestedPattern { get; private set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            ResetForTests();
        }

        public static void ResetForTests()
        {
            _lastTriggerTime = -999f;
            TotalTriggeredCount = 0;
            LastRequestedPattern = HapticPattern.LightTap;
        }

        public static long GetPatternDurationMs(HapticPattern pattern)
        {
            switch (pattern)
            {
                case HapticPattern.LightTap: return 12L;
                case HapticPattern.MediumImpact: return 24L;
                case HapticPattern.HeavyClash: return 42L;
                case HapticPattern.PerfectInk: return 28L;
                case HapticPattern.PersonalSigil: return 55L;
                default: return 16L;
            }
        }

        public static int GetPatternAmplitude(HapticPattern pattern)
        {
            switch (pattern)
            {
                case HapticPattern.LightTap: return 60;
                case HapticPattern.MediumImpact: return 130;
                case HapticPattern.HeavyClash: return 220;
                case HapticPattern.PerfectInk: return 170;
                case HapticPattern.PersonalSigil: return 255;
                default: return 100;
            }
        }

        public static bool TryTrigger(HapticPattern pattern, float? explicitTime = null)
        {
            LastRequestedPattern = pattern;
            if (!GameSettings.VibrationEnabled || !IsSupportedPlatform)
            {
                return false;
            }

            float now = explicitTime.HasValue ? explicitTime.Value : Time.unscaledTime;
            if (now - _lastTriggerTime < MinIntervalSeconds)
            {
                return false;
            }

            _lastTriggerTime = now;
            long ms = GetPatternDurationMs(pattern);
            int amplitude = GetPatternAmplitude(pattern);

#if UNITY_ANDROID && !UNITY_EDITOR
            TriggerAndroid(ms, amplitude);
#elif UNITY_IOS && !UNITY_EDITOR
            Handheld.Vibrate();
#endif
            TotalTriggeredCount++;
            return true;
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private static void TriggerAndroid(long durationMs, int amplitude)
        {
            try
            {
                if (!_androidInitAttempted)
                {
                    _androidInitAttempted = true;
                    using var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                    using var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                    if (activity != null)
                    {
                        _vibrator = activity.Call<AndroidJavaObject>("getSystemService", "vibrator");
                    }
                    using var version = new AndroidJavaClass("android.os.Build$VERSION");
                    _sdkVersion = version.GetStatic<int>("SDK_INT");
                    if (_sdkVersion >= 26)
                    {
                        _vibrationEffectClass = new AndroidJavaClass("android.os.VibrationEffect");
                    }
                }

                if (_vibrator == null)
                {
                    return;
                }

                if (_sdkVersion >= 26 && _vibrationEffectClass != null)
                {
                    using var effect = _vibrationEffectClass.CallStatic<AndroidJavaObject>(
                        "createOneShot", durationMs, Mathf.Clamp(amplitude, 1, 255));
                    _vibrator.Call("vibrate", effect);
                }
                else
                {
                    _vibrator.Call("vibrate", durationMs);
                }
            }
            catch (Exception)
            {
                // Device lacks vibrator permission or service; remain silent.
            }
        }
#endif
    }
}
