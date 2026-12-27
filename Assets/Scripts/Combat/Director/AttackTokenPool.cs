using System;
using System.Collections.Generic;

namespace LightSouls.Combat.Director
{
    public readonly struct AttackTokenLease
    {
        public int LeaseId { get; }
        public int AgentId { get; }
        public int Cost { get; }
        public float GrantedAt { get; }
        public float ExpiresAt { get; }
        public bool IsBossOverride { get; }
        public bool IsValid => LeaseId > 0;

        public AttackTokenLease(int leaseId, int agentId, int cost, float grantedAt, float expiresAt, bool isBossOverride)
        {
            LeaseId = leaseId;
            AgentId = agentId;
            Cost = cost;
            GrantedAt = grantedAt;
            ExpiresAt = expiresAt;
            IsBossOverride = isBossOverride;
        }
    }

    public readonly struct TokenRequest
    {
        public int AgentId { get; }
        public CombatRole Role { get; }
        public int Cost { get; }
        public float Distance { get; }
        public bool HasLos { get; }
        public float WaitSeconds { get; }
        public bool IsBossImmune { get; }

        public TokenRequest(
            int agentId,
            CombatRole role,
            int cost,
            float distance,
            bool hasLos,
            float waitSeconds,
            bool isBossImmune = false)
        {
            AgentId = agentId;
            Role = role;
            Cost = cost;
            Distance = distance;
            HasLos = hasLos;
            WaitSeconds = waitSeconds;
            IsBossImmune = isBossImmune;
        }
    }

    /// <summary>
    /// Weighted attack-token pool with deterministic priority scoring, per-unit cooldowns,
    /// wait-time fairness, immediate revocation, and lease-expiry sweeping to prevent deadlocks.
    /// </summary>
    public sealed class AttackTokenPool
    {
        private readonly struct LeaseEntry
        {
            public readonly AttackTokenLease Lease;
            public readonly int ChargedCost;

            public LeaseEntry(AttackTokenLease lease, int chargedCost)
            {
                Lease = lease;
                ChargedCost = chargedCost;
            }
        }

        private readonly struct ScoredCandidate
        {
            public readonly TokenRequest Request;
            public readonly int ResolvedCost;
            public readonly float Score;

            public ScoredCandidate(in TokenRequest request, int resolvedCost, float score)
            {
                Request = request;
                ResolvedCost = resolvedCost;
                Score = score;
            }
        }

        private sealed class ScoredCandidateComparer : IComparer<ScoredCandidate>
        {
            public static readonly ScoredCandidateComparer Instance = new ScoredCandidateComparer();

            public int Compare(ScoredCandidate a, ScoredCandidate b)
            {
                int cmp = b.Score.CompareTo(a.Score);
                if (cmp != 0) return cmp;
                cmp = b.Request.WaitSeconds.CompareTo(a.Request.WaitSeconds);
                if (cmp != 0) return cmp;
                cmp = a.Request.Distance.CompareTo(b.Request.Distance);
                if (cmp != 0) return cmp;
                return a.Request.AgentId.CompareTo(b.Request.AgentId);
            }
        }

        private readonly CombatDirectorConfig _config;
        private readonly Dictionary<int, LeaseEntry> _leasesById = new Dictionary<int, LeaseEntry>();
        private readonly Dictionary<int, int> _leaseIdByAgent = new Dictionary<int, int>();
        private readonly Dictionary<int, float> _cooldownUntilByAgent = new Dictionary<int, float>();
        private readonly List<int> _expiredScratch = new List<int>(8);
        private readonly List<ScoredCandidate> _scoredScratch = new List<ScoredCandidate>(16);

        private int _nextLeaseId = 1;
        private int _usedBudget;

        public AttackTokenPool(CombatDirectorConfig config = null)
        {
            _config = config ?? new CombatDirectorConfig();
        }

        public int MaxBudget => Math.Max(0, _config.MaxTokenBudget);
        public int UsedBudget => _usedBudget;
        public int AvailableBudget => Math.Max(0, MaxBudget - _usedBudget);
        public int ActiveLeaseCount => _leasesById.Count;

        public bool HasActiveToken(int agentId)
        {
            return _leaseIdByAgent.ContainsKey(agentId);
        }

        public bool TryGetActiveLease(int agentId, out AttackTokenLease lease)
        {
            if (_leaseIdByAgent.TryGetValue(agentId, out int leaseId) &&
                _leasesById.TryGetValue(leaseId, out LeaseEntry entry))
            {
                lease = entry.Lease;
                return true;
            }

            lease = default;
            return false;
        }

        public bool IsOnCooldown(int agentId, float now)
        {
            return _cooldownUntilByAgent.TryGetValue(agentId, out float readyAt) && now < readyAt;
        }

        public float GetCooldownRemaining(int agentId, float now)
        {
            if (_cooldownUntilByAgent.TryGetValue(agentId, out float readyAt) && now < readyAt)
            {
                return readyAt - now;
            }
            return 0f;
        }

        public static float ComputePriority(in TokenRequest request)
        {
            float wait = request.WaitSeconds > 0f && !float.IsNaN(request.WaitSeconds) ? request.WaitSeconds : 0f;
            float dist = request.Distance > 0f && !float.IsNaN(request.Distance) ? request.Distance : 0f;
            float losBonus = request.HasLos ? 1.5f : -1.0f;
            float rolePriority = CombatDirectorConfig.GetRolePriority(request.Role);
            return wait * 2.0f + losBonus + rolePriority - dist * 0.2f;
        }

