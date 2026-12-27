using LightSouls.Combat.Director;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Runes;
using LightSouls.Common.Localization;
using UnityEngine;

namespace LightSouls.Combat.Bosses
{
    public enum BossAdaptationTraitId
    {
        None = 0,
        AshCarapace = 1,
        FrostMirror = 2,
        StormGrounder = 3,
        DashHunter = 4,
        CloseQuartersThorns = 5,
        RangedAegis = 6,
        GlyphNullifier = 7
    }

    /// <summary>
    /// Transparent boss adaptation pairing a bounded resistance/counter-behavior
    /// with an explicit counterplay weakness shown directly on BossEncounterHud.
    /// </summary>
    public sealed class BossAdaptationSpec
    {
        public const float MinResistanceMultiplier = 0.70f;
        public const float DefaultWeaknessMultiplier = 1.35f;

        public BossAdaptationTraitId Id { get; }
        public string NameKey { get; }
        public string FallbackName { get; }
        public string ResistanceKey { get; }
        public string FallbackResistance { get; }
        public string WeaknessKey { get; }
        public string FallbackWeakness { get; }
        public Color AccentColor { get; }
        public float ResistanceMultiplier { get; }
        public float WeaknessMultiplier { get; }
        public CombatVfxElement AdaptedElement { get; }
        public RuneGlyph AdaptedGlyph { get; }
        public bool WeakToRuneClash { get; }
        public bool WeakToThermalShatter { get; }
        public bool WeakToWallSlam { get; }
        public bool WeakToPillarStagger { get; }
        public bool WeakToRanged { get; }
        public bool WeakToMelee { get; }
        public bool WeakToDifferentGlyph { get; }

        public BossAdaptationSpec(
            BossAdaptationTraitId id,
            string nameKey,
            string fallbackName,
            string resistanceKey,
            string fallbackResistance,
            string weaknessKey,
            string fallbackWeakness,
            Color accentColor,
            float resistanceMultiplier,
            float weaknessMultiplier = DefaultWeaknessMultiplier,
            CombatVfxElement adaptedElement = CombatVfxElement.Steel,
            RuneGlyph adaptedGlyph = RuneGlyph.Slash,
            bool weakToRuneClash = false,
            bool weakToThermalShatter = false,
            bool weakToWallSlam = false,
            bool weakToPillarStagger = false,
            bool weakToRanged = false,
            bool weakToMelee = false,
            bool weakToDifferentGlyph = false)
        {
            Id = id;
            NameKey = nameKey;
            FallbackName = fallbackName;
            ResistanceKey = resistanceKey;
            FallbackResistance = fallbackResistance;
            WeaknessKey = weaknessKey;
            FallbackWeakness = fallbackWeakness;
            AccentColor = accentColor;
            ResistanceMultiplier = Mathf.Clamp(resistanceMultiplier, MinResistanceMultiplier, 1f);
            WeaknessMultiplier = Mathf.Max(1.1f, weaknessMultiplier);
            AdaptedElement = adaptedElement;
            AdaptedGlyph = adaptedGlyph;
            WeakToRuneClash = weakToRuneClash;
            WeakToThermalShatter = weakToThermalShatter;
            WeakToWallSlam = weakToWallSlam;
            WeakToPillarStagger = weakToPillarStagger;
            WeakToRanged = weakToRanged;
            WeakToMelee = weakToMelee;
            WeakToDifferentGlyph = weakToDifferentGlyph;
        }

        public string GetLocalizedName() => LocalizationService.Get(NameKey, FallbackName);
        public string GetLocalizedResistance() => LocalizationService.Get(ResistanceKey, FallbackResistance);
        public string GetLocalizedWeakness() => LocalizationService.Get(WeaknessKey, FallbackWeakness);

        public string GetLocalizedHudLine()
        {
            string format = LocalizationService.Get("boss.adapt.hud_format", "{0}: {1} · Điểm yếu: {2}");
            return string.Format(format, GetLocalizedName(), GetLocalizedResistance(), GetLocalizedWeakness());
        }
    }

