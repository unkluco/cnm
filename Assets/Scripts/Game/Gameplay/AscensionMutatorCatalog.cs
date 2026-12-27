using System;
using System.Collections.Generic;
using LightSouls.Common;
using LightSouls.Common.Localization;
using UnityEngine;

namespace LightSouls.Game.Gameplay
{
    public sealed class AscensionMutatorDefinition
    {
        public AscensionMutatorId Id { get; }
        public string TitleKey { get; }
        public string DescKey { get; }
        public string FallbackTitle { get; }
        public string FallbackDesc { get; }
        public int HeatValue { get; }
        public float ScoreBonus { get; }
        public float MaterialBonus { get; }
        public int MaxStacks { get; }
        public int MinFloor { get; }
        public string ExclusionGroup { get; }
        public Color AccentColor { get; }
        public float EnemySpeedBonus { get; }
        public float SpikeDamageBonus { get; }
        public float SpikeRestScale { get; }
        public float ClashWindowReductionSeconds { get; }
        public float EnemyHpBonus { get; }
        public float EnemyDamageBonus { get; }
        public float EnemyRecoveryScale { get; }

        public AscensionMutatorDefinition(
            AscensionMutatorId id,
            string titleKey,
            string descKey,
            string fallbackTitle,
            string fallbackDesc,
            int heatValue,
            float scoreBonus,
            float materialBonus,
            int maxStacks,
            int minFloor,
            string exclusionGroup,
            Color accentColor,
            float enemySpeedBonus = 0f,
            float spikeDamageBonus = 0f,
            float spikeRestScale = 1f,
            float clashWindowReductionSeconds = 0f,
            float enemyHpBonus = 0f,
            float enemyDamageBonus = 0f,
            float enemyRecoveryScale = 1f)
        {
            Id = id;
            TitleKey = titleKey;
            DescKey = descKey;
            FallbackTitle = fallbackTitle;
            FallbackDesc = fallbackDesc;
            HeatValue = Mathf.Max(0, heatValue);
            ScoreBonus = Mathf.Max(0f, scoreBonus);
            MaterialBonus = Mathf.Max(0f, materialBonus);
            MaxStacks = Mathf.Max(1, maxStacks);
            MinFloor = Mathf.Max(1, minFloor);
            ExclusionGroup = exclusionGroup ?? string.Empty;
            AccentColor = accentColor;
            EnemySpeedBonus = enemySpeedBonus;
            SpikeDamageBonus = spikeDamageBonus;
            SpikeRestScale = spikeRestScale;
            ClashWindowReductionSeconds = clashWindowReductionSeconds;
            EnemyHpBonus = enemyHpBonus;
            EnemyDamageBonus = enemyDamageBonus;
            EnemyRecoveryScale = enemyRecoveryScale;
        }

        public string GetLocalizedTitle() => LocalizationService.Get(TitleKey, FallbackTitle);
        public string GetLocalizedDesc() => LocalizationService.Get(DescKey, FallbackDesc);
    }

    public readonly struct AscensionModifierAggregate
    {
        public readonly float EnemySpeedMultiplier;
        public readonly float EnemyHpMultiplier;
        public readonly float EnemyDamageMultiplier;
        public readonly float EnemyRecoveryMultiplier;
        public readonly float SpikeDamageMultiplier;
        public readonly float SpikeRestMultiplier;
        public readonly float ClashWindowReductionSeconds;
        public readonly float ScoreMultiplier;
        public readonly float MaterialMultiplier;
        public readonly int TotalHeat;

        public AscensionModifierAggregate(
            float enemySpeedMultiplier,
            float enemyHpMultiplier,
            float enemyDamageMultiplier,
            float enemyRecoveryMultiplier,
            float spikeDamageMultiplier,
            float spikeRestMultiplier,
            float clashWindowReductionSeconds,
            float scoreMultiplier,
            float materialMultiplier,
            int totalHeat)
        {
            EnemySpeedMultiplier = enemySpeedMultiplier;
            EnemyHpMultiplier = enemyHpMultiplier;
            EnemyDamageMultiplier = enemyDamageMultiplier;
            EnemyRecoveryMultiplier = enemyRecoveryMultiplier;
            SpikeDamageMultiplier = spikeDamageMultiplier;
            SpikeRestMultiplier = spikeRestMultiplier;
            ClashWindowReductionSeconds = clashWindowReductionSeconds;
            ScoreMultiplier = scoreMultiplier;
            MaterialMultiplier = materialMultiplier;
            TotalHeat = totalHeat;
        }
    }

