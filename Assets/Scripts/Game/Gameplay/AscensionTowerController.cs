using System;
using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Director;
using LightSouls.Combat.Enemies;
using LightSouls.Common;
using LightSouls.MapGeneration;
using LightSouls.MapGeneration.Hazards;
using UnityEngine;
using UnityEngine.AI;

namespace LightSouls.Game.Gameplay
{
    /// <summary>
    /// Coordinates Endless Ascension Tower mutator application, spike-hazard tuning,
    /// deterministic Dual-Boss milestone encounters (every 5th floor), and between-floor mutator drafts.
    /// </summary>
    public sealed class AscensionTowerController : MonoBehaviour
    {
        public const float DualBossHpScale = 0.65f;
        public const int BaseFloorClearScore = 250;

        private readonly object _speedSource = new object();
        private readonly List<BossEnemy> _activeDualBosses = new List<BossEnemy>(2);
        private readonly List<EnemyBase> _boostedEnemies = new List<EnemyBase>(16);
        private readonly Dictionary<SpikeTrapHazard, float> _savedSpikeDamage = new Dictionary<SpikeTrapHazard, float>(8);
        private readonly Dictionary<SpikeTrapHazard, float> _savedSpikePhase = new Dictionary<SpikeTrapHazard, float>(8);

        private Action _onDualBossAllDefeated;
        private CombatDirector _dualBossDirector;
        private MutatorDraftOverlay _activeOverlay;

        public IReadOnlyList<BossEnemy> ActiveDualBosses => _activeDualBosses;
        public bool IsDualBossEncounterActive => _activeDualBosses.Count > 0;
        public MutatorDraftOverlay ActiveOverlay => _activeOverlay;

        public int AliveDualBossCount
        {
            get
            {
                int alive = 0;
                for (int i = 0; i < _activeDualBosses.Count; i++)
                {
                    BossEnemy boss = _activeDualBosses[i];
                    if (boss != null && !boss.IsDead)
                    {
                        alive++;
                    }
                }
                return alive;
            }
        }

        public static void PickDualBossIndices(int rosterCount, int runSeed, int floorIndex, out int firstIndex, out int secondIndex)
        {
            firstIndex = 0;
            secondIndex = 0;
            if (rosterCount <= 0) return;
            if (rosterCount == 1) return;

            int seed = AscensionRunState.DeriveFloorSeed(runSeed, floorIndex, 0xD8A1);
            var rng = new System.Random(seed);
            firstIndex = rng.Next(0, rosterCount);
            secondIndex = (firstIndex + 1 + rng.Next(0, rosterCount - 1)) % rosterCount;
        }

        public void ApplyActiveMutatorsToEnemies(IReadOnlyList<EnemyBase> enemies)
        {
            if (!AscensionRunState.IsActive || enemies == null || enemies.Count == 0) return;
            AscensionModifierAggregate agg = AscensionMutatorCatalog.Aggregate(
                AscensionRunState.ActiveMutators, AscensionRunState.CurrentFloor);

            for (int i = 0; i < enemies.Count; i++)
            {
                EnemyBase enemy = enemies[i];
                if (enemy == null || enemy.IsDead) continue;

                if (agg.EnemySpeedMultiplier > 1.001f)
                {
                    enemy.SetSpeedMultiplier(_speedSource, agg.EnemySpeedMultiplier);
                    if (!_boostedEnemies.Contains(enemy))
                    {
                        _boostedEnemies.Add(enemy);
                    }
                }

                enemy.ApplyChallenge(agg.EnemyHpMultiplier, agg.EnemyDamageMultiplier, agg.EnemyRecoveryMultiplier);

                if (enemy is BossEnemy boss && agg.ClashWindowReductionSeconds > 0f)
                {
                    boss.ConfigureClashWindowModifier(agg.ClashWindowReductionSeconds);
                }
            }
        }

        public void ApplyActiveMutatorsToRoomHazards(RoomModule room)
        {
            if (!AscensionRunState.IsActive || room == null) return;
            int spikeStacks = AscensionRunState.GetMutatorStacks(AscensionMutatorId.DenseSpikes);
            if (spikeStacks <= 0) return;

            AscensionModifierAggregate agg = AscensionMutatorCatalog.Aggregate(
                AscensionRunState.ActiveMutators, AscensionRunState.CurrentFloor);
            SpikeTrapHazard[] spikes = room.GetComponentsInChildren<SpikeTrapHazard>(true);
            for (int i = 0; i < spikes.Length; i++)
            {
                SpikeTrapHazard spike = spikes[i];
                if (spike == null) continue;
                if (!_savedSpikeDamage.ContainsKey(spike))
                {
                    _savedSpikeDamage[spike] = spike.SpikeDamage;
                    _savedSpikePhase[spike] = spike.PhaseOffset;
                }
                spike.SpikeDamage = _savedSpikeDamage[spike] * agg.SpikeDamageMultiplier;
                spike.PhaseOffset = _savedSpikePhase[spike] * agg.SpikeRestMultiplier;
            }
        }

