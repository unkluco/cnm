using System.Collections;
using System.Collections.Generic;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Enemies;
using LightSouls.Combat.Runes;
using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Combat.Weapons
{
    public readonly struct SoulGemMutationPlan
    {
        public readonly RuneSkill MutatedSkill;
        public readonly float CooldownMultiplier;
        public readonly bool TriggerAftershock;
        public readonly float AftershockDelay;
        public readonly float AftershockDamageScale;
        public readonly float AftershockRadius;
        public readonly bool TriggerVortexPull;
        public readonly float PullRadius;
        public readonly float PullForce;
        public readonly bool TriggerArmorExpose;
        public readonly float ExposeMultiplier;
        public readonly float ExposeDuration;
        public readonly bool TriggerLingeringEmber;
        public readonly float EmberDuration;
        public readonly float EmberRadius;
        public readonly float EmberDpsScale;
        public readonly int ActiveGemCount;

        public SoulGemMutationPlan(
            RuneSkill mutatedSkill,
            float cooldownMultiplier,
            bool triggerAftershock,
            float aftershockDelay,
            float aftershockDamageScale,
            float aftershockRadius,
            bool triggerVortexPull,
            float pullRadius,
            float pullForce,
            bool triggerArmorExpose,
            float exposeMultiplier,
            float exposeDuration,
            bool triggerLingeringEmber,
            float emberDuration,
            float emberRadius,
            float emberDpsScale,
            int activeGemCount)
        {
            MutatedSkill = mutatedSkill;
            CooldownMultiplier = cooldownMultiplier;
            TriggerAftershock = triggerAftershock;
            AftershockDelay = aftershockDelay;
            AftershockDamageScale = aftershockDamageScale;
            AftershockRadius = aftershockRadius;
            TriggerVortexPull = triggerVortexPull;
            PullRadius = pullRadius;
            PullForce = pullForce;
            TriggerArmorExpose = triggerArmorExpose;
            ExposeMultiplier = exposeMultiplier;
            ExposeDuration = exposeDuration;
            TriggerLingeringEmber = triggerLingeringEmber;
            EmberDuration = emberDuration;
            EmberRadius = emberRadius;
            EmberDpsScale = emberDpsScale;
            ActiveGemCount = activeGemCount;
        }
    }

    /// <summary>
    /// Drift-free modifier evaluator: always recomputes a fresh RuneSkill copy from baseSkill + active socketed gems.
    /// Never mutates shared RuneSkill or WeaponDataSO assets in place.
    /// </summary>
    public static class SoulGemMutator
    {
        public const float MaxDamageScaleRatio = 1.45f;
        public const float MinDamageScale = 0.25f;
        public const float MinCooldownMultiplier = 0.65f;
        public const int MaxExtraHitsTotal = 9;
        public const int MaxPierceBonusTotal = 6;

        public static SoulGemMutationPlan ApplyMutations(RuneSkill baseSkill, IReadOnlyList<SoulGemId> socketedGems)
        {
            if (baseSkill == null || baseSkill.Form == RuneForm.Dash || socketedGems == null || socketedGems.Count == 0)
            {
                return new SoulGemMutationPlan(baseSkill, 1f, false, 0f, 0f, 0f, false, 0f, 0f, false, 1f, 0f, false, 0f, 0f, 0f, 0);
            }

            float dmgMult = 1f;
            float cdMult = 1f;
            int extraHitsAdd = 0;
            float spreadAdd = 0f;
            int pierceAdd = 0;

            bool aftershock = false;
            float aftershockDelay = 0f, aftershockDmg = 0f, aftershockRadius = 0f;
            bool vortexPull = false;
            float pullRadius = 0f, pullForce = 0f;
            bool armorExpose = false;
            float exposeMult = 1f, exposeDur = 0f;
            bool lingeringEmber = false;
            float emberDur = 0f, emberRadius = 0f, emberDpsScale = 0f;

            int processed = 0;
            int seenMask = 0;
            for (int i = 0; i < socketedGems.Count && processed < SoulGemState.MaxSocketsPerWeapon; i++)
            {
                SoulGemId id = socketedGems[i];
                int bit = 1 << (int)id;
                if ((seenMask & bit) != 0)
                {
                    continue;
                }
                seenMask |= bit;

                if (!SoulGemCatalog.TryGet(id, out SoulGemDefinition def))
                {
                    continue;
                }

                processed++;
                dmgMult *= def.DamageMultiplier;
                cdMult *= def.CooldownMultiplier;
                extraHitsAdd += def.ExtraHitsBonus;
                spreadAdd += def.SpreadBonus;
                pierceAdd += def.PierceBonus;

                if (def.AftershockDelay > 0f)
                {
                    aftershock = true;
                    aftershockDelay = def.AftershockDelay;
                    aftershockDmg = Mathf.Max(aftershockDmg, def.AftershockDamageScale);
                    aftershockRadius = Mathf.Max(aftershockRadius, def.AftershockRadius);
                }
                if (def.PullRadius > 0f)
                {
                    vortexPull = true;
                    pullRadius = Mathf.Max(pullRadius, def.PullRadius);
                    pullForce = Mathf.Max(pullForce, def.PullForce);
                }
                if (def.ExposeDuration > 0f)
                {
                    armorExpose = true;
                    exposeMult = Mathf.Max(exposeMult, def.ExposeMultiplier);
                    exposeDur = Mathf.Max(exposeDur, def.ExposeDuration);
                }
                if (def.EmberDuration > 0f)
                {
                    lingeringEmber = true;
                    emberDur = Mathf.Max(emberDur, def.EmberDuration);
                    emberRadius = Mathf.Max(emberRadius, def.EmberRadius);
                    emberDpsScale = Mathf.Max(emberDpsScale, def.EmberDpsScale);
                }
            }

            if (processed == 0)
            {
                return new SoulGemMutationPlan(baseSkill, 1f, false, 0f, 0f, 0f, false, 0f, 0f, false, 1f, 0f, false, 0f, 0f, 0f, 0);
            }

            float clampedCdMult = Mathf.Clamp(cdMult, MinCooldownMultiplier, 1.5f);
            float baseDmg = baseSkill.DamageScale;
            float mutatedDmg = baseDmg > 0f
                ? Mathf.Clamp(baseDmg * Mathf.Clamp(dmgMult, 0.5f, MaxDamageScaleRatio), MinDamageScale, baseDmg * MaxDamageScaleRatio)
                : 0f;
            int mutatedExtra = Mathf.Clamp(baseSkill.ExtraHits + extraHitsAdd, 0, MaxExtraHitsTotal);
            float mutatedSpread = Mathf.Clamp(baseSkill.Spread + spreadAdd, 0f, 90f);
            int mutatedPierce = Mathf.Clamp(baseSkill.PierceBonus + pierceAdd, 0, MaxPierceBonusTotal);
            float mutatedCooldown = Mathf.Max(0.25f, baseSkill.Cooldown * clampedCdMult);

            var mutated = new RuneSkill(
                baseSkill.Glyph,
                baseSkill.Name,
                baseSkill.Form,
                mutatedCooldown,
                mutatedDmg,
                baseSkill.RangeScale,
                baseSkill.Area,
                baseSkill.Arc,
                mutatedExtra,
                mutatedSpread,
                mutatedPierce,
                baseSkill.Effect,
                baseSkill.Power,
                baseSkill.Duration,
                baseSkill.Basic);

            return new SoulGemMutationPlan(
                mutated,
                clampedCdMult,
                aftershock,
                aftershockDelay,
                aftershockDmg,
                aftershockRadius,
                vortexPull,
                pullRadius,
                pullForce,
                armorExpose,
                exposeMult,
                exposeDur,
                lingeringEmber,
                emberDur,
                emberRadius,
                emberDpsScale,
                processed);
        }
    }

    /// <summary>Transient coroutine runner for delayed Soul Gem effects (Aftershock burst and Lingering Ember zone).</summary>
    public sealed class SoulGemDelayedEffectRunner : MonoBehaviour
    {
        private const int MaxAffectedTargets = 6;
        private static readonly Collider[] OverlapBuffer = new Collider[24];

        public static void ScheduleAftershock(
            GameObject owner,
            WeaponDataSO weapon,
            Vector3 center,
            LayerMask enemyLayer,
            float delay,
            float radius,
            float damage,
            Color color)
        {
            if (owner == null || damage <= 0f || radius <= 0f)
            {
                return;
            }

            var host = new GameObject("SoulGem_Aftershock");
            host.transform.position = center;
            var runner = host.AddComponent<SoulGemDelayedEffectRunner>();
            runner.StartCoroutine(runner.AftershockRoutine(owner, weapon, center, enemyLayer, Mathf.Clamp(delay, 0.1f, 2f), radius, damage, color));
        }

        public static void ScheduleLingeringEmber(
            GameObject owner,
            Vector3 center,
            LayerMask enemyLayer,
            float duration,
            float radius,
            float dps,
            Color color)
        {
            if (owner == null || dps <= 0f || radius <= 0f || duration <= 0f)
            {
                return;
            }

            var host = new GameObject("SoulGem_LingeringEmber");
            host.transform.position = center;
            var runner = host.AddComponent<SoulGemDelayedEffectRunner>();
            runner.StartCoroutine(runner.LingeringEmberRoutine(owner, center, enemyLayer, Mathf.Clamp(duration, 0.5f, 6f), radius, dps, color));
        }

        private IEnumerator AftershockRoutine(
            GameObject owner,
            WeaponDataSO weapon,
            Vector3 center,
            LayerMask enemyLayer,
            float delay,
            float radius,
            float damage,
            Color color)
        {
            ArcaneTelegraph.Circle("SoulGem_AftershockWarn", center, radius, color, delay, CombatVfxElement.Stone, TelegraphStyle.Danger);
            yield return new WaitForSeconds(delay);

            if (owner != null)
            {
                int count = Physics.OverlapSphereNonAlloc(center + Vector3.up * 0.5f, radius, OverlapBuffer, enemyLayer, QueryTriggerInteraction.Ignore);
                var seen = new HashSet<IDamageable>();
                int hitCount = 0;
                for (int i = 0; i < count && hitCount < MaxAffectedTargets; i++)
                {
                    Collider col = OverlapBuffer[i];
                    if (col == null) continue;
                    IDamageable target = WeaponHitResolver.FindDamageable(col);
                    if (target == null || target.IsDead || WeaponHitResolver.IsFriendly(owner, target) || !seen.Add(target)) continue;
                    WeaponHitResolver.Apply(weapon, damage, owner, target, col.bounds.center, false, Vector3.up, CombatVfxElement.Stone, color, runeImpact: null);
                    hitCount++;
                }
                VfxFactory.SpellImpact(center, radius, color, CombatVfxElement.Stone);
                CombatImpactFeedback.Emit(center, 0.45f);
            }

            Destroy(gameObject);
        }

        private IEnumerator LingeringEmberRoutine(
            GameObject owner,
            Vector3 center,
            LayerMask enemyLayer,
            float duration,
            float radius,
            float dps,
            Color color)
        {
            float elapsed = 0f;
            float tick = 0.5f;
            var wait = new WaitForSeconds(tick);
            ArcaneTelegraph.Circle("SoulGem_EmberZone", center, radius, color, duration, CombatVfxElement.Ember, TelegraphStyle.Impact);

            while (elapsed < duration && owner != null)
            {
                int count = Physics.OverlapSphereNonAlloc(center + Vector3.up * 0.5f, radius, OverlapBuffer, enemyLayer, QueryTriggerInteraction.Ignore);
                var seen = new HashSet<EnemyBase>();
                int affected = 0;
                for (int i = 0; i < count && affected < MaxAffectedTargets; i++)
                {
                    Collider col = OverlapBuffer[i];
                    if (col == null) continue;
                    var enemy = col.GetComponentInParent<EnemyBase>();
                    if (enemy == null || enemy.IsDead || enemy.IsCharmed || !seen.Add(enemy)) continue;
                    StatusEffectReceiver receiver = StatusEffectReceiver.GetOrAdd(enemy.gameObject);
                    if (receiver != null)
                    {
                        receiver.ApplyBurn(dps, 1.5f, owner);
                    }
                    affected++;
                }

                elapsed += tick;
                yield return wait;
            }

            Destroy(gameObject);
        }
    }
}
