using System;
using System.Collections.Generic;

namespace LightSouls.Account
{
    [Serializable]
    public class RegisterRequestDto
    {
        public string username;
        public string password;
        public string displayName;
    }

    [Serializable]
    public class RegisterResponseDto
    {
        public string playerId;
        public string username;
        public string displayName;
        public string feedKey;
    }

    [Serializable]
    public class LoginRequestDto
    {
        public string username;
        public string password;
    }

    [Serializable]
    public class LoginPlayerDto
    {
        public string playerId;
        public string username;
        public string displayName;
    }

    [Serializable]
    public class LoginResponseDto
    {
        public string accessToken;
        public string tokenType;
        public string expiresAt;
        public int expiresInSeconds;
        public LoginPlayerDto player;
    }

    [Serializable]
    public class PlayerStatsDto
    {
        public int runsCompleted;
        public int dungeonsEntered;
        public int combatRoomsCleared;
        public int bossesDefeated;
    }

    [Serializable]
    public class PlayerProfileDto
    {
        public int schemaVersion;
        public string playerId;
        public string displayName;
        public PlayerStatsDto stats;
        public string updatedAt;
    }

    [Serializable]
    public class UpdateStatsRequestDto
    {
        public int runsCompleted;
        public int dungeonsEntered;
        public int combatRoomsCleared;
        public int bossesDefeated;
    }

    [Serializable]
    public class SaveSlotRecordDto
    {
        public string slotKey;
        public string itemId;
        public int count;
    }

    [Serializable]
    public class UpdatePlayerSaveRequestDto
    {
        public int coins;
        public System.Collections.Generic.List<SaveSlotRecordDto> inventorySlots = new System.Collections.Generic.List<SaveSlotRecordDto>();
        public int saveVersion;
    }

    [Serializable]
    public class PlayerSaveDto
    {
        public int schemaVersion;
        public string playerId;
        public int coins;
        public System.Collections.Generic.List<SaveSlotRecordDto> inventorySlots = new System.Collections.Generic.List<SaveSlotRecordDto>();
        public bool hasSave;
        public int saveVersion;
        public string updatedAt;
    }

    [Serializable]
    public class ErrorDetailDto
    {
        public string code;
        public string message;
        public bool retryable;
    }

    [Serializable]
    public class ErrorResponseDto
    {
        public string detail;
        public ErrorDetailDto error;
    }

    /// <summary>Kết quả chuẩn hóa trả về từ IProfileApi.</summary>
    public sealed class ApiResult<T>
    {
        public bool Success { get; }
        public long StatusCode { get; }
        public T Data { get; }
        public string ErrorCode { get; }
        public string ErrorMessage { get; }
        public bool Retryable { get; }
        public int RetryAfterSeconds { get; }

        private ApiResult(
            bool success,
            long statusCode,
            T data,
            string errorCode,
            string errorMessage,
            bool retryable,
            int retryAfterSeconds)
        {
            Success = success;
            StatusCode = statusCode;
            Data = data;
            ErrorCode = errorCode;
            ErrorMessage = errorMessage;
            Retryable = retryable;
            RetryAfterSeconds = retryAfterSeconds;
        }

        public static ApiResult<T> Ok(long statusCode, T data)
            => new ApiResult<T>(true, statusCode, data, string.Empty, string.Empty, false, 0);

        public static ApiResult<T> Fail(
            long statusCode,
            string errorCode,
            string errorMessage,
            bool retryable = false,
            int retryAfterSeconds = 0)
            => new ApiResult<T>(false, statusCode, default, errorCode ?? string.Empty, errorMessage ?? string.Empty, retryable, retryAfterSeconds);
    }

    [Serializable]
    public class DailySubmitResponseDto
    {
        public bool accepted;
        public bool duplicate;
        public bool isPersonalBest;
        public string utcDay;
        public int seed;
        public int score;
        public int ticks;
        public int rank;
        public int bestScore;
        public int bestTicks;
        public string finalDigest;
        public string reason;
        public bool experimental;
        public string verificationMode;
        public int computedScore;
        public string serverUtcDay;
    }

    [Serializable]
    public class DailyLeaderboardEntryDto
    {
        public int rank;
        public string playerId;
        public string displayName;
        public int bestScore;
        public int bestTicks;
        public string submittedAt;
    }

    [Serializable]
    public class DailyLeaderboardResponseDto
    {
        public string utcDay;
        public List<DailyLeaderboardEntryDto> entries = new List<DailyLeaderboardEntryDto>();
        public bool experimental;
        public string verificationMode;
        public string serverUtcDay;
    }

    [Serializable]
    public class RuneMasteryEntryDto
    {
        public string glyphId;
        public int castCount;
    }

    [Serializable]
    public sealed class DeviceProgressionCounterDto
    {
        public string deviceId;
        public int roomsCleared;
        public int bossesDefeated;
        public int dailyRunsCompleted;
        public List<RuneMasteryEntryDto> runeMastery = new List<RuneMasteryEntryDto>();
    }

    [Serializable]
    public class UpdatePlayerProgressionRequestDto
    {
        public int roomsCleared;
        public int bossesDefeated;
        public int dailyRunsCompleted;
        public List<RuneMasteryEntryDto> runeMastery = new List<RuneMasteryEntryDto>();
        public List<DeviceProgressionCounterDto> deviceCounters = new List<DeviceProgressionCounterDto>();
        public List<string> unlockedAchievementIds = new List<string>();
        public int progressionVersion;
    }

    [Serializable]
    public class PlayerProgressionDto
    {
        public int schemaVersion;
        public string playerId;
        public int roomsCleared;
        public int bossesDefeated;
        public int dailyRunsCompleted;
        public List<RuneMasteryEntryDto> runeMastery = new List<RuneMasteryEntryDto>();
        public List<DeviceProgressionCounterDto> deviceCounters = new List<DeviceProgressionCounterDto>();
        public List<string> unlockedAchievementIds = new List<string>();
        public bool hasProgression;
        public int progressionVersion;
        public string updatedAt;
    }

    [Serializable]
    public class TelemetryEventDto
    {
        public string eventType;
        public string status;
        public float metricMs;
        public string detail;
        public string occurredAtUtc;
    }

    [Serializable]
    public class TelemetryBatchRequestDto
    {
        public string sessionId;
        public string clientVersion;
        public List<TelemetryEventDto> events = new List<TelemetryEventDto>();
    }

    [Serializable]
    public class TelemetryBatchResponseDto
    {
        public int accepted;
        public string receivedAt;
    }
}
