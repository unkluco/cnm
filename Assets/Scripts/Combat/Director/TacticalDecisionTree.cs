using System;
using System.Collections.Generic;

namespace LightSouls.Combat.Director
{
    public enum TacticalState
    {
        Idle,
        Engage,
        Telegraph,
        Flank,
        OrbitWait,
        Retreat
    }

    public enum BTStatus
    {
        Running,
        Success,
        Failure
    }

    /// <summary>
    /// Mutable blackboard shared by a single enemy's tactical behavior tree.
    /// </summary>
    public sealed class TacticalContext
    {
        public float HpRatio = 1f;
        public bool HasToken;
        public bool InAttackRange;
        public bool HasClearPath = true;
        public bool IsStalled;
        public bool IsBoss;
        public bool IsRanged;
        public bool IsStunned;
        public bool IsCharmed;
        public bool IsDead;
        public TacticalState DesiredState = TacticalState.Idle;
        public int TelegraphCanceledCount;
        public float StateElapsed;
        public float DeltaTime;
        public Action<TacticalState> OnStateChanged;

        internal TacticalTreeRunner ActiveRunner;

        public bool IsIncapacitated => IsDead || IsStunned || IsCharmed;

        public void SetState(TacticalState state)
        {
            if (DesiredState == state)
            {
                StateElapsed += DeltaTime > 0f ? DeltaTime : 0f;
                return;
            }

            DesiredState = state;
            StateElapsed = 0f;
            OnStateChanged?.Invoke(state);
        }

        internal void NotifyActionStarted(BTActionNode action)
        {
            if (ActiveRunner != null)
            {
                ActiveRunner.RegisterActiveAction(action);
            }
        }

        internal void NotifyActionEnded(BTActionNode action)
        {
            if (ActiveRunner != null)
            {
                ActiveRunner.UnregisterActiveAction(action);
            }
        }
    }

    public interface IBTNode
    {
        string Name { get; }
        BTStatus Tick(TacticalContext context);
        void Abort(TacticalContext context);
    }

    /// <summary>
    /// Leaf action node with lifecycle hooks. OnEnd is guaranteed to run once on finish, preemption, or Abort.
    /// </summary>
    public sealed class BTActionNode : IBTNode
    {
        private readonly Action<TacticalContext> _onStart;
        private readonly Func<TacticalContext, BTStatus> _onTick;
        private readonly Action<TacticalContext> _onEnd;
        private bool _isActive;

        public string Name { get; }
        public bool IsActive => _isActive;

        public BTActionNode(
            string name,
            Func<TacticalContext, BTStatus> onTick,
            Action<TacticalContext> onStart = null,
            Action<TacticalContext> onEnd = null)
        {
            Name = name ?? nameof(BTActionNode);
            _onTick = onTick;
            _onStart = onStart;
            _onEnd = onEnd;
        }

        public BTStatus Tick(TacticalContext context)
        {
            if (!_isActive)
            {
                _isActive = true;
                context?.NotifyActionStarted(this);
                _onStart?.Invoke(context);
            }

            BTStatus status = _onTick != null ? _onTick(context) : BTStatus.Success;
            if (status != BTStatus.Running)
            {
                EndInternal(context, true);
            }

            return status;
        }

        public void Abort(TacticalContext context)
        {
            EndInternal(context, true);
        }

        private void EndInternal(TacticalContext context, bool notifyRunner)
        {
            if (!_isActive) return;
            _isActive = false;
            if (notifyRunner)
            {
                context?.NotifyActionEnded(this);
            }
            _onEnd?.Invoke(context);
        }
    }

    /// <summary>
    /// Runs children in order; resumes from the currently running child until failure or completion.
    /// </summary>
    public sealed class BTSequenceNode : IBTNode
    {
        private readonly IBTNode[] _children;
        private int _activeIndex;

        public string Name { get; }

        public BTSequenceNode(string name, params IBTNode[] children)
        {
            Name = name ?? nameof(BTSequenceNode);
            _children = children ?? Array.Empty<IBTNode>();
        }

        public BTStatus Tick(TacticalContext context)
        {
            while (_activeIndex < _children.Length)
            {
                IBTNode child = _children[_activeIndex];
                if (child == null)
                {
                    _activeIndex++;
                    continue;
                }

                BTStatus status = child.Tick(context);
                if (status == BTStatus.Running)
                {
                    return BTStatus.Running;
                }

                if (status == BTStatus.Failure)
                {
                    _activeIndex = 0;
                    return BTStatus.Failure;
                }

                _activeIndex++;
            }

            _activeIndex = 0;
            return BTStatus.Success;
        }

        public void Abort(TacticalContext context)
        {
            if (_activeIndex >= 0 && _activeIndex < _children.Length && _children[_activeIndex] != null)
            {
                _children[_activeIndex].Abort(context);
            }
            _activeIndex = 0;
        }
    }

