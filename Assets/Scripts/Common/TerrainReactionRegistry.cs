using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LightSouls.Common
{
    public enum TerrainReactionKind
    {
        None = 0,
        Water = 1,
        Lava = 2,
        Spike = 3
    }

    public readonly struct TerrainReactionZone
    {
        public readonly int Id;
        public readonly TerrainReactionKind Kind;
        public readonly Bounds Bounds;

        public TerrainReactionZone(int id, TerrainReactionKind kind, Bounds bounds)
        {
            Id = id;
            Kind = kind;
            Bounds = bounds;
        }
    }

    /// <summary>Zero-allocation registry of live terrain hazard zones for elemental reactions.</summary>
    public static class TerrainReactionRegistry
    {
        private static readonly List<TerrainReactionZone> Zones = new List<TerrainReactionZone>(32);
        private static bool _sceneHooked;

        public static int Count => Zones.Count;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void OnSubsystemRegistration()
        {
            Clear();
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
            Clear();
        }

        public static void Register(int id, TerrainReactionKind kind, Bounds bounds)
        {
            if (kind == TerrainReactionKind.None) return;
            EnsureSceneHook();

            for (int i = 0; i < Zones.Count; i++)
            {
                if (Zones[i].Id == id)
                {
                    Zones[i] = new TerrainReactionZone(id, kind, bounds);
                    return;
                }
            }

            Zones.Add(new TerrainReactionZone(id, kind, bounds));
        }

        public static void Unregister(int id)
        {
            for (int i = 0; i < Zones.Count; i++)
            {
                if (Zones[i].Id == id)
                {
                    int lastIndex = Zones.Count - 1;
                    if (i < lastIndex)
                    {
                        Zones[i] = Zones[lastIndex];
                    }
                    Zones.RemoveAt(lastIndex);
                    return;
                }
            }
        }

        public static void Clear()
        {
            Zones.Clear();
        }

        public static bool TryGetZoneAt(Vector3 point, TerrainReactionKind kind, out Bounds bounds, float verticalTolerance = 2f)
        {
            bounds = default;
            if (kind == TerrainReactionKind.None) return false;

            float tol = Mathf.Max(0f, verticalTolerance);
            for (int i = 0; i < Zones.Count; i++)
            {
                TerrainReactionZone zone = Zones[i];
                if (zone.Kind != kind) continue;

                Bounds b = zone.Bounds;
                Vector3 min = b.min;
                Vector3 max = b.max;
                if (point.x >= min.x && point.x <= max.x &&
                    point.z >= min.z && point.z <= max.z &&
                    point.y >= min.y - tol && point.y <= max.y + tol)
                {
                    bounds = b;
                    return true;
                }
            }

            return false;
        }

        public static bool IsPointIn(Vector3 point, TerrainReactionKind kind, float verticalTolerance = 2f)
        {
            return TryGetZoneAt(point, kind, out _, verticalTolerance);
        }
    }
}