        public bool TrySpawnDualBoss(
            EnemySpawner spawner,
            Bounds roomBounds,
            float floorY,
            PlayerController player,
            CombatDirector director,
            Action onAllDefeated)
        {
            if (spawner == null || spawner.BossPrefabs == null || spawner.BossPrefabs.Count == 0)
            {
                return false;
            }

            ClearDualBosses();
            spawner.ClearEnemies();
            _onDualBossAllDefeated = onAllDefeated;
            _dualBossDirector = director;

            IReadOnlyList<GameObject> pool = spawner.BossPrefabs;
            PickDualBossIndices(pool.Count, AscensionRunState.RunSeed, AscensionRunState.CurrentFloor, out int idxA, out int idxB);

            AscensionModifierAggregate agg = AscensionMutatorCatalog.Aggregate(
                AscensionRunState.ActiveMutators, AscensionRunState.CurrentFloor);

            if (director != null)
            {
                director.EnforceDualBossTokenSync = true;
                if (player != null) director.SetTarget(player.transform);
                director.enabled = true;
            }

            Vector3 center = new Vector3(roomBounds.center.x, floorY, roomBounds.center.z);
            float spreadX = Mathf.Min(3.4f, Mathf.Max(2.2f, roomBounds.extents.x * 0.28f));
            Vector3[] spawnPositions =
            {
                center + new Vector3(-spreadX, 0f, 1.8f),
                center + new Vector3(spreadX, 0f, 1.8f)
            };
            int[] indices = { idxA, idxB };

            for (int i = 0; i < 2; i++)
            {
                GameObject prefab = pool[indices[i]];
                if (prefab == null) continue;

                Vector3 pos = spawnPositions[i];
                if (NavMesh.SamplePosition(pos, out NavMeshHit navHit, 3.0f, NavMesh.AllAreas))
                {
                    pos = navHit.position;
                }

                Quaternion rot = player != null
                    ? Quaternion.LookRotation(BossZone.FlatDirection(player.transform.position - pos))
                    : Quaternion.identity;

                GameObject bossObj = Instantiate(prefab, pos, rot);
                BossEnemy boss = bossObj.GetComponent<BossEnemy>();
                if (boss == null)
                {
                    Destroy(bossObj);
                    continue;
                }

                boss.ConfigureEncounter(roomBounds, floorY, player);
                boss.ApplyChallenge(DualBossHpScale * agg.EnemyHpMultiplier, agg.EnemyDamageMultiplier, agg.EnemyRecoveryMultiplier);
                if (agg.EnemySpeedMultiplier > 1.001f)
                {
                    boss.SetSpeedMultiplier(_speedSource, agg.EnemySpeedMultiplier);
                }
                if (agg.ClashWindowReductionSeconds > 0f)
                {
                    boss.ConfigureClashWindowModifier(agg.ClashWindowReductionSeconds);
                }

                if (director != null)
                {
                    DirectedEnemyAdapter adapter = boss.GetComponent<DirectedEnemyAdapter>();
                    if (adapter == null) adapter = boss.gameObject.AddComponent<DirectedEnemyAdapter>();
                    adapter.SetDirector(director);
                }

                boss.Died += HandleDualBossDied;
                _activeDualBosses.Add(boss);
            }

            return _activeDualBosses.Count > 0;
        }

        private void HandleDualBossDied(IDamageable dead)
        {
            if (dead != null)
            {
                dead.Died -= HandleDualBossDied;
            }

            if (AliveDualBossCount == 0 && _activeDualBosses.Count > 0)
            {
                Action callback = _onDualBossAllDefeated;
                _onDualBossAllDefeated = null;
                _activeDualBosses.Clear();
                callback?.Invoke();
            }
        }

        public void OpenBetweenFloorDraft(Action<AscensionMutatorId> onPicked, Action onExtract)
        {
            IReadOnlyList<AscensionMutatorDefinition> choices = AscensionMutatorCatalog.RollDraftPair(
                AscensionRunState.RunSeed,
                AscensionRunState.CurrentFloor,
                AscensionRunState.ActiveMutators);
            _activeOverlay = MutatorDraftOverlay.CreateOrFind();
            _activeOverlay.Open(
                AscensionRunState.CurrentFloor,
                AscensionRunState.TotalHeat,
                AscensionRunState.ScoreMultiplier,
                AscensionRunState.MaterialMultiplier,
                choices,
                onPicked,
                onExtract);
        }

        public void ClearRoomEffects()
        {
            for (int i = 0; i < _boostedEnemies.Count; i++)
            {
                if (_boostedEnemies[i] != null)
                {
                    _boostedEnemies[i].RemoveSpeedMultiplier(_speedSource);
                }
            }
            _boostedEnemies.Clear();

            foreach (KeyValuePair<SpikeTrapHazard, float> pair in _savedSpikeDamage)
            {
                if (pair.Key != null)
                {
                    pair.Key.SpikeDamage = pair.Value;
                }
            }
            _savedSpikeDamage.Clear();

            foreach (KeyValuePair<SpikeTrapHazard, float> pair in _savedSpikePhase)
            {
                if (pair.Key != null)
                {
                    pair.Key.PhaseOffset = pair.Value;
                }
            }
            _savedSpikePhase.Clear();
        }

        public void ClearDualBosses()
        {
            _onDualBossAllDefeated = null;
            for (int i = _activeDualBosses.Count - 1; i >= 0; i--)
            {
                BossEnemy boss = _activeDualBosses[i];
                if (boss == null) continue;
                boss.Died -= HandleDualBossDied;
                if (_dualBossDirector != null)
                {
                    DirectedEnemyAdapter adapter = boss.GetComponent<DirectedEnemyAdapter>();
                    if (adapter != null)
                    {
                        _dualBossDirector.ForceRevokeAgent(adapter.AgentId, false);
                        adapter.SetDirector(null);
                    }
                }
                if (Application.isPlaying) Destroy(boss.gameObject);
                else DestroyImmediate(boss.gameObject);
            }
            _activeDualBosses.Clear();
            _dualBossDirector = null;
        }

        private void OnDestroy()
        {
            ClearRoomEffects();
            ClearDualBosses();
            if (_activeOverlay != null && _activeOverlay.IsOpen)
            {
                _activeOverlay.Close();
            }
        }
    }
}
