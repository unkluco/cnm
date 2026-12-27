using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LightSouls.Common
{
    public enum CursedPactId
    {
        BloodInk = 0,
        PhantomStep = 1,
        FrenziedChain = 2,
        GeoRebound = 3,
        SoulSurge = 4,
        GlassOpening = 5
    }

    public enum DepthCurseId
    {
        None = 0,
        VolatileFoes = 1,
        TorchlightShroud = 2,
        BloodlustDungeon = 3
    }

    /// <summary>
    /// Run-scoped state for Cursed Pacts, Abyssal Depth Curses, and shrine cadence.
    /// Automatically resets on new run, run end, and returning to Lobby/MainMenu.
    /// </summary>
    public static class RunPactState
    {
        private static readonly List<CursedPactId> _activePacts = new List<CursedPactId>(6);
        private static bool _hooksRegistered;

        public static IReadOnlyList<CursedPactId> ActivePacts => _activePacts;
        public static DepthCurseId ActiveDepthCurse { get; private set; }
        public static int AbyssDepthTier { get; private set; }
        public static int MaterialRewardMultiplier => AbyssDepthTier > 0 ? 2 : 1;
        public static int RoomsClearedSinceLastShrine { get; private set; }
        public static int TotalShrinesOffered { get; private set; }

        public static event Action PactsChanged;
        public static event Action<DepthCurseId> DepthCurseChanged;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnSubsystemRegistration()
        {
            UnregisterHooks();
            PactsChanged = null;
            DepthCurseChanged = null;
            Reset();
            RegisterHooks();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void EnsureHooksAfterRunStateInit()
        {
            // Re-ensure RunState subscriptions survive if RunState.ResetOnPlay ran after our SubsystemRegistration.
            UnregisterHooks();
            RegisterHooks();
        }

        private static void RegisterHooks()
        {
            if (_hooksRegistered)
            {
                return;
            }

            RunState.NewRunStarted += HandleNewRunStarted;
            RunState.RunEnded += HandleRunEnded;
            SceneManager.sceneLoaded += HandleSceneLoaded;
            _hooksRegistered = true;
        }

        private static void UnregisterHooks()
        {
            if (!_hooksRegistered)
            {
                return;
            }

            RunState.NewRunStarted -= HandleNewRunStarted;
            RunState.RunEnded -= HandleRunEnded;
            SceneManager.sceneLoaded -= HandleSceneLoaded;
            _hooksRegistered = false;
        }

        private static void HandleNewRunStarted()
        {
            Reset();
        }

        private static void HandleRunEnded(RunSummary _)
        {
            Reset();
        }

        private static void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.name == SceneNames.Lobby || scene.name == SceneNames.MainMenu)
            {
                Reset();
            }
        }

        public static bool HasPact(CursedPactId pact)
        {
            for (int i = 0; i < _activePacts.Count; i++)
            {
                if (_activePacts[i] == pact)
                {
                    return true;
                }
            }
            return false;
        }

        public static bool TryAddPact(CursedPactId pact)
        {
            if (HasPact(pact))
            {
                return false;
            }

            _activePacts.Add(pact);
            PactsChanged?.Invoke();
            return true;
        }

        public static void SetDepthCurse(DepthCurseId curse, int tierDelta = 0)
        {
            AbyssDepthTier = Mathf.Max(0, AbyssDepthTier + tierDelta);
            bool curseChanged = ActiveDepthCurse != curse;
            ActiveDepthCurse = curse;
            if (curseChanged || tierDelta != 0)
            {
                DepthCurseChanged?.Invoke(ActiveDepthCurse);
            }
        }

        /// <summary>
        /// Increments the normal combat room counter; every 2nd call resets counter to 0,
        /// increments TotalShrinesOffered, and returns true.
        /// </summary>
        public static bool RecordNormalRoomClearedForShrine()
        {
            RoomsClearedSinceLastShrine++;
            if (RoomsClearedSinceLastShrine >= 2)
            {
                RoomsClearedSinceLastShrine = 0;
                TotalShrinesOffered++;
                return true;
            }
            return false;
        }

        public static void Reset()
        {
            bool hadPacts = _activePacts.Count > 0;
            bool hadCurse = ActiveDepthCurse != DepthCurseId.None || AbyssDepthTier != 0;

            _activePacts.Clear();
            ActiveDepthCurse = DepthCurseId.None;
            AbyssDepthTier = 0;
            RoomsClearedSinceLastShrine = 0;
            TotalShrinesOffered = 0;

            if (hadPacts)
            {
                PactsChanged?.Invoke();
            }
            if (hadCurse)
            {
                DepthCurseChanged?.Invoke(ActiveDepthCurse);
            }
        }
    }
}
