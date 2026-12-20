using System;
using UnityEngine;

namespace LightSouls.Combat.Director
{
    public enum CombatRole
    {
        MeleeFodder,
        Ranged,
        Elite,
        Boss
    }

    /// <summary>
    /// Tuning parameters for the combat token pool, tactical rings, and stall detection.
    /// </summary>
    [Serializable]
    public sealed class CombatDirectorConfig
    {
        [Min(0)] public int MaxTokenBudget = 4;
        [Min(0.1f)] public float DefaultLeaseSeconds = 3.0f;
        [Min(0f)] public float UnitCooldownSeconds = 1.0f;
        [Min(0.5f)] public float InnerRingRadius = 2.2f;
        [Min(0.5f)] public float OuterRingRadius = 4.2f;
        [Min(1)] public int SlotCount = 8;
        [Min(0.1f)] public float StallTimeoutSeconds = 1.25f;
        public int ObstacleLayerMask = 1 << 8;

        public static int GetDefaultTokenCost(CombatRole role)
        {
            switch (role)
            {
                case CombatRole.MeleeFodder: return 1;
                case CombatRole.Ranged: return 1;
                case CombatRole.Elite: return 2;
                case CombatRole.Boss: return 3;
                default: return 1;
            }
        }

        public static float GetRolePriority(CombatRole role)
        {
            switch (role)
            {
                case CombatRole.Boss: return 3.0f;
                case CombatRole.Elite: return 1.5f;
                case CombatRole.Ranged: return 0.75f;
                case CombatRole.MeleeFodder:
                default: return 0.0f;
            }
        }
    }
}
