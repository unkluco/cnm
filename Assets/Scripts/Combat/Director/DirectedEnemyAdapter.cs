using LightSouls.Combat.Bosses;
using LightSouls.Combat.Enemies;
using UnityEngine;
using UnityEngine.AI;

namespace LightSouls.Combat.Director
{
    /// <summary>
    /// Bridges an EnemyBase or BossEnemy (or standalone test GameObject) to CombatDirector
    /// and drives its TacticalTreeRunner lifecycle safely.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DirectedEnemyAdapter : MonoBehaviour
    {
        private static int _nextAgentId = 1;

        [SerializeField] private CombatDirector director;
        [SerializeField] private bool overrideRole;
        [SerializeField] private CombatRole roleOverride = CombatRole.MeleeFodder;
        [SerializeField, Min(0.2f)] private float preferredAttackRange = 2.0f;
        [SerializeField] private bool bossImmune;

        private const float RecoveryRepathCooldown = 0.35f;

        private int _agentId;
        private EnemyBase _enemy;
        private BossEnemy _boss;
        private TacticalContext _context;
        private TacticalTreeRunner _runner;
        private StallTracker _stallTracker;
        private AttackTokenLease _activeLease;
        private bool _hasToken;
        private bool _hasBoundComponents;
        private float _nextRecoveryRepathAt;
        private Vector3 _cachedRecoveryDestination;
        private bool _hasRecoveryDestination;

        public int AgentId
        {
            get
            {
                if (_agentId == 0) _agentId = _nextAgentId++;
                return _agentId;
            }
        }

        public EnemyBase Enemy => _enemy;
        public BossEnemy Boss => _boss;
        public CombatDirector Director => director;
        public TacticalContext Context => EnsureContext();
        public TacticalTreeRunner TreeRunner => EnsureRunner();
        public TacticalState CurrentState => EnsureContext().DesiredState;
        public bool IsDirected => director != null && isActiveAndEnabled;
        public bool CanExecuteDirectedAttack => !IsDirected || HasToken;
        public bool HasToken => _hasToken;
        public AttackTokenLease ActiveLease => _activeLease;
        public Vector3 AssignedSlotPosition { get; private set; }
        public bool HasAssignedSlot { get; private set; }
        public bool IsBossImmune => bossImmune;
        public float PreferredAttackRange => preferredAttackRange;

        public bool IsDead => _enemy != null && _enemy.IsDead;
        public bool IsStunned => _enemy != null && _enemy.IsStunned;
        public bool IsCharmed => _enemy != null && _enemy.IsCharmed;
        public bool IsIncapacitated => IsDead || IsStunned || IsCharmed;

        public float HpRatio
        {
            get
            {
                if (_enemy == null || _enemy.MaxHealth <= 0f) return 1f;
                return Mathf.Clamp01(_enemy.CurrentHealth / _enemy.MaxHealth);
            }
        }

        public CombatRole Role
        {
            get
            {
                if (overrideRole) return roleOverride;
                if (_boss != null) return CombatRole.Boss;
                if (_enemy is RangedEnemy) return CombatRole.Ranged;
                if (_enemy is SpecialEnemy special)
                {
                    switch (special.Kind)
                    {
                        case SpecialEnemyKind.EmberMage:
                        case SpecialEnemyKind.FrostMage:
                        case SpecialEnemyKind.StormArcher:
                        case SpecialEnemyKind.LightPriest:
                            return CombatRole.Ranged;
                        default:
                            return CombatRole.Elite;
                    }
                }
                return CombatRole.MeleeFodder;
            }
        }

        public int TokenCost => CombatDirectorConfig.GetDefaultTokenCost(Role);

        public bool WantsMove
        {
            get
            {
                TacticalState state = EnsureContext().DesiredState;
                return state == TacticalState.Engage ||
                       state == TacticalState.Flank ||
                       state == TacticalState.OrbitWait ||
                       state == TacticalState.Retreat;
            }
        }

        public void ConfigureRole(CombatRole role, bool isBossImmune = false)
        {
            overrideRole = true;
            roleOverride = role;
            bossImmune = isBossImmune;
        }

        public void SetPreferredAttackRange(float range)
        {
            preferredAttackRange = Mathf.Max(0.2f, range);
        }

        public void SetDirector(CombatDirector newDirector)
        {
            if (director == newDirector) return;

            if (director != null)
            {
                director.Unregister(this);
            }

            director = newDirector;

            if (director != null && isActiveAndEnabled)
            {
                director.Register(this);
            }
        }

        private void Awake()
        {
            BindComponents();
            EnsureRunner();
            EnsureStallTracker();
        }

        private void OnEnable()
        {
            BindComponents();
            EnsureRunner();
            EnsureStallTracker().Reset(transform.position);
            _hasRecoveryDestination = false;
            _nextRecoveryRepathAt = 0f;

            if (director == null)
            {
                director = CombatDirector.FindActive();
            }

            if (director != null)
            {
                director.Register(this);
            }
        }

        private void OnDisable()
        {
            AbortTacticalTree();
            if (director != null)
            {
                director.Unregister(this);
            }
        }

        private void OnDestroy()
        {
            AbortTacticalTree();
            if (director != null)
            {
                director.Unregister(this);
            }
        }

        public void NotifyAttackCompleted()
        {
            if (director != null)
            {
                director.NotifyAttackCompleted(this);
            }
        }

        public bool TryGetNavigationTarget(NavMeshAgent agent, Vector3 targetPos, out Vector3 destination)
        {
            bool pathBlocked = agent != null &&
                               agent.isOnNavMesh &&
                               !agent.pathPending &&
                               agent.pathStatus != NavMeshPathStatus.PathComplete;
            bool needsRecovery = pathBlocked || Context.IsStalled;

            if (needsRecovery)
            {
                if (_hasRecoveryDestination && Time.time < _nextRecoveryRepathAt)
                {
                    destination = _cachedRecoveryDestination;
                    return true;
                }

                float innerRadius = 2.2f;
                float outerRadius = 4.2f;
                int obstacleMask = 1 << 8;
                if (director != null && director.Config != null)
                {
                    innerRadius = director.Config.InnerRingRadius;
                    outerRadius = director.Config.OuterRingRadius;
                    obstacleMask = director.Config.ObstacleLayerMask;
                }

                float primaryRadius = Role == CombatRole.Ranged ? outerRadius : innerRadius;
                float fallbackRadius = Role == CombatRole.Ranged ? outerRadius + 1.25f : outerRadius;

                Vector3 chosen;
                if (TacticalSlotPlanner.TryFindFlankRecoverySlot(
                        transform.position,
                        targetPos,
                        primaryRadius,
                        fallbackRadius,
                        obstacleMask,
                        out Vector3 flankPos))
                {
                    chosen = flankPos;
                }
                else
                {
                    chosen = HasAssignedSlot ? AssignedSlotPosition : targetPos;
                }

                _cachedRecoveryDestination = chosen;
                _hasRecoveryDestination = true;
                _nextRecoveryRepathAt = Time.time + RecoveryRepathCooldown;
                destination = chosen;
                return true;
            }

            // Hold the recovery destination until cooldown expires so pathPending frames do not thrash it away.
            if (_hasRecoveryDestination && Time.time < _nextRecoveryRepathAt)
            {
                destination = _cachedRecoveryDestination;
                return true;
            }

            _hasRecoveryDestination = false;
            if (!_hasToken && HasAssignedSlot)
            {
                destination = AssignedSlotPosition;
                return true;
            }

            destination = targetPos;
            return true;
        }

        public void AbortTacticalTree()
        {
            _hasToken = false;
            _activeLease = default;
            if (_runner != null && _context != null)
            {
                _context.HasToken = false;
                _context.IsDead = IsDead;
                _context.IsStunned = IsStunned;
                _context.IsCharmed = IsCharmed;
                _runner.Abort(_context);
            }
        }

        internal void HandleTokenGranted(AttackTokenLease lease)
        {
            _hasToken = true;
            _activeLease = lease;
            _hasRecoveryDestination = false;
            _nextRecoveryRepathAt = 0f;
            EnsureContext().HasToken = true;
        }

        internal void HandleTokenRevoked()
        {
            bool hadToken = _hasToken;
            _hasToken = false;
            _activeLease = default;

            TacticalContext ctx = EnsureContext();
            ctx.HasToken = false;
            ctx.IsDead = IsDead;
            ctx.IsStunned = IsStunned;
            ctx.IsCharmed = IsCharmed;

            if (hadToken || ctx.IsIncapacitated)
            {
                EnsureRunner().Abort(ctx);
            }
        }

        internal void UpdateTacticalState(
            Vector3 targetPos,
            bool hasClearPath,
            bool hasLos,
            Vector3 slotPos,
            bool hasSlot,
            float dt)
        {
            AssignedSlotPosition = slotPos;
            HasAssignedSlot = hasSlot;

            TacticalContext ctx = EnsureContext();
            ctx.DeltaTime = dt;
            ctx.HpRatio = HpRatio;
            ctx.HasToken = _hasToken;
            ctx.IsBoss = Role == CombatRole.Boss;
            ctx.IsRanged = Role == CombatRole.Ranged;
            ctx.IsDead = IsDead;
            ctx.IsStunned = IsStunned;
            ctx.IsCharmed = IsCharmed;
            ctx.HasClearPath = hasClearPath && hasLos;

            float dist = Vector3.Distance(transform.position, targetPos);
            ctx.InAttackRange = dist <= preferredAttackRange;

            if (ctx.IsIncapacitated)
            {
                EnsureRunner().Abort(ctx);
                ctx.SetState(TacticalState.Idle);
                EnsureStallTracker().Reset(transform.position);
                return;
            }

            ctx.IsStalled = EnsureStallTracker().Update(transform.position, dt, WantsMove);
            EnsureRunner().Tick(ctx);
        }

        private void BindComponents()
        {
            if (_hasBoundComponents) return;
            _enemy = GetComponent<EnemyBase>();
            _boss = GetComponent<BossEnemy>();
            _hasBoundComponents = true;
        }

        private TacticalContext EnsureContext()
        {
            if (_context == null) _context = new TacticalContext();
            return _context;
        }

        private TacticalTreeRunner EnsureRunner()
        {
            if (_runner == null)
            {
                _runner = new TacticalTreeRunner(TacticalTreeBuilder.CreateDefaultEnemyTree());
            }
            return _runner;
        }

        private StallTracker EnsureStallTracker()
        {
            if (_stallTracker == null)
            {
                float timeout = director != null && director.Config != null
                    ? director.Config.StallTimeoutSeconds
                    : 1.25f;
                _stallTracker = new StallTracker(timeout);
            }
            return _stallTracker;
        }
    }
}
