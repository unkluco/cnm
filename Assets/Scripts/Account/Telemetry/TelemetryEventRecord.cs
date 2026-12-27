using System;

namespace LightSouls.Account.Telemetry
{
    public static class TelemetryEventTypes
    {
        public const string SessionStart = "session_start";
        public const string RuneCast = "rune_cast";
        public const string RoomCleared = "room_cleared";
        public const string PlayerDied = "player_died";
        public const string BossDefeated = "boss_defeated";
        public const string DailyCompleted = "daily_completed";
        public const string CrashBreadcrumb = "crash_breadcrumb";

        public static bool IsAllowed(string eventType)
        {
            switch (eventType)
            {
                case SessionStart:
                case RuneCast:
                case RoomCleared:
                case PlayerDied:
                case BossDefeated:
                case DailyCompleted:
                case CrashBreadcrumb:
                    return true;
                default:
                    return false;
            }
        }
    }

    [Serializable]
    public sealed class TelemetryEventRecord
    {
        public string eventType = string.Empty;
        public string status = string.Empty;
        public float metricMs;
        public string detail = string.Empty;
        public string occurredAtUtc = string.Empty;
    }
}