    public static class BossAdaptationSelector
    {
        public static BossAdaptationSpec Select(in PlayerHabitSnapshot snapshot, int dungeonOrAscensionDepth, bool isAscensionMode)
        {
            if (!isAscensionMode && dungeonOrAscensionDepth < 2)
            {
                return null;
            }

            if (snapshot.TotalSamples < 3)
            {
                if (isAscensionMode && dungeonOrAscensionDepth >= 3)
                {
                    BossAdaptationTraitId[] rotation =
                    {
                        BossAdaptationTraitId.AshCarapace,
                        BossAdaptationTraitId.DashHunter,
                        BossAdaptationTraitId.FrostMirror,
                        BossAdaptationTraitId.StormGrounder,
                        BossAdaptationTraitId.CloseQuartersThorns,
                        BossAdaptationTraitId.RangedAegis
                    };
                    int idx = Mathf.Abs(dungeonOrAscensionDepth) % rotation.Length;
                    return CreateSpec(rotation[idx]);
                }
                return null;
            }

            float bestScore = 0f;
            BossAdaptationTraitId bestTrait = BossAdaptationTraitId.None;
            RuneGlyph adaptedGlyph = snapshot.DominantGlyph;

            if (snapshot.FireShare >= 0.50f && snapshot.FireShare > bestScore)
            {
                bestScore = snapshot.FireShare;
                bestTrait = BossAdaptationTraitId.AshCarapace;
            }
            if (snapshot.FrostShare >= 0.50f && snapshot.FrostShare > bestScore)
            {
                bestScore = snapshot.FrostShare;
                bestTrait = BossAdaptationTraitId.FrostMirror;
            }
            if (snapshot.StormShare >= 0.50f && snapshot.StormShare > bestScore)
            {
                bestScore = snapshot.StormShare;
                bestTrait = BossAdaptationTraitId.StormGrounder;
            }
            if (snapshot.DashHabitScore >= 0.45f)
            {
                float dashRank = snapshot.DashHabitScore + 0.12f;
                if (dashRank > bestScore)
                {
                    bestScore = dashRank;
                    bestTrait = BossAdaptationTraitId.DashHunter;
                }
            }
            if (snapshot.GlyphSampleCount >= 4 && snapshot.RepeatedGlyphRatio >= 0.55f)
            {
                float glyphRank = snapshot.RepeatedGlyphRatio + 0.08f;
                if (glyphRank > bestScore)
                {
                    bestScore = glyphRank;
                    bestTrait = BossAdaptationTraitId.GlyphNullifier;
                }
            }
            if (snapshot.MeleeCount + snapshot.RangedCount >= 3)
            {
                if (snapshot.MeleeShare >= 0.72f && snapshot.MeleeShare > bestScore)
                {
                    bestScore = snapshot.MeleeShare;
                    bestTrait = BossAdaptationTraitId.CloseQuartersThorns;
                }
                else if (snapshot.RangedShare >= 0.72f && snapshot.RangedShare > bestScore)
                {
                    bestScore = snapshot.RangedShare;
                    bestTrait = BossAdaptationTraitId.RangedAegis;
                }
            }

            if (bestTrait == BossAdaptationTraitId.None)
            {
                if (isAscensionMode)
                {
                    return CreateSpec(BossAdaptationTraitId.DashHunter);
                }
                return null;
            }

            return CreateSpec(bestTrait, adaptedGlyph);
        }

