using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LightSouls.Combat.Runes
{
    public enum RuneResonanceKind
    {
        None = 0,
        VortexCremation = 1,
        FrostShock = 2,
        BastionCrush = 3,
        ShatterExpose = 4
    }

    public readonly struct RuneResonanceResult
    {
        public readonly RuneResonanceKind Kind;
        public readonly float DamageMultiplier;
        public readonly string LocalizationKey;
        public readonly string FallbackLabel;

        public RuneResonanceResult(RuneResonanceKind kind, float damageMultiplier, string localizationKey, string fallbackLabel)
        {
            Kind = kind;
            DamageMultiplier = damageMultiplier;
            LocalizationKey = localizationKey;
            FallbackLabel = fallbackLabel;
        }
    }

    /// <summary>Tracks consecutive rune casts per attacker to trigger 2-stroke resonance bonuses.</summary>
    public static class RuneResonanceTracker
    {
        public const float ResonanceWindowSeconds = 2.5f;

        private readonly struct PriorCast
        {
            public readonly RuneEffect Effect;
            public readonly RuneForm Form;
            public readonly float Timestamp;

            public PriorCast(RuneEffect effect, RuneForm form, float timestamp)
            {
                Effect = effect;
                Form = form;
                Timestamp = timestamp;
            }
        }

        private static readonly Dictionary<int, PriorCast> PriorCasts = new Dictionary<int, PriorCast>(8);
        private static bool _sceneHooked;

        public static event Action<GameObject, RuneResonanceResult> ResonanceTriggered;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void OnSubsystemRegistration()
        {
            ResonanceTriggered = null;
            ResetState();
            EnsureSceneHook();
        }

        private static void EnsureSceneHook()
        {
            if (_sceneHooked) return;
            _sceneHooked = true;
            SceneManager.sceneUnloaded -= HandleSceneUnloaded;
            SceneManager.sceneUnloaded += HandleSceneUnloaded;
        }

        private static void HandleSceneUnloaded(Scene scene)
        {
            ResetState();
        }

        public static void ResetState()
        {
            PriorCasts.Clear();
        }

        public static RuneResonanceResult MatchPair(RuneEffect firstEffect, RuneForm firstForm, RuneEffect secondEffect, RuneForm secondForm)
        {
            if (firstEffect == RuneEffect.Pull &&
                (secondEffect == RuneEffect.Burn || secondForm == RuneForm.Nova || secondForm == RuneForm.TargetBurst))
            {
                return new RuneResonanceResult(RuneResonanceKind.VortexCremation, 1.22f,
                    "combat.resonance.vortex_cremation", "HỢP ẤN: HỎA XOÁY!");
            }

            if ((firstEffect == RuneEffect.Freeze || firstEffect == RuneEffect.Slow) &&
                (secondEffect == RuneEffect.Burn || secondEffect == RuneEffect.Chain))
            {
                return new RuneResonanceResult(RuneResonanceKind.FrostShock, 1.25f,
                    "combat.resonance.frost_shock", "HỢP ẤN: SỐC NHIỆT LÔI!");
            }

            if (firstEffect == RuneEffect.Push &&
                (secondForm == RuneForm.StoneWall || secondForm == RuneForm.IceWall || secondForm == RuneForm.Lane))
            {
                return new RuneResonanceResult(RuneResonanceKind.BastionCrush, 1.20f,
                    "combat.resonance.bastion_crush", "HỢP ẤN: NGHIỀN PHÁ!");
            }

            if ((firstEffect == RuneEffect.Expose || firstEffect == RuneEffect.Stun) &&
                (secondForm == RuneForm.Sector || secondForm == RuneForm.Lane || secondForm == RuneForm.Nova))
            {
                return new RuneResonanceResult(RuneResonanceKind.ShatterExpose, 1.20f,
                    "combat.resonance.shatter_expose", "HỢP ẤN: ĐOẠT GIÁP!");
            }

            return default;
        }

        public static bool EvaluateAndRecord(GameObject attacker, RuneSkill skill, float now, out RuneResonanceResult result)
        {
            result = default;
            if (attacker == null || skill == null || skill.Form == RuneForm.Dash)
            {
                return false;
            }

            EnsureSceneHook();
            int id = attacker.GetEntityId().GetHashCode();
            if (PriorCasts.TryGetValue(id, out PriorCast prior) &&
                now >= prior.Timestamp &&
                now - prior.Timestamp <= ResonanceWindowSeconds)
            {
                RuneResonanceResult matched = MatchPair(prior.Effect, prior.Form, skill.Effect, skill.Form);
                if (matched.Kind != RuneResonanceKind.None)
                {
                    PriorCasts.Remove(id);
                    result = matched;
                    ResonanceTriggered?.Invoke(attacker, matched);
                    return true;
                }
            }

            PriorCasts[id] = new PriorCast(skill.Effect, skill.Form, now);
            return false;
        }
    }
}
