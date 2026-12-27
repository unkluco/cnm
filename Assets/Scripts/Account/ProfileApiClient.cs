using System;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace LightSouls.Account
{
    /// <summary>
    /// Client gọi API hồ sơ bằng UnityWebRequest và JsonUtility.
    /// Không bao giờ ghi mật khẩu, token hoặc khóa bí mật vào Debug.Log.
    /// </summary>
    public sealed class ProfileApiClient : IProfileApi
    {
        private readonly ProfileApiConfigSO config;

        public ProfileApiClient(ProfileApiConfigSO config)
        {
            this.config = config;
        }

        public Task<ApiResult<RegisterResponseDto>> RegisterAsync(string username, string password, string displayName)
        {
            var payload = new RegisterRequestDto
            {
                username = username,
                password = password,
                displayName = displayName
            };
            return SendJsonAsync<RegisterResponseDto>("POST", "/auth/register", JsonUtility.ToJson(payload), null);
        }

        public Task<ApiResult<LoginResponseDto>> LoginAsync(string username, string password)
        {
            var payload = new LoginRequestDto
            {
                username = username,
                password = password
            };
            return SendJsonAsync<LoginResponseDto>("POST", "/auth/login", JsonUtility.ToJson(payload), null);
        }

        public Task<ApiResult<PlayerProfileDto>> GetProfileAsync(string accessToken)
        {
            return SendJsonAsync<PlayerProfileDto>("GET", "/me/profile", null, accessToken);
        }

        public Task<ApiResult<PlayerProfileDto>> UpdateStatsAsync(string accessToken, UpdateStatsRequestDto stats)
        {
            return SendJsonAsync<PlayerProfileDto>("PUT", "/me/stats", JsonUtility.ToJson(stats), accessToken);
        }

        public Task<ApiResult<PlayerSaveDto>> GetSaveAsync(string accessToken)
        {
            return SendJsonAsync<PlayerSaveDto>("GET", "/me/save", null, accessToken);
        }

        public Task<ApiResult<PlayerSaveDto>> UpdateSaveAsync(string accessToken, UpdatePlayerSaveRequestDto save)
        {
            return SendJsonAsync<PlayerSaveDto>("PUT", "/me/save", JsonUtility.ToJson(save), accessToken);
        }

        public Task<ApiResult<DailySubmitResponseDto>> SubmitDailyReplayAsync(string accessToken, string rawReplayJson)
        {
            if (string.IsNullOrWhiteSpace(rawReplayJson))
            {
                return Task.FromResult(ApiResult<DailySubmitResponseDto>.Fail(0, "EMPTY_REPLAY", "Replay JSON payload is empty.", false));
            }

            return SendJsonAsync<DailySubmitResponseDto>("POST", "/v1/daily/submit", rawReplayJson, accessToken);
        }

        public Task<ApiResult<DailyLeaderboardResponseDto>> GetDailyLeaderboardAsync(string utcDay = null, int limit = 20)
        {
            int clampedLimit = Mathf.Clamp(limit, 1, 100);
            string path = $"/v1/daily/leaderboard?limit={clampedLimit}";
            if (!string.IsNullOrWhiteSpace(utcDay))
            {
                path += "&utcDay=" + Uri.EscapeDataString(utcDay.Trim());
            }

            return SendJsonAsync<DailyLeaderboardResponseDto>("GET", path, null, null);
        }

        public Task<ApiResult<PlayerProgressionDto>> GetProgressionAsync(string accessToken)
        {
            return SendJsonAsync<PlayerProgressionDto>("GET", "/v1/me/progression", null, accessToken);
        }

        public Task<ApiResult<PlayerProgressionDto>> UpdateProgressionAsync(string accessToken, UpdatePlayerProgressionRequestDto progression)
        {
            return SendJsonAsync<PlayerProgressionDto>("PUT", "/v1/me/progression", JsonUtility.ToJson(progression), accessToken);
        }

        public Task<ApiResult<TelemetryBatchResponseDto>> PostTelemetryBatchAsync(string accessToken, TelemetryBatchRequestDto batch)
        {
            return SendJsonAsync<TelemetryBatchResponseDto>("POST", "/v1/telemetry/events", JsonUtility.ToJson(batch), accessToken);
        }

        public Task<ApiResult<DailyGhostUploadResponseDto>> UploadDailyGhostAsync(string accessToken, int seed, DailyGhostUploadRequestDto request)
        {
            if (seed <= 0)
            {
                return Task.FromResult(ApiResult<DailyGhostUploadResponseDto>.Fail(422, "INVALID_SEED", "Seed must be positive.", false));
            }
            if (request == null || string.IsNullOrWhiteSpace(request.payloadBase64))
            {
                return Task.FromResult(ApiResult<DailyGhostUploadResponseDto>.Fail(422, "EMPTY_GHOST", "Ghost payload is empty.", false));
            }

            string body = JsonUtility.ToJson(request);
            if (Encoding.UTF8.GetByteCount(body) > 16384)
            {
                return Task.FromResult(ApiResult<DailyGhostUploadResponseDto>.Fail(413, "GHOST_PAYLOAD_TOO_LARGE", "Ghost payload exceeds 16384 bytes.", false));
            }

            return SendJsonAsync<DailyGhostUploadResponseDto>("POST", $"/v1/ghosts/daily/{seed}", body, accessToken);
        }

        public Task<ApiResult<DailyGhostListResponseDto>> GetDailyGhostsAsync(int seed, int limit = 5)
        {
            if (seed <= 0)
            {
                return Task.FromResult(ApiResult<DailyGhostListResponseDto>.Fail(422, "INVALID_SEED", "Seed must be positive.", false));
            }

            int clampedLimit = Mathf.Clamp(limit, 1, 5);
            return SendJsonAsync<DailyGhostListResponseDto>("GET", $"/v1/ghosts/daily/{seed}?limit={clampedLimit}", null, null);
        }

        public Task<ApiResult<GravestoneUploadResponseDto>> UploadGravestoneAsync(string accessToken, string dungeonId, GravestoneUploadRequestDto request)
        {
            if (string.IsNullOrWhiteSpace(dungeonId))
            {
                return Task.FromResult(ApiResult<GravestoneUploadResponseDto>.Fail(422, "INVALID_DUNGEON_ID", "dungeonId is required.", false));
            }
            if (request == null)
            {
                return Task.FromResult(ApiResult<GravestoneUploadResponseDto>.Fail(422, "EMPTY_GRAVESTONE", "Gravestone request is null.", false));
            }

            string safeId = Uri.EscapeDataString(dungeonId.Trim());
            return SendJsonAsync<GravestoneUploadResponseDto>("POST", $"/v1/gravestones/dungeon/{safeId}", JsonUtility.ToJson(request), accessToken);
        }

        public Task<ApiResult<GravestoneListResponseDto>> GetDungeonGravestonesAsync(string dungeonId, int limit = 3)
        {
            if (string.IsNullOrWhiteSpace(dungeonId))
            {
                return Task.FromResult(ApiResult<GravestoneListResponseDto>.Fail(422, "INVALID_DUNGEON_ID", "dungeonId is required.", false));
            }

            string safeId = Uri.EscapeDataString(dungeonId.Trim());
            int clampedLimit = Mathf.Clamp(limit, 1, 3);
            return SendJsonAsync<GravestoneListResponseDto>("GET", $"/v1/gravestones/dungeon/{safeId}?limit={clampedLimit}", null, null);
        }

        private async Task<ApiResult<T>> SendJsonAsync<T>(string method, string path, string jsonBody, string accessToken)
        {
            if (config == null)
            {
                return ApiResult<T>.Fail(0, "CONFIG_MISSING", "ProfileApiConfigSO is not assigned.", false);
            }

            string url = config.BaseUrl + path;
            using var request = new UnityWebRequest(url, method);
            request.downloadHandler = new DownloadHandlerBuffer();
            request.timeout = Mathf.CeilToInt(config.RequestTimeoutSeconds);

            if (!string.IsNullOrEmpty(jsonBody))
            {
                byte[] bodyBytes = Encoding.UTF8.GetBytes(jsonBody);
                request.uploadHandler = new UploadHandlerRaw(bodyBytes);
                request.SetRequestHeader("Content-Type", "application/json");
            }

            request.SetRequestHeader("Accept", "application/json");

            if (!string.IsNullOrEmpty(accessToken))
            {
                request.SetRequestHeader("Authorization", "Bearer " + accessToken);
            }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            var pinnedHandler = new CaddyPinnedCertificateHandler(config.PinnedRootCaSha256, config.PinnedRootCaPem);
            if (pinnedHandler.HasPin)
            {
                request.certificateHandler = pinnedHandler;
                request.disposeCertificateHandlerOnDispose = true;
            }
            else
            {
                pinnedHandler.Dispose();
            }
#endif

            var op = request.SendWebRequest();
            while (!op.isDone)
            {
                await Task.Yield();
            }

            long statusCode = request.responseCode;
            string responseText = request.downloadHandler != null ? request.downloadHandler.text : string.Empty;

            if (request.result == UnityWebRequest.Result.Success)
            {
                try
                {
                    T parsed = JsonUtility.FromJson<T>(responseText);
                    return ApiResult<T>.Ok(statusCode, parsed);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[ProfileApiClient] Lỗi giải mã JSON tại {path}: {ex.GetType().Name}");
                    return ApiResult<T>.Fail(statusCode, "INVALID_RESPONSE", "Malformed JSON response from server.", false);
                }
            }

            if (request.result == UnityWebRequest.Result.ConnectionError)
            {
                string errLower = (request.error ?? string.Empty).ToLowerInvariant();
                bool isTimeout = errLower.Contains("timed out") || errLower.Contains("timeout");
                Debug.LogWarning($"[ProfileApiClient] Lỗi kết nối tại {path}: {request.error}");
                return ApiResult<T>.Fail(
                    statusCode,
                    isTimeout ? "REQUEST_TIMEOUT" : "NETWORK_UNAVAILABLE",
                    request.error ?? "Network connection failed.",
                    retryable: true);
            }

            return ParseErrorResult<T>(statusCode, responseText, request.GetResponseHeader("Retry-After"), path);
        }

        private static ApiResult<T> ParseErrorResult<T>(long statusCode, string responseText, string retryAfterHeader, string path)
        {
            int retryAfter = 0;
            if (!string.IsNullOrEmpty(retryAfterHeader))
            {
                int.TryParse(retryAfterHeader, out retryAfter);
            }

            if (!string.IsNullOrWhiteSpace(responseText))
            {
                try
                {
                    ErrorResponseDto errDto = JsonUtility.FromJson<ErrorResponseDto>(responseText);
                    if (errDto != null && errDto.error != null && !string.IsNullOrEmpty(errDto.error.code))
                    {
                        Debug.LogWarning($"[ProfileApiClient] API trả lỗi {statusCode} ({errDto.error.code}) tại {path}");
                        return ApiResult<T>.Fail(
                            statusCode,
                            errDto.error.code,
                            string.IsNullOrEmpty(errDto.error.message) ? errDto.detail : errDto.error.message,
                            errDto.error.retryable,
                            retryAfter);
                    }
                }
                catch
                {
                    // Bỏ qua nếu server trả body không phải JSON chuẩn
                }
            }

            bool fallbackRetryable = statusCode == 429 || statusCode == 503 || statusCode == 504;
            Debug.LogWarning($"[ProfileApiClient] HTTP {statusCode} tại {path}");
            return ApiResult<T>.Fail(
                statusCode,
                $"HTTP_{statusCode}",
                $"Request failed with status {statusCode}.",
                fallbackRetryable,
                retryAfter);
        }
    }
}
