using System.Collections.Generic;
using LightSouls.Combat.Bosses;
using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Combat.Director
{
    /// <summary>
    /// Coordinates registered enemy adapters with a shared attack-token pool, tactical rings,
    /// immediate status/boss-phase revocation, and gizmo diagnostics.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CombatDirector : MonoBehaviour
    {
        private sealed class AdapterEntry
        {
            public DirectedEnemyAdapter Adapter;
            public BossEnemy SubscribedBoss;
            public int LastBossPhase;
            public float WaitSeconds;
            public Vector3 SlotPosition;
            public bool HasSlot;
            public bool SlotBlocked;
            public bool HasLos = true;
        }

        private enum SlotGizmoState
        {
            Free,
            Occupied,
            Blocked
        }

        [SerializeField] private CombatDirectorConfig config = new CombatDirectorConfig();
        [SerializeField] private Transform target;

        private readonly List<DirectedEnemyAdapter> _adapters = new List<DirectedEnemyAdapter>(16);
        private readonly List<AdapterEntry> _entries = new List<AdapterEntry>(16);
        private readonly Dictionary<int, AdapterEntry> _entryByAgentId = new Dictionary<int, AdapterEntry>(16);
        private readonly List<TokenRequest> _pendingRequests = new List<TokenRequest>(16);
        private readonly List<AttackTokenLease> _grantedLeases = new List<AttackTokenLease>(8);

        private readonly List<AdapterEntry> _innerCandidates = new List<AdapterEntry>(16);
        private readonly List<AdapterEntry> _outerCandidates = new List<AdapterEntry>(16);
        private readonly List<Vector3> _candidatePositions = new List<Vector3>(16);

        private Vector3[] _innerRingSlots;
        private Vector3[] _outerRingSlots;
        private SlotGizmoState[] _innerSlotStates;
        private SlotGizmoState[] _outerSlotStates;
        private int[] _assignmentScratch;

        private AttackTokenPool _tokenPool;
        private PlayerHabitProfiler _habitProfiler;
        private readonly HashSet<int> _distinctAgentsGranted = new HashSet<int>();
        private float _lastTickTime;
        private bool _hasTicked;
        private float _nextDualBossGrantAt;

        public CombatDirectorConfig Config => config;
        public AttackTokenPool TokenPool => EnsureTokenPool();
        public PlayerHabitProfiler HabitProfiler => _habitProfiler ?? PlayerHabitProfiler.RunInstance;
        public Transform Target => target;
        public bool EnforceDualBossTokenSync { get; set; } = true;
        public float DualBossStaggerCooldownSeconds { get; set; } = 0.9f;
        public int RegisteredBossCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < _entries.Count; i++)
                {
                    BossEnemy boss = ResolveBoss(_entries[i].Adapter);
                    if (boss != null && !boss.IsDead)
                    {
                        count++;
                    }
                }
                return count;
            }
        }
        public bool IsDualBossSyncActive => EnforceDualBossTokenSync && RegisteredBossCount >= 2;
        public int RegisteredCount => _adapters.Count;
        public int ActiveLeaseCount => EnsureTokenPool().ActiveLeaseCount;
        public int UsedTokenBudget => EnsureTokenPool().UsedBudget;
        public int AvailableTokenBudget => EnsureTokenPool().AvailableBudget;
        public int PeakUsedTokenBudget { get; private set; }
        public int TotalTokensGranted { get; private set; }
        public int TotalTokensRevoked { get; private set; }
        public int TotalLeasesExpired { get; private set; }
        public float MaxObservedLeaseAgeSeconds { get; private set; }
        public int DistinctAgentsGrantedCount => _distinctAgentsGranted.Count;
        public IReadOnlyList<DirectedEnemyAdapter> RegisteredAdapters => _adapters;

        private float CurrentClock => _hasTicked ? _lastTickTime : Time.time;

        public static CombatDirector FindActive()
        {
            return FindAnyObjectByType<CombatDirector>();
        }

        private void Awake()
        {
            EnsureInitialized();
        }

        private void Update()
        {
            TickDirector(Time.time, Time.deltaTime);
        }

        private void OnDestroy()
        {
            if (_habitProfiler != null)
            {
                _habitProfiler.UnbindPlayer();
            }
            else
            {
                PlayerHabitProfiler.RunInstance.UnbindPlayer();
            }
            for (int i = 0; i < _entries.Count; i++)
            {
                UnsubscribeBoss(_entries[i]);
            }
            _entries.Clear();
            _adapters.Clear();
            _entryByAgentId.Clear();
            _tokenPool?.Clear();
        }

        public void SetHabitProfiler(PlayerHabitProfiler profiler)
        {
            _habitProfiler = profiler;
            if (target != null)
            {
                HabitProfiler.BindPlayer(target.GetComponent<PlayerController>());
            }
        }

        private static BossEnemy ResolveBoss(DirectedEnemyAdapter adapter)
        {
            if (adapter == null) return null;
            return adapter.Boss != null ? adapter.Boss : adapter.GetComponent<BossEnemy>();
        }

        public bool CanBossStartAttack(BossEnemy boss)
        {
            if (!IsDualBossSyncActive || boss == null)
            {
                return true;
            }

            AttackTokenPool pool = EnsureTokenPool();
            for (int i = 0; i < _entries.Count; i++)
            {
                DirectedEnemyAdapter adapter = _entries[i].Adapter;
                if (adapter != null && ResolveBoss(adapter) == boss)
                {
                    return pool.HasActiveToken(adapter.AgentId);
                }
            }
            return false;
        }

        private bool HasActiveBossToken(AttackTokenPool pool)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                DirectedEnemyAdapter adapter = _entries[i].Adapter;
                BossEnemy boss = ResolveBoss(adapter);
                if (boss != null && !boss.IsDead && pool.HasActiveToken(adapter.AgentId))
                {
                    return true;
                }
            }
            return false;
        }

        public void SetConfig(CombatDirectorConfig newConfig)
        {
            config = newConfig ?? new CombatDirectorConfig();
            _tokenPool = new AttackTokenPool(config);
            AllocateRingBuffers();
        }

        public void SetTarget(Transform newTarget)
        {
            target = newTarget;
            if (target != null)
            {
                HabitProfiler.BindPlayer(target.GetComponent<PlayerController>());
            }
        }

        public void Register(DirectedEnemyAdapter adapter)
        {
            if (adapter == null) return;
            EnsureInitialized();

            if (_entryByAgentId.ContainsKey(adapter.AgentId)) return;

            var entry = new AdapterEntry
            {
                Adapter = adapter,
                HasLos = true
            };

            if (adapter.Boss != null)
            {
                entry.SubscribedBoss = adapter.Boss;
                entry.LastBossPhase = adapter.Boss.Phase;
                adapter.Boss.StateChanged += HandleBossStateChanged;
            }

            _adapters.Add(adapter);
            _entries.Add(entry);
            _entryByAgentId[adapter.AgentId] = entry;
        }

        public void Unregister(DirectedEnemyAdapter adapter)
        {
            if (adapter == null) return;
            int agentId = adapter.AgentId;
            if (!_entryByAgentId.TryGetValue(agentId, out AdapterEntry entry))
            {
                return;
            }

            UnsubscribeBoss(entry);
            _entryByAgentId.Remove(agentId);
            _entries.Remove(entry);
            _adapters.Remove(adapter);

            if (_tokenPool != null && _tokenPool.RevokeAgent(agentId, CurrentClock, false))
            {
                TotalTokensRevoked++;
                adapter.HandleTokenRevoked();
            }
        }

        public void NotifyAttackCompleted(DirectedEnemyAdapter adapter)
        {
            if (adapter == null) return;
            int agentId = adapter.AgentId;
            float now = CurrentClock;
            AttackTokenPool pool = EnsureTokenPool();

            bool released = false;
            if (adapter.ActiveLease.IsValid && adapter.ActiveLease.AgentId == agentId)
            {
                released = pool.ReleaseToken(adapter.ActiveLease.LeaseId, now, true);
            }
            if (!released)
            {
                released = pool.RevokeAgent(agentId, now, true);
            }

            if (_entryByAgentId.TryGetValue(agentId, out AdapterEntry entry))
            {
                entry.WaitSeconds = 0f;
            }

            if (released)
            {
                if (ResolveBoss(adapter) != null && IsDualBossSyncActive)
                {
                    _nextDualBossGrantAt = now + Mathf.Max(0f, DualBossStaggerCooldownSeconds);
                }
                adapter.HandleTokenRevoked();
            }
        }

        public void ForceRevokeAgent(int agentId, bool applyCooldown = false)
        {
            bool revoked = EnsureTokenPool().RevokeAgent(agentId, CurrentClock, applyCooldown);
            if (revoked) TotalTokensRevoked++;
            if (_entryByAgentId.TryGetValue(agentId, out AdapterEntry entry) && entry.Adapter != null)
            {
                entry.WaitSeconds = 0f;
                if (revoked) entry.Adapter.HandleTokenRevoked();
            }
        }

        public void TickDirector(float now, float dt)
        {
            EnsureInitialized();
            ResolveTargetIfMissing();

            _lastTickTime = now;
            _hasTicked = true;

            AttackTokenPool pool = EnsureTokenPool();
            ObserveLeasesBeforeTick(pool, now);
            pool.Tick(now);

            // Sweep dead references and handle immediate stun/charm/death/expiry revocations.
            for (int i = _entries.Count - 1; i >= 0; i--)
            {
                AdapterEntry entry = _entries[i];
                if (entry.Adapter == null || !entry.Adapter.isActiveAndEnabled)
                {
                    UnsubscribeBoss(entry);
                    int staleId = entry.Adapter != null ? entry.Adapter.AgentId : -1;
                    if (staleId >= 0)
                    {
                        if (pool.RevokeAgent(staleId, now, false)) TotalTokensRevoked++;
                        _entryByAgentId.Remove(staleId);
                    }
                    else
                    {
                        RemoveDeadEntryKey(entry);
                    }
                    _entries.RemoveAt(i);
                    _adapters.RemoveAt(i);
                    continue;
                }

                DirectedEnemyAdapter adapter = entry.Adapter;
                bool hasPoolToken = pool.HasActiveToken(adapter.AgentId);

                if (adapter.IsIncapacitated)
                {
                    if (hasPoolToken && pool.RevokeAgent(adapter.AgentId, now, false)) TotalTokensRevoked++;
                    entry.WaitSeconds = 0f;
                    adapter.HandleTokenRevoked();
                    continue;
                }

                if (adapter.HasToken && !hasPoolToken)
                {
                    adapter.HandleTokenRevoked();
                }
            }

            Vector3 targetPos = target != null ? target.position : transform.position;
            UpdateLineOfSight(targetPos);
            AssignRingSlots(targetPos);
            EvaluateTokens(now, dt, targetPos);

            int used = pool.UsedBudget;
            if (used > PeakUsedTokenBudget) PeakUsedTokenBudget = used;

            for (int i = 0; i < _entries.Count; i++)
            {
                AdapterEntry entry = _entries[i];
                if (entry.Adapter == null) continue;
                bool hasClearPath = entry.HasSlot && !entry.SlotBlocked;
                entry.Adapter.UpdateTacticalState(
                    targetPos,
                    hasClearPath || !entry.HasSlot,
                    entry.HasLos,
                    entry.SlotPosition,
                    entry.HasSlot,
                    dt);
            }
        }

        private void HandleBossStateChanged(BossEnemy boss)
        {
            if (boss == null) return;

            for (int i = 0; i < _entries.Count; i++)
            {
                AdapterEntry entry = _entries[i];
                if (entry.SubscribedBoss != boss) continue;

                bool phaseChanged = boss.Phase != entry.LastBossPhase;
                entry.LastBossPhase = boss.Phase;

                if (phaseChanged || boss.IsDead || boss.IsStunned)
                {
                    float now = CurrentClock;
                    if (EnsureTokenPool().RevokeAgent(entry.Adapter.AgentId, now, false)) TotalTokensRevoked++;
                    entry.WaitSeconds = 0f;
                    entry.Adapter.HandleTokenRevoked();

                    if (phaseChanged)
                    {
                        RevokeAllActiveTokens(now);
                    }
                }
                break;
            }
        }

        private void RevokeAllActiveTokens(float now)
        {
            AttackTokenPool pool = EnsureTokenPool();
            for (int i = 0; i < _entries.Count; i++)
            {
                AdapterEntry entry = _entries[i];
                if (entry.Adapter == null) continue;
                if (pool.RevokeAgent(entry.Adapter.AgentId, now, false))
                {
                    TotalTokensRevoked++;
                    entry.WaitSeconds = 0f;
                    entry.Adapter.HandleTokenRevoked();
                }
            }
        }

        private void ObserveLeasesBeforeTick(AttackTokenPool pool, float now)
        {
            if (pool.ActiveLeaseCount <= 0) return;
            for (int i = 0; i < _entries.Count; i++)
            {
                AdapterEntry entry = _entries[i];
                if (entry.Adapter == null) continue;
                if (!pool.TryGetActiveLease(entry.Adapter.AgentId, out AttackTokenLease lease)) continue;

                float age = now - lease.GrantedAt;
                if (age > MaxObservedLeaseAgeSeconds)
                {
                    MaxObservedLeaseAgeSeconds = age;
                }

                if (now >= lease.ExpiresAt)
                {
                    TotalLeasesExpired++;
                }
            }
        }

        private void UpdateLineOfSight(Vector3 targetPos)
        {
            int mask = config.ObstacleLayerMask;
            Vector3 targetEye = targetPos + Vector3.up * 0.9f;

            for (int i = 0; i < _entries.Count; i++)
            {
                AdapterEntry entry = _entries[i];
                if (entry.Adapter == null || mask == 0)
                {
                    entry.HasLos = true;
                    continue;
                }

                Vector3 agentEye = entry.Adapter.transform.position + Vector3.up * 0.9f;
                entry.HasLos = !Physics.Linecast(agentEye, targetEye, mask, QueryTriggerInteraction.Ignore);
            }
        }

        private void AssignRingSlots(Vector3 targetPos)
        {
            int slotCount = Mathf.Max(1, config.SlotCount);
            if (_innerRingSlots == null || _innerRingSlots.Length != slotCount)
            {
                AllocateRingBuffers();
            }

            TacticalSlotPlanner.ComputeRingPositions(targetPos, config.InnerRingRadius, slotCount, _innerRingSlots);
            TacticalSlotPlanner.ComputeRingPositions(targetPos, config.OuterRingRadius, slotCount, _outerRingSlots);

            for (int i = 0; i < slotCount; i++)
            {
                _innerSlotStates[i] = SlotGizmoState.Free;
                _outerSlotStates[i] = SlotGizmoState.Free;
            }

            _innerCandidates.Clear();
            _outerCandidates.Clear();

            for (int i = 0; i < _entries.Count; i++)
            {
                AdapterEntry entry = _entries[i];
                entry.HasSlot = false;
                entry.SlotBlocked = false;
                if (entry.Adapter == null || entry.Adapter.IsIncapacitated) continue;

                if (entry.Adapter.Role == CombatRole.Ranged)
                {
                    _outerCandidates.Add(entry);
                }
                else
                {
                    _innerCandidates.Add(entry);
                }
            }

            AssignGroupToRing(_innerCandidates, _innerRingSlots, _innerSlotStates, targetPos, _outerCandidates);
            AssignGroupToRing(_outerCandidates, _outerRingSlots, _outerSlotStates, targetPos, null);
        }

        private void AssignGroupToRing(
            List<AdapterEntry> group,
            Vector3[] ringSlots,
            SlotGizmoState[] gizmoStates,
            Vector3 targetPos,
            List<AdapterEntry> overflow)
        {
            if (group.Count == 0) return;

            EnsureAssignmentScratch(group.Count);
            _candidatePositions.Clear();
            for (int i = 0; i < group.Count; i++)
            {
                _candidatePositions.Add(group[i].Adapter.transform.position);
            }

            TacticalSlotPlanner.AssignSlots(targetPos, _candidatePositions, ringSlots, _assignmentScratch);

            for (int i = 0; i < group.Count; i++)
            {
                AdapterEntry entry = group[i];
                int slotIdx = _assignmentScratch[i];
                if (slotIdx < 0)
                {
                    if (overflow != null) overflow.Add(entry);
                    continue;
                }

                Vector3 candidate = ringSlots[slotIdx];
                bool safe = TacticalSlotPlanner.TryResolveSafeSlot(
                    candidate,
                    targetPos,
                    config.ObstacleLayerMask,
                    out Vector3 safePos);

                entry.HasSlot = true;
                entry.SlotPosition = safePos;
                entry.SlotBlocked = !safe;
                gizmoStates[slotIdx] = safe ? SlotGizmoState.Occupied : SlotGizmoState.Blocked;
            }
        }

        private void EvaluateTokens(float now, float dt, Vector3 targetPos)
        {
            AttackTokenPool pool = EnsureTokenPool();
            _pendingRequests.Clear();
            bool dualBossSync = IsDualBossSyncActive;
            bool blockBossGrants = dualBossSync && (HasActiveBossToken(pool) || now < _nextDualBossGrantAt);

            for (int i = 0; i < _entries.Count; i++)
            {
                AdapterEntry entry = _entries[i];
                DirectedEnemyAdapter adapter = entry.Adapter;
                if (adapter == null || adapter.IsIncapacitated) continue;

                if (pool.HasActiveToken(adapter.AgentId))
                {
                    entry.WaitSeconds = 0f;
                    continue;
                }

                entry.WaitSeconds += dt > 0f ? dt : 0f;
                bool isBoss = ResolveBoss(adapter) != null;
                if (isBoss && blockBossGrants)
                {
                    continue;
                }

                float distance = Vector3.Distance(adapter.transform.position, targetPos);
                bool bossImmune = isBoss && dualBossSync ? false : adapter.IsBossImmune;
                CombatRole role = isBoss ? CombatRole.Boss : adapter.Role;
                _pendingRequests.Add(new TokenRequest(
                    adapter.AgentId,
                    role,
                    adapter.TokenCost,
                    distance,
                    entry.HasLos,
                    entry.WaitSeconds,
                    bossImmune));
            }

            if (_pendingRequests.Count == 0) return;

            if (dualBossSync)
            {
                // Cap pending dual-boss requests to the single highest-wait/closest eligible boss
                // so two bosses cannot both be granted inside the same tick.
                int bestBossIdx = -1;
                float bestPriority = float.NegativeInfinity;
                for (int i = 0; i < _pendingRequests.Count; i++)
                {
                    TokenRequest req = _pendingRequests[i];
                    if (req.Role != CombatRole.Boss) continue;
                    float priority = AttackTokenPool.ComputePriority(req);
                    if (priority > bestPriority)
                    {
                        bestPriority = priority;
                        bestBossIdx = i;
                    }
                }
                if (bestBossIdx >= 0)
                {
                    for (int i = _pendingRequests.Count - 1; i >= 0; i--)
                    {
                        if (i != bestBossIdx && _pendingRequests[i].Role == CombatRole.Boss)
                        {
                            _pendingRequests.RemoveAt(i);
                        }
                    }
                }
            }

            pool.EvaluatePendingRequests(_pendingRequests, now, _grantedLeases);

            for (int i = 0; i < _grantedLeases.Count; i++)
            {
                AttackTokenLease lease = _grantedLeases[i];
                TotalTokensGranted++;
                _distinctAgentsGranted.Add(lease.AgentId);
                if (_entryByAgentId.TryGetValue(lease.AgentId, out AdapterEntry entry) && entry.Adapter != null)
                {
                    entry.WaitSeconds = 0f;
                    entry.Adapter.HandleTokenGranted(lease);
                }
            }
        }

        private void EnsureInitialized()
        {
            if (config == null) config = new CombatDirectorConfig();
            if (_tokenPool == null) _tokenPool = new AttackTokenPool(config);
            if (_innerRingSlots == null || _innerRingSlots.Length != Mathf.Max(1, config.SlotCount))
            {
                AllocateRingBuffers();
            }
        }

        private AttackTokenPool EnsureTokenPool()
        {
            if (_tokenPool == null)
            {
                if (config == null) config = new CombatDirectorConfig();
                _tokenPool = new AttackTokenPool(config);
            }
            return _tokenPool;
        }

        private void AllocateRingBuffers()
        {
            int slotCount = Mathf.Max(1, config.SlotCount);
            _innerRingSlots = new Vector3[slotCount];
            _outerRingSlots = new Vector3[slotCount];
            _innerSlotStates = new SlotGizmoState[slotCount];
            _outerSlotStates = new SlotGizmoState[slotCount];
        }

        private void EnsureAssignmentScratch(int count)
        {
            if (_assignmentScratch == null || _assignmentScratch.Length < count)
            {
                _assignmentScratch = new int[Mathf.Max(count, 8)];
            }
        }

        private void ResolveTargetIfMissing()
        {
            if (target != null) return;
            GameObject playerObj = GameObject.FindWithTag("Player");
            if (playerObj != null)
            {
                SetTarget(playerObj.transform);
                return;
            }
            PlayerController pc = FindAnyObjectByType<PlayerController>();
            if (pc != null)
            {
                SetTarget(pc.transform);
            }
        }

        private void UnsubscribeBoss(AdapterEntry entry)
        {
            if (entry != null && entry.SubscribedBoss != null)
            {
                entry.SubscribedBoss.StateChanged -= HandleBossStateChanged;
                entry.SubscribedBoss = null;
            }
        }

        private void RemoveDeadEntryKey(AdapterEntry entry)
        {
            int removeKey = -1;
            bool found = false;
            foreach (var kvp in _entryByAgentId)
            {
                if (kvp.Value == entry)
                {
                    removeKey = kvp.Key;
                    found = true;
                    break;
                }
            }
            if (found) _entryByAgentId.Remove(removeKey);
        }

        private void OnDrawGizmosSelected()
        {
            CombatDirectorConfig cfg = config ?? new CombatDirectorConfig();
            Vector3 center = target != null ? target.position : transform.position;
            int slotCount = Mathf.Max(1, cfg.SlotCount);

            DrawRingGizmo(center, cfg.InnerRingRadius, _innerRingSlots, _innerSlotStates, slotCount);
            DrawRingGizmo(center, cfg.OuterRingRadius, _outerRingSlots, _outerSlotStates, slotCount);

            if (_tokenPool == null || _entries.Count == 0) return;
            Gizmos.color = Color.red;
            for (int i = 0; i < _entries.Count; i++)
            {
                AdapterEntry entry = _entries[i];
                if (entry.Adapter == null) continue;
                if (_tokenPool.HasActiveToken(entry.Adapter.AgentId))
                {
                    Gizmos.DrawLine(center + Vector3.up * 0.5f, entry.Adapter.transform.position + Vector3.up * 0.5f);
                }
            }
        }

        private static void DrawRingGizmo(
            Vector3 center,
            float radius,
            Vector3[] slots,
            SlotGizmoState[] states,
            int slotCount)
        {
            Gizmos.color = new Color(0.75f, 0.75f, 0.75f, 0.5f);
            const int segments = 32;
            Vector3 prev = center + new Vector3(radius, 0.1f, 0f);
            for (int i = 1; i <= segments; i++)
            {
                float angle = (i / (float)segments) * Mathf.PI * 2f;
                Vector3 next = center + new Vector3(Mathf.Cos(angle) * radius, 0.1f, Mathf.Sin(angle) * radius);
                Gizmos.DrawLine(prev, next);
                prev = next;
            }

            Vector3[] drawSlots = slots;
            if (drawSlots == null || drawSlots.Length != slotCount)
            {
                drawSlots = TacticalSlotPlanner.ComputeRingPositions(center, radius, slotCount);
            }

            for (int i = 0; i < drawSlots.Length; i++)
            {
                SlotGizmoState state = states != null && i < states.Length ? states[i] : SlotGizmoState.Free;
                switch (state)
                {
                    case SlotGizmoState.Occupied: Gizmos.color = Color.green; break;
                    case SlotGizmoState.Blocked: Gizmos.color = Color.yellow; break;
                    default: Gizmos.color = Color.gray; break;
                }
                Gizmos.DrawSphere(drawSlots[i] + Vector3.up * 0.15f, 0.2f);
            }
        }
    }
}
