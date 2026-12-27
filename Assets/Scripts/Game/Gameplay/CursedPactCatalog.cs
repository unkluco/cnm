using System;
using System.Collections.Generic;
using LightSouls.Combat.Stats;
using LightSouls.Common;
using LightSouls.Common.Localization;
using UnityEngine;

namespace LightSouls.Game.Gameplay
{
    public sealed class CursedPactDefinition
    {
        public CursedPactId Id { get; }
        public string TitleKey { get; }
        public string BoonKey { get; }
        public string CurseKey { get; }
        public string FallbackTitle { get; }
        public string FallbackBoon { get; }
        public string FallbackCurse { get; }
        public Color Accent { get; }
        public IReadOnlyList<StatModifier> Modifiers { get; }

        public CursedPactDefinition(
            CursedPactId id,
            string titleKey,
            string boonKey,
            string curseKey,
            string fallbackTitle,
            string fallbackBoon,
            string fallbackCurse,
            Color accent,
            StatModifier[] modifiers)
        {
            Id = id;
            TitleKey = titleKey;
            BoonKey = boonKey;
            CurseKey = curseKey;
            FallbackTitle = fallbackTitle;
            FallbackBoon = fallbackBoon;
            FallbackCurse = fallbackCurse;
            Accent = accent;
            Modifiers = modifiers ?? Array.Empty<StatModifier>();
        }

        public string GetLocalizedTitle() => LocalizationService.Get(TitleKey, FallbackTitle);
        public string GetLocalizedBoon() => LocalizationService.Get(BoonKey, FallbackBoon);
        public string GetLocalizedCurse() => LocalizationService.Get(CurseKey, FallbackCurse);
    }

    public static class CursedPactCatalog
    {
        private static readonly CursedPactDefinition[] _all =
        {
            new CursedPactDefinition(
                CursedPactId.BloodInk,
                "pact.blood_ink.title",
                "pact.blood_ink.boon",
                "pact.blood_ink.curse",
                "Khế Ước Mực Máu",
                "+28% sát thương gây ra",
                "+18% sát thương nhận vào",
                new Color(0.86f, 0.24f, 0.26f, 1f),
                new[]
                {
                    new StatModifier(StatType.DamageDealt, 1.28f),
                    new StatModifier(StatType.DamageTaken, 1.18f)
                }),
            new CursedPactDefinition(
                CursedPactId.PhantomStep,
                "pact.phantom_step.title",
                "pact.phantom_step.boon",
                "pact.phantom_step.curse",
                "Bước Chân U Ảnh",
                "-28% hồi lướt, +22% quãng lướt",
                "+15% sát thương nhận vào",
                new Color(0.45f, 0.72f, 0.96f, 1f),
                new[]
                {
                    new StatModifier(StatType.DashCooldown, 0.72f),
                    new StatModifier(StatType.DashDistance, 1.22f),
                    new StatModifier(StatType.DamageTaken, 1.15f)
                }),
            new CursedPactDefinition(
                CursedPactId.FrenziedChain,
                "pact.frenzied_chain.title",
                "pact.frenzied_chain.boon",
                "pact.frenzied_chain.curse",
                "Xiềng Xích Cuồng Nộ",
                "-20% hồi đòn, +12% sát thương",
                "-10% tốc độ chạy",
                new Color(0.95f, 0.62f, 0.22f, 1f),
                new[]
                {
                    new StatModifier(StatType.AttackCooldown, 0.80f),
                    new StatModifier(StatType.DamageDealt, 1.12f),
                    new StatModifier(StatType.MoveSpeed, 0.90f)
                }),
            new CursedPactDefinition(
                CursedPactId.GeoRebound,
                "pact.geo_rebound.title",
                "pact.geo_rebound.boon",
                "pact.geo_rebound.curse",
                "Địa Phản Hộ Thể",
                "+15% sát thương, -50% sát thương gai/dung nham",
                "+22% hồi lướt",
                new Color(0.48f, 0.80f, 0.56f, 1f),
                new[]
                {
                    new StatModifier(StatType.DamageDealt, 1.15f),
                    new StatModifier(StatType.SpikeDamage, 0.50f),
                    new StatModifier(StatType.LavaDamage, 0.50f),
                    new StatModifier(StatType.DashCooldown, 1.22f)
                }),
            new CursedPactDefinition(
                CursedPactId.SoulSurge,
                "pact.soul_surge.title",
                "pact.soul_surge.boon",
                "pact.soul_surge.curse",
                "Triều Dâng Linh Hồn",
                "-14% hồi đòn, +16% tốc độ chạy",
                "+12% sát thương nhận vào",
                new Color(0.76f, 0.48f, 0.96f, 1f),
                new[]
                {
                    new StatModifier(StatType.AttackCooldown, 0.86f),
                    new StatModifier(StatType.MoveSpeed, 1.16f),
                    new StatModifier(StatType.DamageTaken, 1.12f)
                }),
            new CursedPactDefinition(
                CursedPactId.GlassOpening,
                "pact.glass_opening.title",
                "pact.glass_opening.boon",
                "pact.glass_opening.curse",
                "Khai Nhãn Pha Lê",
                "+38% sát thương gây ra",
                "+30% sát thương nhận vào",
                new Color(0.95f, 0.82f, 0.36f, 1f),
                new[]
                {
                    new StatModifier(StatType.DamageDealt, 1.38f),
                    new StatModifier(StatType.DamageTaken, 1.30f)
                })
        };

