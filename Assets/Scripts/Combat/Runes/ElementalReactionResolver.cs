using System;
using System.Collections.Generic;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Enemies;
using LightSouls.Combat.UI;
using LightSouls.Combat.Weapons;
using LightSouls.Common;
using LightSouls.Common.Localization;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LightSouls.Combat.Runes
{
    public enum ElementalReactionKind
    {
        None = 0,
        WallSlam = 1,
        WaterChain = 2,
        ThermalShatter = 3
    }

    public readonly struct ElementalReactionEvent
    {
        public readonly ElementalReactionKind Kind;
        public readonly Vector3 Origin;
        public readonly float BonusDamage;
        public readonly int TargetsHit;

        public ElementalReactionEvent(ElementalReactionKind kind, Vector3 origin, float bonusDamage, int targetsHit)
        {
            Kind = kind;
            Origin = origin;
            BonusDamage = bonusDamage;
            TargetsHit = targetsHit;
        }
    }

    /// <summary>Bounded, non-recursive elemental/terrain reaction resolver (zero allocations, no LINQ).</summary>
    public static class ElementalReactionResolver
    {
        public const float WallSlamMaxBonusDamage = 24f;
        public const float WallSlamStunSeconds = 1.4f;
        public const float WallSlamExposeMultiplier = 1.18f;
        public const float WallSlamExposeSeconds = 3.0f;
        public const float WallSlamCooldown = 0.8f;

        public const int WaterChainMaxTargets = 4;
        public const float WaterChainCooldown = 1.2f;
        public const float WaterChainMaxDamage = 18f;

        public const float ThermalShatterRadius = 3.2f;
        public const int ThermalShatterMaxTargets = 6;
        public const float ThermalShatterMaxDamage = 32f;
        public const float ThermalShatterCooldown = 1.0f;

        private const int EnemyLayerMask = 1 << 7;
        private static readonly Color WaterChainColor = new Color(0.45f, 0.85f, 1f);

        private static readonly Collider[] OverlapBuffer = new Collider[32];
        private static readonly EnemyBase[] CandidateBuffer = new EnemyBase[32];
        private static readonly float[] DistanceBuffer = new float[32];

        private static readonly Dictionary<int, float> _wallSlamReadyAt = new Dictionary<int, float>(16);
        private static readonly Dictionary<int, float> _thermalShatterReadyAt = new Dictionary<int, float>(16);
        private static float _waterChainReadyAt = -999f;
        private static bool _resolving;
        private static bool _sceneHooked;

        public static event Action<ElementalReactionEvent> ReactionTriggered;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void OnSubsystemRegistration()
        {
            ReactionTriggered = null;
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
            _resolving = false;
            _wallSlamReadyAt.Clear();
            _thermalShatterReadyAt.Clear();
            _waterChainReadyAt = -999f;
            Array.Clear(OverlapBuffer, 0, OverlapBuffer.Length);
            Array.Clear(CandidateBuffer, 0, CandidateBuffer.Length);
            Array.Clear(DistanceBuffer, 0, DistanceBuffer.Length);
        }

        public static float ComputeWallSlamDamage(float sourceDamage, bool hitTemporaryWall)
        {
            float factor = hitTemporaryWall ? 0.55f : 0.40f;
            return Mathf.Clamp(Mathf.Max(0f, sourceDamage) * factor + 6f, 6f, WallSlamMaxBonusDamage);
        }

        public static bool TryTriggerWallSlam(GameObject attacker, EnemyBase enemy, Vector3 impactPoint,
            bool hitTemporaryWall, float sourceDamage, out float bonusDamage)
        {
            bonusDamage = 0f;
            if (_resolving || enemy == null || enemy.IsDead || enemy.IsCharmed)
            {
                return false;
            }

            EnsureSceneHook();
            int id = enemy.GetEntityId().GetHashCode();
            float now = Time.time;
            if (_wallSlamReadyAt.TryGetValue(id, out float readyAt) && now < readyAt)
            {
                return false;
            }

            bonusDamage = ComputeWallSlamDamage(sourceDamage, hitTemporaryWall);
            _wallSlamReadyAt[id] = now + WallSlamCooldown;

            try
            {
                _resolving = true;
                WeaponHitResolver.Apply(null, bonusDamage, attacker, enemy, impactPoint, false, Vector3.up,
                    CombatVfxElement.Stone, DarkFantasyTheme.Gold, runeImpact: null);

                StatusEffectReceiver receiver = StatusEffectReceiver.GetOrAdd(enemy.gameObject);
                if (receiver != null)
                {
                    receiver.TryStun(WallSlamStunSeconds);
                }

                HealthComponent health = enemy.GetComponent<HealthComponent>();
                if (health != null)
                {
                    health.Expose(WallSlamExposeMultiplier, WallSlamExposeSeconds);
                }

                if (Application.isPlaying)
                {
                    VfxFactory.SpellImpact(impactPoint, 1.35f, DarkFantasyTheme.Gold, CombatVfxElement.Stone);
                    CombatToast.Show(LocalizationService.Get("combat.reaction.wall_slam", "NGHIỀN VÁCH!"));
                }

                CombatImpactFeedback.Emit(impactPoint, 0.72f);
                ReactionTriggered?.Invoke(new ElementalReactionEvent(ElementalReactionKind.WallSlam, impactPoint, bonusDamage, 1));
            }
            finally
            {
                _resolving = false;
            }

            return true;
        }

        public static bool TryTriggerWaterChain(GameObject attacker, GameObject primaryTarget, float sourceDamage, out int arcedCount)
        {
            arcedCount = 0;
            if (_resolving || primaryTarget == null)
            {
                return false;
            }

            EnsureSceneHook();
            float now = Time.time;
            if (now < _waterChainReadyAt)
            {
                return false;
            }

            Vector3 primaryPos = primaryTarget.transform.position;
            if (!TerrainReactionRegistry.TryGetZoneAt(primaryPos, TerrainReactionKind.Water, out Bounds waterBounds))
            {
                return false;
            }

            Vector3 halfExtents = waterBounds.extents;
            halfExtents.x += 0.5f;
            halfExtents.z += 0.5f;
            halfExtents.y = Mathf.Max(halfExtents.y, 1f);

            int overlapCount = Physics.OverlapBoxNonAlloc(waterBounds.center, halfExtents, OverlapBuffer,
                Quaternion.identity, EnemyLayerMask, QueryTriggerInteraction.Ignore);

            EnemyBase primaryEnemy = primaryTarget.GetComponentInParent<EnemyBase>();
            int candidateCount = CollectUniqueEnemies(overlapCount, primaryPos, primaryEnemy);
            if (candidateCount == 0)
            {
                return false;
            }

            SortCandidatesByDistance(candidateCount);
            _waterChainReadyAt = now + WaterChainCooldown;
            float arcDamage = Mathf.Clamp(Mathf.Max(0f, sourceDamage) * 0.45f, 4f, WaterChainMaxDamage);

            try
            {
                _resolving = true;
                int limit = Mathf.Min(candidateCount, WaterChainMaxTargets);
                for (int i = 0; i < limit; i++)
                {
                    EnemyBase targetEnemy = CandidateBuffer[i];
                    if (targetEnemy == null || targetEnemy.IsDead || targetEnemy.IsCharmed) continue;

                    Vector3 targetPos = targetEnemy.transform.position;
                    WeaponHitResolver.Apply(null, arcDamage, attacker, targetEnemy, targetPos + Vector3.up * 0.8f, false,
                        targetPos - primaryPos, CombatVfxElement.Storm, WaterChainColor, runeImpact: null);

                    if (Application.isPlaying)
                    {
                        ArcaneTelegraph.Lane("WaterChain", primaryPos, targetPos, 0.14f, WaterChainColor,
                            0.28f, CombatVfxElement.Storm, null, TelegraphStyle.Impact);
                    }

                    arcedCount++;
                }

                if (arcedCount > 0)
                {
                    if (Application.isPlaying)
                    {
                        CombatToast.Show(LocalizationService.Get("combat.reaction.water_chain", "LÔI THỦY DẪN ĐIỆN!"));
                    }

                    CombatImpactFeedback.Emit(primaryPos, 0.55f);
                    ReactionTriggered?.Invoke(new ElementalReactionEvent(ElementalReactionKind.WaterChain, primaryPos, arcDamage, arcedCount));
                }
            }
            finally
            {
                _resolving = false;
                Array.Clear(CandidateBuffer, 0, candidateCount);
                Array.Clear(OverlapBuffer, 0, overlapCount);
            }

            return arcedCount > 0;
        }

        public static bool TryTriggerThermalShatter(GameObject attacker, GameObject primaryTarget, float sourceDamage, out int hitCount)
        {
            hitCount = 0;
            if (_resolving || primaryTarget == null)
            {
                return false;
            }

            EnsureSceneHook();
            int id = primaryTarget.GetEntityId().GetHashCode();
            float now = Time.time;
            if (_thermalShatterReadyAt.TryGetValue(id, out float readyAt) && now < readyAt)
            {
                return false;
            }

            StatusEffectReceiver receiver = primaryTarget.GetComponent<StatusEffectReceiver>();
            if (receiver == null || !receiver.ConsumeFreeze())
            {
                return false;
            }

            _thermalShatterReadyAt[id] = now + ThermalShatterCooldown;
            Vector3 origin = primaryTarget.transform.position;
            int overlapCount = Physics.OverlapSphereNonAlloc(origin, ThermalShatterRadius, OverlapBuffer,
                EnemyLayerMask, QueryTriggerInteraction.Ignore);

            int candidateCount = CollectUniqueEnemies(overlapCount, origin, null);
            SortCandidatesByDistance(candidateCount);
            float shatterDamage = Mathf.Clamp(Mathf.Max(0f, sourceDamage) * 0.55f + 10f, 10f, ThermalShatterMaxDamage);

            try
            {
                _resolving = true;
                int limit = Mathf.Min(candidateCount, ThermalShatterMaxTargets);
                for (int i = 0; i < limit; i++)
                {
                    EnemyBase targetEnemy = CandidateBuffer[i];
                    if (targetEnemy == null || targetEnemy.IsDead || targetEnemy.IsCharmed) continue;

                    Vector3 targetPos = targetEnemy.transform.position;
                    WeaponHitResolver.Apply(null, shatterDamage, attacker, targetEnemy, targetPos + Vector3.up * 0.8f, false,
                        targetPos - origin, CombatVfxElement.Frost, StatusEffectReceiver.SlowColor, runeImpact: null);
                    hitCount++;
                }

                if (Application.isPlaying)
                {
                    VfxFactory.SpellImpact(origin, ThermalShatterRadius, StatusEffectReceiver.SlowColor, CombatVfxElement.Frost);
                    VfxFactory.SpellImpact(origin, ThermalShatterRadius * 0.7f, StatusEffectReceiver.BurnColor, CombatVfxElement.Ember);
                    CombatToast.Show(LocalizationService.Get("combat.reaction.thermal_shatter", "SỐC NHIỆT PHÁ BĂNG!"));
                }

                CombatImpactFeedback.Emit(origin, 0.75f);
                ReactionTriggered?.Invoke(new ElementalReactionEvent(ElementalReactionKind.ThermalShatter, origin, shatterDamage, hitCount));
            }
            finally
            {
                _resolving = false;
                if (candidateCount > 0) Array.Clear(CandidateBuffer, 0, candidateCount);
                if (overlapCount > 0) Array.Clear(OverlapBuffer, 0, overlapCount);
            }

            return true;
        }

        private static int CollectUniqueEnemies(int overlapCount, Vector3 origin, EnemyBase excluded)
        {
            int count = 0;
            for (int i = 0; i < overlapCount && count < CandidateBuffer.Length; i++)
            {
                Collider col = OverlapBuffer[i];
                if (col == null) continue;

                EnemyBase enemy = col.GetComponentInParent<EnemyBase>();
                if (enemy == null || enemy == excluded || enemy.IsDead || enemy.IsCharmed) continue;

                bool duplicate = false;
                for (int j = 0; j < count; j++)
                {
                    if (CandidateBuffer[j] == enemy)
                    {
                        duplicate = true;
                        break;
                    }
                }
                if (duplicate) continue;

                CandidateBuffer[count] = enemy;
                DistanceBuffer[count] = (enemy.transform.position - origin).sqrMagnitude;
                count++;
            }

            return count;
        }

        private static void SortCandidatesByDistance(int count)
        {
            for (int i = 1; i < count; i++)
            {
                EnemyBase keyEnemy = CandidateBuffer[i];
                float keyDist = DistanceBuffer[i];
                int j = i - 1;
                while (j >= 0 && DistanceBuffer[j] > keyDist)
                {
                    CandidateBuffer[j + 1] = CandidateBuffer[j];
                    DistanceBuffer[j + 1] = DistanceBuffer[j];
                    j--;
                }
                CandidateBuffer[j + 1] = keyEnemy;
                DistanceBuffer[j + 1] = keyDist;
            }
        }
    }
}
