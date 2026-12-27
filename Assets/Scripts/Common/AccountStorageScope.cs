using System;
using System.IO;
using System.Text;
using UnityEngine;

namespace LightSouls.Common
{
    /// <summary>
    /// Shared per-account storage scoping helper accessible from all assemblies (Common/Account/Game/Combat).
    /// Mirrored from AccountSession so storage paths and PlayerPrefs keys stay isolated per playerId.
    /// </summary>
    public static class AccountStorageScope
    {
        public const string GuestScopeId = "_guest";
        public const int MaxScopeIdLength = 64;
        public const string DeviceIdPrefKey = "LightSouls.DeviceId";

        public static string ActivePlayerId { get; private set; } = string.Empty;
        public static bool IsLocalAdmin { get; private set; }

        public static void SetActiveAccount(string playerId, bool isLocalAdmin)
        {
            ActivePlayerId = playerId ?? string.Empty;
            IsLocalAdmin = isLocalAdmin;
        }

        public static void ClearActiveAccount()
        {
            ActivePlayerId = string.Empty;
            IsLocalAdmin = false;
        }

        public static string SanitizePlayerId(string playerId)
        {
            if (string.IsNullOrWhiteSpace(playerId))
            {
                return GuestScopeId;
            }

            var sb = new StringBuilder(Math.Min(playerId.Length, MaxScopeIdLength));
            for (int i = 0; i < playerId.Length && sb.Length < MaxScopeIdLength; i++)
            {
                char c = playerId[i];
                if ((c >= 'a' && c <= 'z') ||
                    (c >= 'A' && c <= 'Z') ||
                    (c >= '0' && c <= '9') ||
                    c == '_' ||
                    c == '-')
                {
                    sb.Append(c);
                }
            }

            return sb.Length > 0 ? sb.ToString() : GuestScopeId;
        }

        public static string GetAccountFilePath(string fileName, string playerId = null)
        {
            string scopeId = SanitizePlayerId(string.IsNullOrWhiteSpace(playerId) ? ActivePlayerId : playerId);
            return Path.Combine(Application.persistentDataPath, "accounts", scopeId, fileName);
        }

        public static string GetAccountPrefKey(string baseKey, string playerId = null)
        {
            string scopeId = SanitizePlayerId(string.IsNullOrWhiteSpace(playerId) ? ActivePlayerId : playerId);
            return $"{baseKey}.{scopeId}";
        }

        public static string GetOrCreateDeviceId()
        {
            string existing = PlayerPrefs.GetString(DeviceIdPrefKey, string.Empty);
            if (!string.IsNullOrWhiteSpace(existing))
            {
                return existing;
            }

            string created = Guid.NewGuid().ToString("N").Substring(0, 16);
            PlayerPrefs.SetString(DeviceIdPrefKey, created);
            PlayerPrefs.Save();
            return created;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnPlay()
        {
            ActivePlayerId = string.Empty;
            IsLocalAdmin = false;
        }
    }
}