        private static readonly DepthCurseId[] _depthCursePool =
        {
            DepthCurseId.VolatileFoes,
            DepthCurseId.TorchlightShroud,
            DepthCurseId.BloodlustDungeon
        };

        public static IReadOnlyList<CursedPactDefinition> All => _all;

        public static CursedPactDefinition Get(CursedPactId id)
        {
            for (int i = 0; i < _all.Length; i++)
            {
                if (_all[i].Id == id)
                {
                    return _all[i];
                }
            }
            return _all[0];
        }

        public static IReadOnlyList<CursedPactDefinition> RollOffers(int seed, int maxCount = 3)
        {
            if (maxCount <= 0)
            {
                return Array.Empty<CursedPactDefinition>();
            }

            var candidates = new List<CursedPactDefinition>(_all.Length);
            for (int i = 0; i < _all.Length; i++)
            {
                if (!RunPactState.HasPact(_all[i].Id))
                {
                    candidates.Add(_all[i]);
                }
            }

            if (candidates.Count == 0)
            {
                return Array.Empty<CursedPactDefinition>();
            }

            var rng = new System.Random(seed);
            for (int i = candidates.Count - 1; i > 0; i--)
            {
                int j = rng.Next(0, i + 1);
                CursedPactDefinition tmp = candidates[i];
                candidates[i] = candidates[j];
                candidates[j] = tmp;
            }

            int take = Mathf.Min(maxCount, candidates.Count);
            if (take == candidates.Count)
            {
                return candidates;
            }

            var offers = new List<CursedPactDefinition>(take);
            for (int i = 0; i < take; i++)
            {
                offers.Add(candidates[i]);
            }
            return offers;
        }

        public static DepthCurseId RollDepthCurse(int seed)
        {
            var rng = new System.Random(seed);
            int index = rng.Next(0, _depthCursePool.Length);
            return _depthCursePool[index];
        }

        public static string GetDepthCurseTitle(DepthCurseId curse)
        {
            switch (curse)
            {
                case DepthCurseId.VolatileFoes:
                    return LocalizationService.Get("curse.volatile_foes.title", "Bạo Liệt Quái Vật");
                case DepthCurseId.TorchlightShroud:
                    return LocalizationService.Get("curse.torchlight_shroud.title", "Màn Đêm Hấp Hối");
                case DepthCurseId.BloodlustDungeon:
                    return LocalizationService.Get("curse.bloodlust_dungeon.title", "Hầm Ngục Khát Máu");
                default:
                    return string.Empty;
            }
        }

        public static string GetDepthCurseDesc(DepthCurseId curse)
        {
            switch (curse)
            {
                case DepthCurseId.VolatileFoes:
                    return LocalizationService.Get("curse.volatile_foes.desc", "Quái chết phát nổ sau 0.45s (bán kính 2.4m).");
                case DepthCurseId.TorchlightShroud:
                    return LocalizationService.Get("curse.torchlight_shroud.desc", "Ánh sáng yếu dần và sương mù dày hơn.");
                case DepthCurseId.BloodlustDungeon:
                    return LocalizationService.Get("curse.bloodlust_dungeon.desc", "Quái di chuyển nhanh hơn 18%.");
                default:
                    return string.Empty;
            }
        }
    }
}