    /// <summary>
    /// Priority selector evaluated from index 0 every tick; higher-priority branches preempt running ones.
    /// </summary>
    public sealed class BTSelectorNode : IBTNode
    {
        private readonly IBTNode[] _children;
        private int _activeIndex = -1;

        public string Name { get; }

        public BTSelectorNode(string name, params IBTNode[] children)
        {
            Name = name ?? nameof(BTSelectorNode);
            _children = children ?? Array.Empty<IBTNode>();
        }

        public BTStatus Tick(TacticalContext context)
        {
            for (int i = 0; i < _children.Length; i++)
            {
                IBTNode child = _children[i];
                if (child == null) continue;

                BTStatus status = child.Tick(context);
                if (status == BTStatus.Failure)
                {
                    continue;
                }

                if (_activeIndex >= 0 && _activeIndex != i && _activeIndex < _children.Length)
                {
                    _children[_activeIndex]?.Abort(context);
                }

                _activeIndex = status == BTStatus.Running ? i : -1;
                return status;
            }

            if (_activeIndex >= 0 && _activeIndex < _children.Length)
            {
                _children[_activeIndex]?.Abort(context);
            }
            _activeIndex = -1;
            return BTStatus.Failure;
        }

        public void Abort(TacticalContext context)
        {
            if (_activeIndex >= 0 && _activeIndex < _children.Length)
            {
                _children[_activeIndex]?.Abort(context);
            }
            _activeIndex = -1;
        }
    }

    /// <summary>
    /// Utility selector over a fixed array of (scorer, child) pairs with zero LINQ and zero per-tick allocations.
    /// Preempts the previously active child cleanly when another branch outscores it.
    /// </summary>
    public sealed class BTUtilitySelectorNode : IBTNode
    {
        private readonly (Func<TacticalContext, float> scorer, IBTNode child)[] _options;
        private readonly float[] _scores;
        private readonly bool[] _tried;
        private int _activeIndex = -1;

        public string Name { get; }

        public BTUtilitySelectorNode(string name, (Func<TacticalContext, float> scorer, IBTNode child)[] options)
        {
            Name = name ?? nameof(BTUtilitySelectorNode);
            _options = options ?? Array.Empty<(Func<TacticalContext, float>, IBTNode)>();
            _scores = new float[_options.Length];
            _tried = new bool[_options.Length];
        }

        public BTStatus Tick(TacticalContext context)
        {
            for (int i = 0; i < _options.Length; i++)
            {
                _tried[i] = false;
                var scorer = _options[i].scorer;
                float score = scorer != null && _options[i].child != null ? scorer(context) : float.NegativeInfinity;
                _scores[i] = float.IsNaN(score) ? float.NegativeInfinity : score;
            }

            for (int attempt = 0; attempt < _options.Length; attempt++)
            {
                int bestIndex = -1;
                float bestScore = 0f;

                for (int i = 0; i < _options.Length; i++)
                {
                    if (_tried[i]) continue;
                    if (_scores[i] > bestScore)
                    {
                        bestScore = _scores[i];
                        bestIndex = i;
                    }
                }

                if (bestIndex < 0) break;
                _tried[bestIndex] = true;

                // Abort previous running branch before entering a higher-scoring replacement.
                if (_activeIndex >= 0 && _activeIndex != bestIndex)
                {
                    _options[_activeIndex].child?.Abort(context);
                    _activeIndex = -1;
                }

                BTStatus status = _options[bestIndex].child.Tick(context);
                if (status == BTStatus.Failure)
                {
                    if (_activeIndex == bestIndex) _activeIndex = -1;
                    continue;
                }

                _activeIndex = status == BTStatus.Running ? bestIndex : -1;
                return status;
            }

            if (_activeIndex >= 0)
            {
                _options[_activeIndex].child?.Abort(context);
                _activeIndex = -1;
            }
            return BTStatus.Failure;
        }

        public void Abort(TacticalContext context)
        {
            if (_activeIndex >= 0 && _activeIndex < _options.Length)
            {
                _options[_activeIndex].child?.Abort(context);
            }
            _activeIndex = -1;
        }
    }

    /// <summary>
    /// Executes a tactical tree while tracking active leaf actions so Abort/Reset always invokes OnEnd.
    /// </summary>
    public sealed class TacticalTreeRunner
    {
        private readonly IBTNode _root;
        private readonly List<BTActionNode> _activeActions = new List<BTActionNode>(4);

        public IBTNode Root => _root;
        public int ActiveActionCount => _activeActions.Count;

        public TacticalTreeRunner(IBTNode root)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
        }