        public bool TryRequestToken(in TokenRequest request, float now, out AttackTokenLease lease)
        {
            Tick(now);
            int cost = ResolveCost(request);
            return TryGrantInternal(request, cost, now, out lease);
        }

        public void EvaluatePendingRequests(IReadOnlyList<TokenRequest> candidates, float now, List<AttackTokenLease> granted)
        {
            if (granted == null)
            {
                throw new ArgumentNullException(nameof(granted));
            }

            granted.Clear();
            if (candidates == null || candidates.Count == 0)
            {
                Tick(now);
                return;
            }

            Tick(now);
            _scoredScratch.Clear();

            for (int i = 0; i < candidates.Count; i++)
            {
                TokenRequest req = candidates[i];
                if (_leaseIdByAgent.ContainsKey(req.AgentId)) continue;
                if (!req.IsBossImmune && IsOnCooldown(req.AgentId, now)) continue;

                int cost = ResolveCost(req);
                if (!req.IsBossImmune && cost > AvailableBudget) continue;

                _scoredScratch.Add(new ScoredCandidate(req, cost, ComputePriority(req)));
            }

            if (_scoredScratch.Count == 0) return;

            _scoredScratch.Sort(ScoredCandidateComparer.Instance);

            for (int i = 0; i < _scoredScratch.Count; i++)
            {
                ScoredCandidate candidate = _scoredScratch[i];
                if (TryGrantInternal(candidate.Request, candidate.ResolvedCost, now, out AttackTokenLease lease))
                {
                    granted.Add(lease);
                }
            }
        }

        public bool ReleaseToken(int leaseId, float now, bool applyCooldown = true)
        {
            if (!_leasesById.TryGetValue(leaseId, out LeaseEntry entry))
            {
                return false;
            }

            _leasesById.Remove(leaseId);
            _leaseIdByAgent.Remove(entry.Lease.AgentId);

            // Only subtract the exact amount originally charged so boss overrides never underflow budget.
            _usedBudget = Math.Max(0, _usedBudget - entry.ChargedCost);

            if (applyCooldown)
            {
                float cd = Math.Max(0f, _config.UnitCooldownSeconds);
                if (cd > 0f)
                {
                    _cooldownUntilByAgent[entry.Lease.AgentId] = now + cd;
                }
            }

            return true;
        }

        public bool RevokeAgent(int agentId, float now, bool applyCooldown = false)
        {
            if (!_leaseIdByAgent.TryGetValue(agentId, out int leaseId))
            {
                return false;
            }

            return ReleaseToken(leaseId, now, applyCooldown);
        }

        public void Tick(float now)
        {
            if (_leasesById.Count > 0)
            {
                _expiredScratch.Clear();
                foreach (var kvp in _leasesById)
                {
                    if (now >= kvp.Value.Lease.ExpiresAt)
                    {
                        _expiredScratch.Add(kvp.Key);
                    }
                }

                for (int i = 0; i < _expiredScratch.Count; i++)
                {
                    ReleaseToken(_expiredScratch[i], now, true);
                }
            }

            if (_cooldownUntilByAgent.Count > 0)
            {
                _expiredScratch.Clear();
                foreach (var kvp in _cooldownUntilByAgent)
                {
                    if (now >= kvp.Value)
                    {
                        _expiredScratch.Add(kvp.Key);
                    }
                }

                for (int i = 0; i < _expiredScratch.Count; i++)
                {
                    _cooldownUntilByAgent.Remove(_expiredScratch[i]);
                }
            }
        }

        public void Clear()
        {
            _leasesById.Clear();
            _leaseIdByAgent.Clear();
            _cooldownUntilByAgent.Clear();
            _expiredScratch.Clear();
            _scoredScratch.Clear();
            _usedBudget = 0;
        }

        private static int ResolveCost(in TokenRequest request)
        {
            return request.Cost > 0 ? request.Cost : CombatDirectorConfig.GetDefaultTokenCost(request.Role);
        }

        private bool TryGrantInternal(in TokenRequest request, int cost, float now, out AttackTokenLease lease)
        {
            if (_leaseIdByAgent.ContainsKey(request.AgentId))
            {
                lease = default;
                return false;
            }

            if (!request.IsBossImmune && IsOnCooldown(request.AgentId, now))
            {
                lease = default;
                return false;
            }

            int available = AvailableBudget;
            int chargedCost;
            if (available >= cost)
            {
                chargedCost = cost;
            }
            else if (request.IsBossImmune)
            {
                // Boss immune bypass grants cleanly without overflowing or leaking budget accounting.
                chargedCost = 0;
            }
            else
            {
                lease = default;
                return false;
            }

            float leaseDuration = Math.Max(0.01f, _config.DefaultLeaseSeconds);
            int leaseId = _nextLeaseId++;
            lease = new AttackTokenLease(leaseId, request.AgentId, cost, now, now + leaseDuration, request.IsBossImmune);

            _leasesById[leaseId] = new LeaseEntry(lease, chargedCost);
            _leaseIdByAgent[request.AgentId] = leaseId;
            _usedBudget += chargedCost;
            _cooldownUntilByAgent.Remove(request.AgentId);
            return true;
        }
    }
}
