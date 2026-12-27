using UnityEngine;

namespace LightSouls.Combat.Runes
{
    public readonly struct PerfectInkResult
    {
        public readonly bool IsPerfect;
        public readonly float CosineScore;
        public readonly float DamageMultiplier;
        public readonly float AreaScaleMultiplier;
        public readonly float CooldownMultiplier;
        public readonly float SoulLightGain;

        public PerfectInkResult(
            bool isPerfect,
            float cosineScore,
            float damageMultiplier,
            float areaScaleMultiplier,
            float cooldownMultiplier,
            float soulLightGain)
        {
            IsPerfect = isPerfect;
            CosineScore = cosineScore;
            DamageMultiplier = damageMultiplier;
            AreaScaleMultiplier = areaScaleMultiplier;
            CooldownMultiplier = cooldownMultiplier;
            SoulLightGain = soulLightGain;
        }
    }

    /// <summary>Evaluates whether a recognized rune stroke qualifies as Perfect Ink and builds an empowered skill copy.</summary>
    public static class PerfectInkEvaluator
    {
        public const float PerfectThreshold = 0.93f;
        public const float DamageMultiplier = 1.25f;
        public const float ScaleMultiplier = 1.25f;
        public const float CooldownRefundRatio = 0.35f;
        public const float SoulLightBonus = 18f;

        public static PerfectInkResult Evaluate(float cosineScore)
        {
            if (float.IsNaN(cosineScore) || float.IsInfinity(cosineScore))
            {
                return new PerfectInkResult(false, 0f, 1f, 1f, 1f, 0f);
            }

            if (cosineScore >= PerfectThreshold)
            {
                return new PerfectInkResult(
                    true,
                    cosineScore,
                    DamageMultiplier,
                    ScaleMultiplier,
                    1f - CooldownRefundRatio,
                    SoulLightBonus);
            }

            return new PerfectInkResult(false, cosineScore, 1f, 1f, 1f, 0f);
        }

        public static PerfectInkResult Evaluate(RuneMatch match)
        {
            if (!match.Accepted)
            {
                return new PerfectInkResult(false, 0f, 1f, 1f, 1f, 0f);
            }

            return Evaluate(match.Score);
        }

        public static RuneSkill CreateEmpoweredSkill(RuneSkill skill, PerfectInkResult result)
        {
            if (skill == null || !result.IsPerfect)
            {
                return skill;
            }

            float rangeScale = skill.RangeScale * (skill.Form == RuneForm.Weapon ? 1f : result.AreaScaleMultiplier);
            return new RuneSkill(
                skill.Glyph,
                skill.Name,
                skill.Form,
                skill.Cooldown,
                skill.DamageScale * result.DamageMultiplier,
                rangeScale,
                skill.Area * result.AreaScaleMultiplier,
                skill.Arc,
                skill.ExtraHits,
                skill.Spread,
                skill.PierceBonus,
                skill.Effect,
                skill.Power,
                skill.Duration,
                skill.Basic);
        }
    }
}
