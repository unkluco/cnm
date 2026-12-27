using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Combat.Weapons
{
    public readonly struct SoulGemDefinition
    {
        public readonly SoulGemId Id;
        public readonly string NameKey;
        public readonly string FallbackName;
        public readonly string DescKey;
        public readonly string FallbackDesc;
        public readonly Color AccentColor;
        public readonly int ExtraHitsBonus;
        public readonly float SpreadBonus;
        public readonly float DamageMultiplier;
        public readonly float AftershockDelay;
        public readonly float AftershockDamageScale;
        public readonly float AftershockRadius;
        public readonly float PullRadius;
        public readonly float PullForce;
        public readonly int PierceBonus;
        public readonly float ExposeMultiplier;
        public readonly float ExposeDuration;
        public readonly float EmberDpsScale;
        public readonly float EmberDuration;
        public readonly float EmberRadius;
        public readonly float CooldownMultiplier;

        public SoulGemDefinition(
            SoulGemId id,
            string nameKey,
            string fallbackName,
            string descKey,
            string fallbackDesc,
            Color accentColor,
            int extraHitsBonus = 0,
            float spreadBonus = 0f,
            float damageMultiplier = 1f,
            float aftershockDelay = 0f,
            float aftershockDamageScale = 0f,
            float aftershockRadius = 0f,
            float pullRadius = 0f,
            float pullForce = 0f,
            int pierceBonus = 0,
            float exposeMultiplier = 1f,
            float exposeDuration = 0f,
            float emberDpsScale = 0f,
            float emberDuration = 0f,
            float emberRadius = 0f,
            float cooldownMultiplier = 1f)
        {
            Id = id;
            NameKey = nameKey;
            FallbackName = fallbackName;
            DescKey = descKey;
            FallbackDesc = fallbackDesc;
            AccentColor = accentColor;
            ExtraHitsBonus = extraHitsBonus;
            SpreadBonus = spreadBonus;
            DamageMultiplier = damageMultiplier;
            AftershockDelay = aftershockDelay;
            AftershockDamageScale = aftershockDamageScale;
            AftershockRadius = aftershockRadius;
            PullRadius = pullRadius;
            PullForce = pullForce;
            PierceBonus = pierceBonus;
            ExposeMultiplier = exposeMultiplier;
            ExposeDuration = exposeDuration;
            EmberDpsScale = emberDpsScale;
            EmberDuration = emberDuration;
            EmberRadius = emberRadius;
            CooldownMultiplier = cooldownMultiplier;
        }
    }

    /// <summary>Data-driven catalog of the 6 socketable Soul Gems that mutate weapon rune casts.</summary>
    public static class SoulGemCatalog
    {
        public static readonly SoulGemDefinition[] All =
        {
            new SoulGemDefinition(
                SoulGemId.Scatter,
                "soulgem.scatter.name", "Tán Xạ",
                "soulgem.scatter.desc", "+2 tia/nhát, mở góc tản đạn (-14% lực mỗi tia).",
                new Color32(250, 204, 112, 255),
                extraHitsBonus: 2,
                spreadBonus: 18f,
                damageMultiplier: 0.86f),
            new SoulGemDefinition(
                SoulGemId.Aftershock,
                "soulgem.aftershock.name", "Dư Chấn",
                "soulgem.aftershock.desc", "Kích nổ trễ sau 0.6s (42% sát thương, bán kính 2.2m).",
                new Color32(244, 128, 72, 255),
                aftershockDelay: 0.6f,
                aftershockDamageScale: 0.42f,
                aftershockRadius: 2.2f),
            new SoulGemDefinition(
                SoulGemId.VortexPull,
                "soulgem.vortex_pull.name", "Hút Tâm",
                "soulgem.vortex_pull.desc", "Hút quái thường trong bán kính 3.4m về tâm chiêu.",
                new Color32(158, 122, 245, 255),
                pullRadius: 3.4f,
                pullForce: 2.1f),
            new SoulGemDefinition(
                SoulGemId.ArmorPierce,
                "soulgem.armor_pierce.name", "Xuyên Giáp",
                "soulgem.armor_pierce.desc", "+2 xuyên mục tiêu và Phá Giáp (+15% sát thương nhận trong 3s).",
                new Color32(180, 224, 245, 255),
                pierceBonus: 2,
                exposeMultiplier: 1.15f,
                exposeDuration: 3.0f),
            new SoulGemDefinition(
                SoulGemId.LingeringEmber,
                "soulgem.lingering_ember.name", "Tàn Lửa Đọng",
                "soulgem.lingering_ember.desc", "Để lại vùng tro nóng 3s đốt cháy kẻ địch đứng trong vùng.",
                new Color32(255, 98, 48, 255),
                emberDpsScale: 0.25f,
                emberDuration: 3.0f,
                emberRadius: 2.2f),
            new SoulGemDefinition(
                SoulGemId.QuickSigil,
                "soulgem.quick_sigil.name", "Hồi Ấn Nhanh",
                "soulgem.quick_sigil.desc", "Giảm 20% thời gian hồi chiêu cổ ngữ.",
                new Color32(117, 232, 217, 255),
                cooldownMultiplier: 0.80f)
        };

        public static SoulGemDefinition Get(SoulGemId id)
        {
            int idx = (int)id;
            if (idx >= 0 && idx < All.Length)
            {
                return All[idx];
            }
            return All[0];
        }

        public static bool TryGet(SoulGemId id, out SoulGemDefinition definition)
        {
            int idx = (int)id;
            if (idx >= 0 && idx < All.Length)
            {
                definition = All[idx];
                return true;
            }
            definition = default;
            return false;
        }
    }
}