        public BTStatus Tick(TacticalContext context)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));

            TacticalTreeRunner previous = context.ActiveRunner;
            context.ActiveRunner = this;
            try
            {
                return _root.Tick(context);
            }
            finally
            {
                context.ActiveRunner = previous;
            }
        }

        public void Abort(TacticalContext context)
        {
            if (context == null) return;

            TacticalTreeRunner previous = context.ActiveRunner;
            context.ActiveRunner = this;
            try
            {
                _root.Abort(context);

                // Safety sweep in case any custom composite dropped a running action reference.
                for (int i = _activeActions.Count - 1; i >= 0; i--)
                {
                    _activeActions[i].Abort(context);
                }
                _activeActions.Clear();
            }
            finally
            {
                context.ActiveRunner = previous;
            }
        }

        public void Reset(TacticalContext context)
        {
            Abort(context);
        }

        internal void RegisterActiveAction(BTActionNode action)
        {
            if (action != null && !_activeActions.Contains(action))
            {
                _activeActions.Add(action);
            }
        }

        internal void UnregisterActiveAction(BTActionNode action)
        {
            if (action != null)
            {
                _activeActions.Remove(action);
            }
        }
    }

    public static class TacticalTreeBuilder
    {
        public static IBTNode CreateDefaultEnemyTree()
        {
            var incapacitatedGuard = new BTActionNode(
                "Incapacitated",
                ctx =>
                {
                    if (!ctx.IsIncapacitated) return BTStatus.Failure;
                    ctx.SetState(TacticalState.Idle);
                    return BTStatus.Success;
                });

            var retreatNode = new BTActionNode(
                "Retreat",
                ctx =>
                {
                    if (ctx.IsBoss || ctx.HpRatio > 0.25f) return BTStatus.Failure;
                    ctx.SetState(TacticalState.Retreat);
                    return BTStatus.Running;
                });

            var telegraphNode = new BTActionNode(
                "Telegraph",
                ctx =>
                {
                    if (!ctx.HasToken || !ctx.InAttackRange || !ctx.HasClearPath) return BTStatus.Failure;
                    ctx.SetState(TacticalState.Telegraph);
                    return BTStatus.Running;
                },
                onStart: ctx => ctx.SetState(TacticalState.Telegraph),
                onEnd: ctx =>
                {
                    if (ctx != null && (ctx.IsIncapacitated || !ctx.HasToken || !ctx.HasClearPath))
                    {
                        ctx.TelegraphCanceledCount++;
                    }
                });

            var engageNode = new BTActionNode(
                "Engage",
                ctx =>
                {
                    if (!ctx.HasToken || ctx.InAttackRange) return BTStatus.Failure;
                    ctx.SetState(TacticalState.Engage);
                    return BTStatus.Running;
                });

            var flankNode = new BTActionNode(
                "Flank",
                ctx =>
                {
                    ctx.SetState(TacticalState.Flank);
                    return BTStatus.Running;
                });

            var orbitWaitNode = new BTActionNode(
                "OrbitWait",
                ctx =>
                {
                    ctx.SetState(TacticalState.OrbitWait);
                    return BTStatus.Running;
                });

            var tacticalUtility = new BTUtilitySelectorNode(
                "TacticalUtility",
                new (Func<TacticalContext, float>, IBTNode)[]
                {
                    (ScoreRetreat, retreatNode),
                    (ScoreTelegraph, telegraphNode),
                    (ScoreFlank, flankNode),
                    (ScoreEngage, engageNode),
                    (ScoreOrbitWait, orbitWaitNode)
                });

            return new BTSelectorNode("RootTacticalSelector", incapacitatedGuard, tacticalUtility);
        }

        private static float ScoreRetreat(TacticalContext ctx)
        {
            if (ctx.IsBoss || ctx.HpRatio > 0.25f) return 0f;
            return 100f + (0.25f - ctx.HpRatio) * 40f;
        }

        private static float ScoreTelegraph(TacticalContext ctx)
        {
            if (!ctx.HasToken || !ctx.InAttackRange || !ctx.HasClearPath) return 0f;
            return ctx.IsBoss ? 100f : 90f;
        }

        private static float ScoreFlank(TacticalContext ctx)
        {
            if (ctx.IsStalled) return 85f;
            if (!ctx.HasClearPath && ctx.HasToken) return 80f;
            if (!ctx.HasClearPath) return 45f;
            return 0f;
        }

        private static float ScoreEngage(TacticalContext ctx)
        {
            if (!ctx.HasToken || ctx.InAttackRange) return 0f;
            if (!ctx.HasClearPath) return 0f;
            return ctx.IsStalled ? 35f : 75f;
        }

        private static float ScoreOrbitWait(TacticalContext ctx)
        {
            return ctx.IsRanged ? 35f : 30f;
        }
    }
}
