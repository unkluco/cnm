using System;
using UnityEngine;

namespace LightSouls.Combat.Juice
{
    /// <summary>
    /// PlayerPrefs-backed accessibility and tuning settings for combat juice effects.
    /// </summary>
    public static class CombatJuiceSettings
    {
        private const string ReduceScreenShakeKey = "juice.reduceScreenShake";
        private const string ShakeIntensityKey = "juice.shakeIntensity";
        private const string HitStopEnabledKey = "juice.hitStopEnabled";

        public static bool ReduceScreenShake { get; private set; }
        public static float ShakeIntensity { get; private set; } = 1f;
        public static bool HitStopEnabled { get; private set; } = true;

        public static event Action Changed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Initialize()
        {
            Changed = null;
            ReduceScreenShake = PlayerPrefs.GetInt(ReduceScreenShakeKey, 0) == 1;
            ShakeIntensity = ClampIntensity(PlayerPrefs.GetFloat(ShakeIntensityKey, 1f));
            HitStopEnabled = PlayerPrefs.GetInt(HitStopEnabledKey, 1) == 1;
        }

        public static void SetReduceScreenShake(bool value)
        {
            ReduceScreenShake = value;
            PlayerPrefs.SetInt(ReduceScreenShakeKey, value ? 1 : 0);
            Changed?.Invoke();
        }

        public static void SetShakeIntensity(float value)
        {
            ShakeIntensity = ClampIntensity(value);
            PlayerPrefs.SetFloat(ShakeIntensityKey, ShakeIntensity);
            Changed?.Invoke();
        }

        public static void SetHitStopEnabled(bool value)
        {
            HitStopEnabled = value;
            PlayerPrefs.SetInt(HitStopEnabledKey, value ? 1 : 0);
            Changed?.Invoke();
        }

        public static void Save() => PlayerPrefs.Save();

        /// <summary>
        /// Resets in-memory state and listeners without touching unrelated PlayerPrefs keys.
        /// </summary>
        public static void ResetForTests()
        {
            ReduceScreenShake = false;
            ShakeIntensity = 1f;
            HitStopEnabled = true;
            Changed = null;
        }

        private static float ClampIntensity(float value)
        {
            return float.IsNaN(value) ? 0f : Mathf.Clamp01(value);
        }
    }
}