    public static class AscensionMutatorCatalog
    {
        private static readonly AscensionMutatorDefinition[] _all =
        {
            new AscensionMutatorDefinition(
                AscensionMutatorId.SwiftFoes,
                "mutator.swift_foes.title",
                "mutator.swift_foes.desc",
                "Quái Nhanh +15%",
                "Tốc độ di chuyển của kẻ địch tăng +15% mỗi cộng dồn.",
                heatValue: 1,
                scoreBonus: 0.25f,
                materialBonus: 0.20f,
                maxStacks: 3,
                minFloor: 1,
                exclusionGroup: "speed",
                accentColor: new Color(0.95f, 0.56f, 0.22f, 1f),
                enemySpeedBonus: 0.15f),

            new AscensionMutatorDefinition(
                AscensionMutatorId.DenseSpikes,
                "mutator.dense_spikes.title",
                "mutator.dense_spikes.desc",
                "Bẫy Gai Dày Hơn",
                "Bẫy gai gây thêm +20% sát thương và kích hoạt dày nhịp hơn.",
                heatValue: 1,
                scoreBonus: 0.25f,
                materialBonus: 0.20f,
                maxStacks: 3,
                minFloor: 1,
                exclusionGroup: "hazard",
                accentColor: new Color(0.86f, 0.34f, 0.34f, 1f),
                spikeDamageBonus: 0.20f,
                spikeRestScale: 0.72f),

            new AscensionMutatorDefinition(
                AscensionMutatorId.TightClashWindow,
                "mutator.tight_clash.title",
                "mutator.tight_clash.desc",
                "Phá Ấn Gấp Rút (-0.2s)",
                "Thời gian mở ấn Phá Ấn của Thủ Vệ giảm 0.2s (tối thiểu 0.55s).",
                heatValue: 2,
                scoreBonus: 0.35f,
                materialBonus: 0.25f,
                maxStacks: 2,
                minFloor: 1,
                exclusionGroup: "boss",
                accentColor: new Color(0.76f, 0.42f, 0.96f, 1f),
                clashWindowReductionSeconds: 0.20f),

            new AscensionMutatorDefinition(
                AscensionMutatorId.ArmoredHorde,
                "mutator.armored_horde.title",
                "mutator.armored_horde.desc",
                "Giáp Hồn Cổ (+18% HP)",
                "Kẻ địch và Thủ Vệ nhận +18% máu tối đa mỗi cộng dồn.",
                heatValue: 1,
                scoreBonus: 0.25f,
                materialBonus: 0.20f,
                maxStacks: 3,
                minFloor: 1,
                exclusionGroup: "defense",
                accentColor: new Color(0.54f, 0.74f, 0.92f, 1f),
                enemyHpBonus: 0.18f),

            new AscensionMutatorDefinition(
                AscensionMutatorId.RelentlessTempo,
                "mutator.relentless_tempo.title",
                "mutator.relentless_tempo.desc",
                "Nhịp Đánh Dồn Dập",
                "Thời gian hồi đòn của kẻ địch nhanh hơn 12% mỗi cộng dồn.",
                heatValue: 2,
                scoreBonus: 0.35f,
                materialBonus: 0.25f,
                maxStacks: 2,
                minFloor: 2,
                exclusionGroup: "tempo",
                accentColor: new Color(0.95f, 0.80f, 0.26f, 1f),
                enemyRecoveryScale: 0.88f),

            new AscensionMutatorDefinition(
                AscensionMutatorId.ScorchingArena,
                "mutator.scorching_arena.title",
                "mutator.scorching_arena.desc",
                "Đấu Trường Rực Cháy (+15% DMG)",
                "Sát thương kẻ địch và Thủ Vệ tăng +15% mỗi cộng dồn.",
                heatValue: 2,
                scoreBonus: 0.35f,
                materialBonus: 0.25f,
                maxStacks: 3,
                minFloor: 2,
                exclusionGroup: "offense",
                accentColor: new Color(0.98f, 0.34f, 0.18f, 1f),
                enemyDamageBonus: 0.15f)
        };

        public static IReadOnlyList<AscensionMutatorDefinition> All => _all;

