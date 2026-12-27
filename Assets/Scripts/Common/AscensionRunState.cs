using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LightSouls.Common
{
    public enum AscensionMutatorId
    {
        SwiftFoes = 0,
        DenseSpikes = 1,
        TightClashWindow = 2,
        ArmoredHorde = 3,
        RelentlessTempo = 4,
        ScorchingArena = 5
    }

    [Serializable]
    public struct AscensionRunSnapshot
    {
        public bool IsActive;
        public int RunSeed;
        public int CurrentFloor;
        public int TotalHeat;
        public int TotalScore;
        public AscensionMutatorId[] ActiveMutators;
    }

    /// <summary>
    /// Run-scoped deterministic Endless Ascension Tower state.
    /// Uses bounded additive multipliers and independent splitmix floor sub-seeds.
    /// </summary>
    public static class AscensionRunState
    {
        public const float MaxScoreMultiplier = 6.0f;
        public const float MaxMaterialMultiplier = 4.0f;
        public const int DualBossMilestoneInterval = 5;

        private static readonly List<AscensionMutatorId> _activeMutators = new List<AscensionMutatorId>(16);
        private static readonly List<int> _activeMutatorHeat = new List<int>(16);
        private static bool _hooksRegistered;

        public static bool IsActive { get; private set; }
        public static int RunSeed { get; private set; }
        public static int CurrentFloor { get; private set; }
        public static int TotalHeat { get; private set; }
        public static int TotalScore { get; private set; }
        public static IReadOnlyList<AscensionMutatorId> ActiveMutators => _activeMutators;
        public static bool IsCurrentFloorDualBoss => IsActive && IsDualBossFloor(CurrentFloor);

        public static float ScoreMultiplier
        {
            get
            {
                if (!IsActive) return 1f;
                float floorBonus = Mathf.Max(0, CurrentFloor - 1) * 0.15f;
                float heatBonus = Mathf.Max(0, TotalHeat) * 0.25f;
                return Mathf.Clamp(1f + floorBonus + heatBonus, 1f, MaxScoreMultiplier);
            }
        }

        public static float MaterialMultiplier
        {
            get
            {
                if (!IsActive) return 1f;
                float heatBonus = Mathf.Max(0, TotalHeat) * 0.18f;
                return Mathf.Clamp(1f + heatBonus, 1f, MaxMaterialMultiplier);
            }
        }

        public static int ExtraMaterialRollCount =>
            Mathf.Clamp(Mathf.FloorToInt(MaterialMultiplier) - 1, 0, 3);

        public static event Action StateChanged;
        public static event Action<int> FloorAdvanced;
        public static event Action<AscensionMutatorId> MutatorAdded;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnSubsystemRegistration()
        {
            UnregisterHooks();
            StateChanged = null;
            FloorAdvanced = null;
            MutatorAdded = null;
            Reset();
            RegisterHooks();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void EnsureHooksAfterRunStateInit()
        {
            UnregisterHooks();
            RegisterHooks();
        }

        private static void RegisterHooks()
        {
            if (_hooksRegistered) return;
            RunState.NewRunStarted += HandleNewRunStarted;
            RunState.RunEnded += HandleRunEnded;
            SceneManager.sceneLoaded += HandleSceneLoaded;
            _hooksRegistered = true;
        }

        private static void UnregisterHooks()
        {
            if (!_hooksRegistered) return;
            RunState.NewRunStarted -= HandleNewRunStarted;
            RunState.RunEnded -= HandleRunEnded;
            SceneManager.sceneLoaded -= HandleSceneLoaded;
            _hooksRegistered = false;
        }

        private static void HandleNewRunStarted() => Reset();
        private static void HandleRunEnded(RunSummary _) => Reset();

        private static void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.name == SceneNames.Lobby || scene.name == SceneNames.MainMenu)
            {
                Reset();
            }
        }

        public static bool IsDualBossFloor(int floor)
        {
            return floor > 0 && floor % DualBossMilestoneInterval == 0;
        }

        /// <summary>Deterministic SplitMix32-style sub-seed independent of UnityEngine.Random.</summary>
        public static int DeriveFloorSeed(int runSeed, int floorIndex, int salt = 0)
        {
            unchecked
            {
                uint z = (uint)runSeed + (uint)floorIndex * 0x9E3779B9u + (uint)salt * 0x85EBCA6Bu;
                z = (z ^ (z >> 16)) * 0x7FEB352Du;
                z = (z ^ (z >> 15)) * 0x846CA68Bu;
                z = z ^ (z >> 16);
                return (int)(z & 0x7FFFFFFFu);
            }
        }

        public static void StartRun(int seed, int startingFloor = 1)
        {
            _activeMutators.Clear();
            _activeMutatorHeat.Clear();
            IsActive = true;
            RunSeed = seed == 0 ? 9001 : seed;
            CurrentFloor = Mathf.Max(1, startingFloor);
            TotalHeat = 0;
            TotalScore = 0;
            StateChanged?.Invoke();
        }

        public static int AdvanceFloor()
        {
            if (!IsActive) return CurrentFloor;
            CurrentFloor++;
            FloorAdvanced?.Invoke(CurrentFloor);
            StateChanged?.Invoke();
            return CurrentFloor;
        }

        public static int GetMutatorStacks(AscensionMutatorId id)
        {
            int count = 0;
            for (int i = 0; i < _activeMutators.Count; i++)
            {
                if (_activeMutators[i] == id) count++;
            }
            return count;
        }

        public static bool TryAddMutator(AscensionMutatorId id, int heatValue, int maxStacks = 3)
        {
            if (!IsActive) return false;
            if (GetMutatorStacks(id) >= Mathf.Max(1, maxStacks)) return false;

            int safeHeat = Mathf.Max(0, heatValue);
            _activeMutators.Add(id);
            _activeMutatorHeat.Add(safeHeat);
            TotalHeat += safeHeat;
            MutatorAdded?.Invoke(id);
            StateChanged?.Invoke();
            return true;
        }

        public static int AddScore(int basePoints)
        {
            if (!IsActive || basePoints <= 0) return 0;
            int earned = Mathf.RoundToInt(basePoints * ScoreMultiplier);
            TotalScore += earned;
            StateChanged?.Invoke();
            return earned;
        }

        public static AscensionRunSnapshot CaptureSnapshot()
        {
            return new AscensionRunSnapshot
            {
                IsActive = IsActive,
                RunSeed = RunSeed,
                CurrentFloor = CurrentFloor,
                TotalHeat = TotalHeat,
                TotalScore = TotalScore,
                ActiveMutators = _activeMutators.ToArray()
            };
        }

        public static void RestoreSnapshot(AscensionRunSnapshot snapshot, Func<AscensionMutatorId, int> heatResolver = null)
        {
            _activeMutators.Clear();
            _activeMutatorHeat.Clear();
            IsActive = snapshot.IsActive;
            RunSeed = snapshot.RunSeed;
            CurrentFloor = Mathf.Max(0, snapshot.CurrentFloor);
            TotalScore = Mathf.Max(0, snapshot.TotalScore);

            int recomputedHeat = 0;
            if (snapshot.ActiveMutators != null)
            {
                for (int i = 0; i < snapshot.ActiveMutators.Length; i++)
                {
                    AscensionMutatorId id = snapshot.ActiveMutators[i];
                    int h = heatResolver != null ? Mathf.Max(0, heatResolver(id)) : 1;
                    _activeMutators.Add(id);
                    _activeMutatorHeat.Add(h);
                    recomputedHeat += h;
                }
            }
            TotalHeat = heatResolver != null ? recomputedHeat : Mathf.Max(0, snapshot.TotalHeat);
            StateChanged?.Invoke();
        }

        public static void Reset()
        {
            bool changed = IsActive || CurrentFloor != 0 || TotalHeat != 0 || TotalScore != 0 || _activeMutators.Count > 0;
            _activeMutators.Clear();
            _activeMutatorHeat.Clear();
            IsActive = false;
            RunSeed = 0;
            CurrentFloor = 0;
            TotalHeat = 0;
            TotalScore = 0;
            if (changed)
            {
                StateChanged?.Invoke();
            }
        }
    }
}
