using System.Threading.Tasks;

namespace LightSouls.Account
{
    /// <summary>
    /// Giao diện gọi API hồ sơ người chơi (tách riêng để kiểm thử EditMode bằng bản giả).
    /// </summary>
    public interface IProfileApi
    {
        Task<ApiResult<RegisterResponseDto>> RegisterAsync(string username, string password, string displayName);
        Task<ApiResult<LoginResponseDto>> LoginAsync(string username, string password);
        Task<ApiResult<PlayerProfileDto>> GetProfileAsync(string accessToken);
        Task<ApiResult<PlayerProfileDto>> UpdateStatsAsync(string accessToken, UpdateStatsRequestDto stats);
        Task<ApiResult<PlayerSaveDto>> GetSaveAsync(string accessToken);
        Task<ApiResult<PlayerSaveDto>> UpdateSaveAsync(string accessToken, UpdatePlayerSaveRequestDto save);
        Task<ApiResult<DailySubmitResponseDto>> SubmitDailyReplayAsync(string accessToken, string rawReplayJson);
        Task<ApiResult<DailyLeaderboardResponseDto>> GetDailyLeaderboardAsync(string utcDay = null, int limit = 20);
        Task<ApiResult<PlayerProgressionDto>> GetProgressionAsync(string accessToken);
        Task<ApiResult<PlayerProgressionDto>> UpdateProgressionAsync(string accessToken, UpdatePlayerProgressionRequestDto progression);
        Task<ApiResult<TelemetryBatchResponseDto>> PostTelemetryBatchAsync(string accessToken, TelemetryBatchRequestDto batch);
        Task<ApiResult<DailyGhostUploadResponseDto>> UploadDailyGhostAsync(string accessToken, int seed, DailyGhostUploadRequestDto request);
        Task<ApiResult<DailyGhostListResponseDto>> GetDailyGhostsAsync(int seed, int limit = 5);
        Task<ApiResult<GravestoneUploadResponseDto>> UploadGravestoneAsync(string accessToken, string dungeonId, GravestoneUploadRequestDto request);
        Task<ApiResult<GravestoneListResponseDto>> GetDungeonGravestonesAsync(string dungeonId, int limit = 3);
    }
}