        public static AscensionMutatorDefinition Get(AscensionMutatorId id)
        {
            for (int i = 0; i < _all.Length; i++)
            {
                if (_all[i].Id == id) return _all[i];
            }
            return _all[0];
        }

        public static int GetHeatValue(AscensionMutatorId id) => Get(id).HeatValue;

        public static AscensionModifierAggregate Aggregate(IReadOnlyList<AscensionMutatorId> activeMutators, int currentFloor = 1)
        {
            float speedAdd = 0f;
            float hpAdd = 0f;
            float dmgAdd = 0f;
            float recoveryMult = 1f;
            float spikeDmgAdd = 0f;
            float spikeRestMult = 1f;
            float clashReduction = 0f;
            float scoreAdd = Mathf.Max(0, currentFloor - 1) * 0.15f;
            float matAdd = 0f;
            int heat = 0;

            if (activeMutators != null)
            {
                for (int i = 0; i < activeMutators.Count; i++)
                {
                    AscensionMutatorDefinition def = Get(activeMutators[i]);
                    speedAdd += def.EnemySpeedBonus;
                    hpAdd += def.EnemyHpBonus;
                    dmgAdd += def.EnemyDamageBonus;
                    recoveryMult *= def.EnemyRecoveryScale;
                    spikeDmgAdd += def.SpikeDamageBonus;
                    spikeRestMult *= def.SpikeRestScale;
                    clashReduction += def.ClashWindowReductionSeconds;
                    scoreAdd += def.ScoreBonus;
                    matAdd += def.MaterialBonus;
                    heat += def.HeatValue;
                }
            }

            return new AscensionModifierAggregate(
                Mathf.Clamp(1f + speedAdd, 1f, 1.75f),
                Mathf.Clamp(1f + hpAdd, 1f, 3.5f),
                Mathf.Clamp(1f + dmgAdd, 1f, 2.5f),
                Mathf.Clamp(recoveryMult, 0.65f, 1f),
                Mathf.Clamp(1f + spikeDmgAdd, 1f, 2.0f),
                Mathf.Clamp(spikeRestMult, 0.45f, 1f),
                Mathf.Clamp(clashReduction, 0f, 0.55f),
                Mathf.Clamp(1f + scoreAdd, 1f, AscensionRunState.MaxScoreMultiplier),
                Mathf.Clamp(1f + matAdd, 1f, AscensionRunState.MaxMaterialMultiplier),
                heat);
        }

        public static IReadOnlyList<AscensionMutatorDefinition> RollDraftPair(
            int runSeed,
            int floorIndex,
            IReadOnlyList<AscensionMutatorId> activeMutators)
        {
            var eligible = new List<AscensionMutatorDefinition>(_all.Length);
            for (int i = 0; i < _all.Length; i++)
            {
                AscensionMutatorDefinition def = _all[i];
                if (floorIndex < def.MinFloor) continue;
                int stacks = CountStacks(activeMutators, def.Id);
                if (stacks >= def.MaxStacks) continue;
                eligible.Add(def);
            }

            if (eligible.Count == 0)
            {
                return Array.Empty<AscensionMutatorDefinition>();
            }

            int draftSeed = AscensionRunState.DeriveFloorSeed(runSeed, floorIndex, 0xA5C3);
            var rng = new System.Random(draftSeed);
            for (int i = eligible.Count - 1; i > 0; i--)
            {
                int j = rng.Next(0, i + 1);
                AscensionMutatorDefinition tmp = eligible[i];
                eligible[i] = eligible[j];
                eligible[j] = tmp;
            }

            var pair = new List<AscensionMutatorDefinition>(2);
            pair.Add(eligible[0]);
            if (eligible.Count > 1)
            {
                AscensionMutatorDefinition second = null;
                for (int i = 1; i < eligible.Count; i++)
                {
                    if (!string.Equals(eligible[i].ExclusionGroup, eligible[0].ExclusionGroup, StringComparison.Ordinal))
                    {
                        second = eligible[i];
                        break;
                    }
                }
                pair.Add(second ?? eligible[1]);
            }
            return pair;
        }

        private static int CountStacks(IReadOnlyList<AscensionMutatorId> list, AscensionMutatorId target)
        {
            if (list == null) return 0;
            int count = 0;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == target) count++;
            }
            return count;
        }
    }
}