        public static BossAdaptationSpec CreateSpec(BossAdaptationTraitId id, RuneGlyph adaptedGlyph = RuneGlyph.Slash)
        {
            switch (id)
            {
                case BossAdaptationTraitId.AshCarapace:
                    return new BossAdaptationSpec(
                        id,
                        "boss.adapt.ash_carapace.name", "Giáp Tro Tàn",
                        "boss.adapt.ash_carapace.res", "-25% sát thương Bỏng/Lửa",
                        "boss.adapt.ash_carapace.weak", "+35% khi Phá Ấn / Sốc Nhiệt",
                        new Color(1f, 0.46f, 0.18f, 1f),
                        resistanceMultiplier: 0.75f,
                        weaknessMultiplier: 1.35f,
                        adaptedElement: CombatVfxElement.Ember,
                        weakToRuneClash: true,
                        weakToThermalShatter: true);

                case BossAdaptationTraitId.FrostMirror:
                    return new BossAdaptationSpec(
                        id,
                        "boss.adapt.frost_mirror.name", "Kính Hàn Băng",
                        "boss.adapt.frost_mirror.res", "-25% sát thương Băng",
                        "boss.adapt.frost_mirror.weak", "+35% khi Sốc Nhiệt / Đâm Sập Cột",
                        new Color(0.32f, 0.82f, 1f, 1f),
                        resistanceMultiplier: 0.75f,
                        weaknessMultiplier: 1.35f,
                        adaptedElement: CombatVfxElement.Frost,
                        weakToThermalShatter: true,
                        weakToPillarStagger: true);

                case BossAdaptationTraitId.StormGrounder:
                    return new BossAdaptationSpec(
                        id,
                        "boss.adapt.storm_grounder.name", "Trụ Dẫn Lôi",
                        "boss.adapt.storm_grounder.res", "-25% sát thương Sét",
                        "boss.adapt.storm_grounder.weak", "+35% khi Nghiền Vách / Phá Ấn",
                        new Color(1f, 0.85f, 0.25f, 1f),
                        resistanceMultiplier: 0.75f,
                        weaknessMultiplier: 1.35f,
                        adaptedElement: CombatVfxElement.Storm,
                        weakToRuneClash: true,
                        weakToWallSlam: true);

                case BossAdaptationTraitId.DashHunter:
                    return new BossAdaptationSpec(
                        id,
                        "boss.adapt.dash_hunter.name", "Thợ Săn Lướt",
                        "boss.adapt.dash_hunter.res", "Bẫy trì hoãn sau hướng lướt",
                        "boss.adapt.dash_hunter.weak", "+35% khi Nghiền Vách / Đâm Sập Cột",
                        new Color(0.92f, 0.34f, 0.56f, 1f),
                        resistanceMultiplier: 1.0f,
                        weaknessMultiplier: 1.35f,
                        weakToWallSlam: true,
                        weakToPillarStagger: true);

                case BossAdaptationTraitId.CloseQuartersThorns:
                    return new BossAdaptationSpec(
                        id,
                        "boss.adapt.close_thorns.name", "Giáp Gai Cận Chiến",
                        "boss.adapt.close_thorns.res", "-20% sát thương Cận chiến",
                        "boss.adapt.close_thorns.weak", "+35% Tầm xa / Phá Ấn",
                        new Color(0.84f, 0.62f, 0.26f, 1f),
                        resistanceMultiplier: 0.80f,
                        weaknessMultiplier: 1.35f,
                        weakToRuneClash: true,
                        weakToRanged: true);

                case BossAdaptationTraitId.RangedAegis:
                    return new BossAdaptationSpec(
                        id,
                        "boss.adapt.ranged_aegis.name", "Khiên Phản Xạ",
                        "boss.adapt.ranged_aegis.res", "-25% sát thương Tầm xa",
                        "boss.adapt.ranged_aegis.weak", "+35% Cận chiến / Phá Ấn",
                        new Color(0.46f, 0.66f, 0.98f, 1f),
                        resistanceMultiplier: 0.75f,
                        weaknessMultiplier: 1.35f,
                        weakToRuneClash: true,
                        weakToMelee: true);

                case BossAdaptationTraitId.GlyphNullifier:
                    return new BossAdaptationSpec(
                        id,
                        "boss.adapt.glyph_nullifier.name", "Ấn Phản Ngữ",
                        "boss.adapt.glyph_nullifier.res", "-25% sát thương Cổ ngữ lặp",
                        "boss.adapt.glyph_nullifier.weak", "+35% Cổ ngữ khác / Phá Ấn",
                        new Color(0.76f, 0.42f, 0.98f, 1f),
                        resistanceMultiplier: 0.75f,
                        weaknessMultiplier: 1.35f,
                        adaptedGlyph: adaptedGlyph,
                        weakToRuneClash: true,
                        weakToDifferentGlyph: true);

                default:
                    return null;
            }
        }
    }
}
