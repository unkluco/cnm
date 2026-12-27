using System;
using System.Globalization;
using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Account
{
    /// <summary>
    /// Phiên đăng nhập hiện tại giữ hoàn toàn trong bộ nhớ (không lưu mật khẩu hay token ra đĩa).
    /// Chỉ cho phép ghi nhớ username qua PlayerPrefs.
    /// </summary>
    public static class AccountSession
    {
        private const string RememberedUsernamePrefKey = "LightSouls.Account.RememberedUsername";
        public const string LocalAdminPlayerId = "local-admin";
        public const string LocalAdminUsername = "admin";
        public const string LocalAdminDisplayName = "Quản Trị Viên (Sandbox)";

        public static string PlayerId { get; private set; } = string.Empty;
        public static string Username { get; private set; } = string.Empty;
        public static string DisplayName { get; private set; } = string.Empty;
        public static string AccessToken { get; private set; } = string.Empty;
        public static DateTime ExpiresAtUtc { get; private set; } = DateTime.MinValue;
        public static bool IsLocalAdmin { get; private set; }

        public static bool IsTokenExpired =>
            !string.IsNullOrEmpty(AccessToken) && DateTime.UtcNow >= ExpiresAtUtc;

        public static bool IsLoggedIn =>
            !string.IsNullOrEmpty(PlayerId) &&
            !string.IsNullOrEmpty(AccessToken) &&
            DateTime.UtcNow < ExpiresAtUtc;

        public static bool IsCloudSyncEnabled => IsLoggedIn && !IsLocalAdmin;

        public static event Action Changed;

        public static void SetSession(
            string playerId,
            string username,
            string displayName,
            string accessToken,
            string expiresAtIso,
            int expiresInSeconds = 3600)
        {
            PlayerId = playerId ?? string.Empty;
            Username = username ?? string.Empty;
            DisplayName = string.IsNullOrEmpty(displayName) ? Username : displayName;
            AccessToken = accessToken ?? string.Empty;

            if (!DateTime.TryParse(
                    expiresAtIso,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                    out DateTime parsedExpiry))
            {
                parsedExpiry = DateTime.UtcNow.AddSeconds(Math.Max(1, expiresInSeconds));
            }

            IsLocalAdmin = false;
            AdminSandboxState.SetAdminActive(false);
            AccountStorageScope.SetActiveAccount(PlayerId, false);
            ExpiresAtUtc = parsedExpiry;
            SaveRememberedUsername(Username);
            Changed?.Invoke();
        }

        public static void SetLocalAdminSession()
        {
            PlayerId = LocalAdminPlayerId;
            Username = LocalAdminUsername;
            DisplayName = LocalAdminDisplayName;
            AccessToken = LocalAdminPlayerId;
            ExpiresAtUtc = DateTime.UtcNow.AddYears(10);
            IsLocalAdmin = true;
            AdminSandboxState.SetAdminActive(true);
            AccountStorageScope.SetActiveAccount(LocalAdminPlayerId, true);
            Changed?.Invoke();
        }

        public static void SetSessionForTesting(
            string playerId,
            string username,
            string displayName,
            string accessToken,
            DateTime expiresAtUtc)
        {
            PlayerId = playerId ?? string.Empty;
            Username = username ?? string.Empty;
            DisplayName = string.IsNullOrEmpty(displayName) ? Username : displayName;
            AccessToken = accessToken ?? string.Empty;
            IsLocalAdmin = false;
            AdminSandboxState.SetAdminActive(false);
            AccountStorageScope.SetActiveAccount(PlayerId, false);
            ExpiresAtUtc = expiresAtUtc;
            Changed?.Invoke();
        }

        public static void Clear()
        {
            bool hadState = !string.IsNullOrEmpty(PlayerId) || !string.IsNullOrEmpty(AccessToken) || IsLocalAdmin;
            PlayerId = string.Empty;
            Username = string.Empty;
            DisplayName = string.Empty;
            AccessToken = string.Empty;
            ExpiresAtUtc = DateTime.MinValue;
            IsLocalAdmin = false;
            AdminSandboxState.SetAdminActive(false);
            AccountStorageScope.ClearActiveAccount();

            if (hadState)
            {
                Changed?.Invoke();
            }
        }

        public static void SaveRememberedUsername(string username)
        {
            if (string.IsNullOrWhiteSpace(username))
            {
                return;
            }

            PlayerPrefs.SetString(RememberedUsernamePrefKey, username.Trim());
            PlayerPrefs.Save();
        }

        public static string GetRememberedUsername()
        {
            return PlayerPrefs.GetString(RememberedUsernamePrefKey, string.Empty);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnPlay()
        {
            Changed = null;
            PlayerId = string.Empty;
            Username = string.Empty;
            DisplayName = string.Empty;
            AccessToken = string.Empty;
            ExpiresAtUtc = DateTime.MinValue;
            IsLocalAdmin = false;
            AdminSandboxState.SetAdminActive(false);
            AccountStorageScope.ClearActiveAccount();
        }
    }
}
