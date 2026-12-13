using System;
using UnityEngine;

namespace LightSouls.Common
{
    /// <summary>
    /// Trạng thái Sandbox cục bộ cho tài khoản Admin offline (chỉ tồn tại trong RAM).
    /// Mọi cờ gameplay đều tự khóa về false khi không ở phiên Admin.
    /// </summary>
    public static class AdminSandboxState
    {
        private static bool isAdminActive;
        private static bool noCooldown;
        private static bool godMode;
        private static bool oneShot;
        private static bool doubleSpeed;
        private static bool freezeEnemies;

        public static bool IsAdminActive => isAdminActive;
        public static bool NoCooldown => isAdminActive && noCooldown;
        public static bool GodMode => isAdminActive && godMode;
        public static bool OneShot => isAdminActive && oneShot;
        public static bool DoubleSpeed => isAdminActive && doubleSpeed;
        public static bool FreezeEnemies => isAdminActive && freezeEnemies;

        public static event Action Changed;

        public static void SetAdminActive(bool active)
        {
            if (active)
            {
                if (isAdminActive) return;
                isAdminActive = true;
                Changed?.Invoke();
                return;
            }

            if (!isAdminActive && !noCooldown && !godMode && !oneShot && !doubleSpeed && !freezeEnemies)
            {
                return;
            }

            isAdminActive = false;
            ClearToggles();
            Changed?.Invoke();
        }

        public static void SetNoCooldown(bool value)
        {
            if (!isAdminActive || noCooldown == value) return;
            noCooldown = value;
            if (value) RunState.ClearCooldowns();
            Changed?.Invoke();
        }

        public static void SetGodMode(bool value)
        {
            if (!isAdminActive || godMode == value) return;
            godMode = value;
            Changed?.Invoke();
        }

        public static void SetOneShot(bool value)
        {
            if (!isAdminActive || oneShot == value) return;
            oneShot = value;
            Changed?.Invoke();
        }

        public static void SetDoubleSpeed(bool value)
        {
            if (!isAdminActive || doubleSpeed == value) return;
            doubleSpeed = value;
            Changed?.Invoke();
        }

        public static void SetFreezeEnemies(bool value)
        {
            if (!isAdminActive || freezeEnemies == value) return;
            freezeEnemies = value;
            Changed?.Invoke();
        }

        public static void ResetToggles()
        {
            if (!noCooldown && !godMode && !oneShot && !doubleSpeed && !freezeEnemies) return;
            ClearToggles();
            Changed?.Invoke();
        }

        public static void ResetAll()
        {
            SetAdminActive(false);
        }

        private static void ClearToggles()
        {
            noCooldown = false;
            godMode = false;
            oneShot = false;
            doubleSpeed = false;
            freezeEnemies = false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnPlay()
        {
            Changed = null;
            isAdminActive = false;
            ClearToggles();
        }
    }
}
