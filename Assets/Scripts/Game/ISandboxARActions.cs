using UnityEngine;

namespace LightSouls.Game
{
    /// <summary>
    /// Cầu nối giữa HUD Sandbox (LightSouls.Game) và cảnh Đấu Trường AR (LightSouls.AR)
    /// mà không tạo tham chiếu vòng giữa hai assembly.
    /// </summary>
    public interface ISandboxARActions
    {
        bool IsArenaPlaced { get; }
        bool IsBossMode { get; }
        int AliveEnemyCount { get; }
        bool SandboxClearArena();
        bool SandboxRespawnEncounter();
        void SandboxToggleEncounterMode();
    }

    public static class SandboxARRegistry
    {
        public static ISandboxARActions Current { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnPlay()
        {
            Current = null;
        }
    }
}
