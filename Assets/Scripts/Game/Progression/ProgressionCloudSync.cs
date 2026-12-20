using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LightSouls.Account;

namespace LightSouls.Game.Progression
{
    public sealed class ProgressionSyncResult
    {
        public bool Success;
        public bool ResolvedConflict;
        public int ServerVersion;
        public string ErrorCode = string.Empty;
        public string ErrorMessage = string.Empty;
    }

    /// <summary>
    /// Optimistic versioned cloud sync for meta-progression.
    /// Uses monotonic max-merge on both initial pull and HTTP 409 conflict retry so progress is never lost.
    /// </summary>
    public static class ProgressionCloudSync
    {
        public static async Task<ProgressionSyncResult> SyncAsync(
            RuneMasteryTracker tracker,
            IProfileApi api,
            string accessToken)
        {
            var result = new ProgressionSyncResult();
            if (tracker == null || api == null || string.IsNullOrEmpty(accessToken))
            {
                result.ErrorCode = "INVALID_SYNC_CONTEXT";
                result.ErrorMessage = "Tracker, API client, or access token is missing.";
                return result;
            }

            ApiResult<PlayerProgressionDto> initialGet = await api.GetProgressionAsync(accessToken);
            if (initialGet == null || !initialGet.Success)
            {
                result.ErrorCode = initialGet != null ? initialGet.ErrorCode : "NETWORK_ERROR";
                result.ErrorMessage = initialGet != null ? initialGet.ErrorMessage : "Failed to fetch progression.";
                return result;
            }

            if (initialGet.Data != null)
            {
                tracker.MergeFrom(FromDto(initialGet.Data));
            }

            ApiResult<PlayerProgressionDto> firstPut = await api.UpdateProgressionAsync(accessToken, ToRequestDto(tracker.State));
            if (firstPut != null && firstPut.Success && firstPut.Data != null)
            {
                tracker.MergeFrom(FromDto(firstPut.Data));
                tracker.SetProgressionVersion(firstPut.Data.progressionVersion);
                result.Success = true;
                result.ServerVersion = firstPut.Data.progressionVersion;
                return result;
            }

            if (firstPut != null && firstPut.StatusCode == 409)
            {
                ApiResult<PlayerProgressionDto> retryGet = await api.GetProgressionAsync(accessToken);
                if (retryGet == null || !retryGet.Success || retryGet.Data == null)
                {
                    result.ErrorCode = retryGet != null ? retryGet.ErrorCode : "CONFLICT_REFRESH_FAILED";
                    result.ErrorMessage = retryGet != null ? retryGet.ErrorMessage : "Failed to refresh progression after conflict.";
                    return result;
                }

                tracker.MergeFrom(FromDto(retryGet.Data));
                tracker.SetProgressionVersion(retryGet.Data.progressionVersion);

                ApiResult<PlayerProgressionDto> retryPut = await api.UpdateProgressionAsync(accessToken, ToRequestDto(tracker.State));
                if (retryPut != null && retryPut.Success && retryPut.Data != null)
                {
                    tracker.MergeFrom(FromDto(retryPut.Data));
                    tracker.SetProgressionVersion(retryPut.Data.progressionVersion);
                    result.Success = true;
                    result.ResolvedConflict = true;
                    result.ServerVersion = retryPut.Data.progressionVersion;
                    return result;
                }

                result.ErrorCode = retryPut != null ? retryPut.ErrorCode : "CONFLICT_RETRY_FAILED";
                result.ErrorMessage = retryPut != null ? retryPut.ErrorMessage : "Failed to push merged progression.";
                return result;
            }

            result.ErrorCode = firstPut != null ? firstPut.ErrorCode : "NETWORK_ERROR";
            result.ErrorMessage = firstPut != null ? firstPut.ErrorMessage : "Failed to upload progression.";
            return result;
        }

        public static PlayerProgressionState FromDto(PlayerProgressionDto dto)
        {
            var state = new PlayerProgressionState
            {
                schemaVersion = dto.schemaVersion > 0 ? dto.schemaVersion : PlayerProgressionState.CurrentSchemaVersion,
                progressionVersion = Math.Max(0, dto.progressionVersion),
                roomsCleared = Math.Max(0, dto.roomsCleared),
                bossesDefeated = Math.Max(0, dto.bossesDefeated),
                dailyRunsCompleted = Math.Max(0, dto.dailyRunsCompleted),
                updatedAtUtc = dto.updatedAt ?? string.Empty
            };

            if (dto.runeMastery != null)
            {
                for (int i = 0; i < dto.runeMastery.Count; i++)
                {
                    RuneMasteryEntryDto entry = dto.runeMastery[i];
                    if (entry != null && !string.IsNullOrWhiteSpace(entry.glyphId))
                    {
                        state.SetCastCount(entry.glyphId, Math.Max(0, entry.castCount));
                    }
                }
            }

            if (dto.unlockedAchievementIds != null)
            {
                for (int i = 0; i < dto.unlockedAchievementIds.Count; i++)
                {
                    state.AddAchievement(dto.unlockedAchievementIds[i]);
                }
            }

            return state;
        }

        public static UpdatePlayerProgressionRequestDto ToRequestDto(PlayerProgressionState state)
        {
            var req = new UpdatePlayerProgressionRequestDto
            {
                roomsCleared = Math.Max(0, state.roomsCleared),
                bossesDefeated = Math.Max(0, state.bossesDefeated),
                dailyRunsCompleted = Math.Max(0, state.dailyRunsCompleted),
                progressionVersion = Math.Max(0, state.progressionVersion),
                runeMastery = new List<RuneMasteryEntryDto>(),
                unlockedAchievementIds = new List<string>()
            };

            if (state.runeMastery != null)
            {
                for (int i = 0; i < state.runeMastery.Count; i++)
                {
                    RuneMasteryRecord rec = state.runeMastery[i];
                    if (rec != null && !string.IsNullOrWhiteSpace(rec.glyphId))
                    {
                        req.runeMastery.Add(new RuneMasteryEntryDto
                        {
                            glyphId = rec.glyphId,
                            castCount = Math.Max(0, rec.castCount)
                        });
                    }
                }
            }

            if (state.unlockedAchievementIds != null)
            {
                for (int i = 0; i < state.unlockedAchievementIds.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(state.unlockedAchievementIds[i]))
                    {
                        req.unlockedAchievementIds.Add(state.unlockedAchievementIds[i]);
                    }
                }
            }

            return req;
        }
    }
}
