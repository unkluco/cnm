using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LightSouls.Common
{
    public enum SoulGemId
    {
        Scatter = 0,
        Aftershock = 1,
        VortexPull = 2,
        ArmorPierce = 3,
        LingeringEmber = 4,
        QuickSigil = 5
    }

    /// <summary>
    /// Run-scoped inventory and weapon socket state for the 6 Soul Gems (max 2 unique gems per weapon).
    /// Mirrors RunPactState lifecycle so state resets cleanly between runs and lobby transitions.
    /// </summary>
    public static class SoulGemState
    {
        public const int MaxSocketsPerWeapon = 2;
        public const int GemCount = 6;

        private static readonly int[] _ownedCounts = new int[GemCount];
        private static readonly Dictionary<string, List<SoulGemId>> _weaponSockets =
            new Dictionary<string, List<SoulGemId>>(StringComparer.Ordinal);
        private static readonly IReadOnlyList<SoulGemId> EmptyGems = Array.Empty<SoulGemId>();
        private static bool _hooksRegistered;

        public static event Action SocketsChanged;
        public static event Action<SoulGemId> GemGranted;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnSubsystemRegistration()
        {
            UnregisterHooks();
            SocketsChanged = null;
            GemGranted = null;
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

        public static int GetOwnedCount(SoulGemId gem)
        {
            int idx = (int)gem;
            return idx >= 0 && idx < GemCount ? _ownedCounts[idx] : 0;
        }

        public static void GrantGem(SoulGemId gem, int count = 1)
        {
            int idx = (int)gem;
            if (idx < 0 || idx >= GemCount || count <= 0)
            {
                return;
            }

            _ownedCounts[idx] += count;
            GemGranted?.Invoke(gem);
        }

        public static bool TrySocket(string weaponId, SoulGemId gem, bool consumeOwned = true)
        {
            int idx = (int)gem;
            if (string.IsNullOrEmpty(weaponId) || idx < 0 || idx >= GemCount)
            {
                return false;
            }

            if (consumeOwned && _ownedCounts[idx] <= 0)
            {
                return false;
            }

            if (!_weaponSockets.TryGetValue(weaponId, out List<SoulGemId> list))
            {
                list = new List<SoulGemId>(MaxSocketsPerWeapon);
                _weaponSockets[weaponId] = list;
            }

            if (list.Count >= MaxSocketsPerWeapon)
            {
                return false;
            }

            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == gem)
                {
                    return false;
                }
            }

            if (consumeOwned)
            {
                _ownedCounts[idx]--;
            }

            list.Add(gem);
            SocketsChanged?.Invoke();
            return true;
        }

        public static bool TryUnsocket(string weaponId, SoulGemId gem, bool refundOwned = true)
        {
            if (string.IsNullOrEmpty(weaponId) || !_weaponSockets.TryGetValue(weaponId, out List<SoulGemId> list))
            {
                return false;
            }

            int foundAt = -1;
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == gem)
                {
                    foundAt = i;
                    break;
                }
            }

            if (foundAt < 0)
            {
                return false;
            }

            list.RemoveAt(foundAt);
            if (list.Count == 0)
            {
                _weaponSockets.Remove(weaponId);
            }

            if (refundOwned)
            {
                int idx = (int)gem;
                if (idx >= 0 && idx < GemCount)
                {
                    _ownedCounts[idx]++;
                }
            }

            SocketsChanged?.Invoke();
            return true;
        }

        public static void ClearSockets(string weaponId, bool refundOwned = true)
        {
            if (string.IsNullOrEmpty(weaponId) || !_weaponSockets.TryGetValue(weaponId, out List<SoulGemId> list))
            {
                return;
            }

            if (refundOwned)
            {
                for (int i = 0; i < list.Count; i++)
                {
                    int idx = (int)list[i];
                    if (idx >= 0 && idx < GemCount)
                    {
                        _ownedCounts[idx]++;
                    }
                }
            }

            _weaponSockets.Remove(weaponId);
            SocketsChanged?.Invoke();
        }

        public static void GetSocketedGems(string weaponId, List<SoulGemId> buffer)
        {
            if (buffer == null)
            {
                return;
            }

            buffer.Clear();
            if (string.IsNullOrEmpty(weaponId) || !_weaponSockets.TryGetValue(weaponId, out List<SoulGemId> list))
            {
                return;
            }

            for (int i = 0; i < list.Count; i++)
            {
                buffer.Add(list[i]);
            }
        }

        public static IReadOnlyList<SoulGemId> GetSocketedGems(string weaponId)
        {
            if (string.IsNullOrEmpty(weaponId) || !_weaponSockets.TryGetValue(weaponId, out List<SoulGemId> list))
            {
                return EmptyGems;
            }

            return list.AsReadOnly();
        }

        public static bool HasSocketedGem(string weaponId, SoulGemId gem)
        {
            if (string.IsNullOrEmpty(weaponId) || !_weaponSockets.TryGetValue(weaponId, out List<SoulGemId> list))
            {
                return false;
            }

            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == gem)
                {
                    return true;
                }
            }
            return false;
        }

        public static SoulGemId RollBossOrCursedDrop(int seed, bool isBoss)
        {
            uint state = (uint)seed ^ (isBoss ? 0x9E3779B9u : 0x85EBCA6Bu);
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            state *= 0x27D4EB2Du;
            state ^= state >> 15;
            return (SoulGemId)(state % (uint)GemCount);
        }

        public static void Reset()
        {
            bool changed = _weaponSockets.Count > 0;
            Array.Clear(_ownedCounts, 0, _ownedCounts.Length);
            _weaponSockets.Clear();
            if (changed)
            {
                SocketsChanged?.Invoke();
            }
        }
    }
}
