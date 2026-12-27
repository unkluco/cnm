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
            string accessToken,
            string expectedPlayerId = null)
        {
            var result = new ProgressionSyncResult();
            if (tracker == null || api == null || string.IsNullOrEmpty(accessToken))
            {
                result.ErrorCode = "INVALID_SYNC_CONTEXT";
                result.ErrorMessage = "Tracker, API client, or access token is missing.";
                return result;
            }

            string playerId = !string.IsNullOrWhiteSpace(expectedPlayerId)
                ? expectedPlayerId.Trim()
                : AccountSession.PlayerId;
            if (!string.IsNullOrWhiteSpace(tracker.State.ownerPlayerId) &&
                !string.Equals(tracker.State.ownerPlayerId, playerId, StringComparison.Ordinal))
            {
                result.ErrorCode = "OWNER_MISMATCH";
                result.ErrorMessage = "Local progression belongs to a different account.";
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
                if (!string.IsNullOrWhiteSpace(initialGet.Data.playerId) &&
                    !string.Equals(initialGet.Data.playerId, playerId, StringComparison.Ordinal))
                {
                    result.ErrorCode = "OWNER_MISMATCH";
                    result.ErrorMessage = "Server progression belongs to a different account.";
                    return result;
                }
                tracker.MergeFrom(FromDto(initialGet.Data));
            }
            if (!string.IsNullOrWhiteSpace(playerId))
            {
                tracker.State.ownerPlayerId = playerId;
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

                if (!string.IsNullOrWhiteSpace(retryGet.Data.playerId) &&
                    !string.Equals(retryGet.Data.playerId, playerId, StringComparison.Ordinal))
                {
                    result.ErrorCode = "OWNER_MISMATCH";
                    result.ErrorMessage = "Server progression belongs to a different account.";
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
                ownerPlayerId = dto.playerId ?? string.Empty,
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

            if (dto.deviceCounters != null)
            {
                for (int i = 0; i < dto.deviceCounters.Count; i++)
                {
                    DeviceProgressionCounterDto src = dto.deviceCounters[i];
                    if (src == null)
                    {
                        continue;
                    }
                    var dst = new DeviceProgressionCounter
                    {
                        deviceId = string.IsNullOrWhiteSpace(src.deviceId) ? PlayerProgressionState.LegacyDeviceId : src.deviceId.Trim(),
                        roomsCleared = Math.Max(0, src.roomsCleared),
                        bossesDefeated = Math.Max(0, src.bossesDefeated),
                        dailyRunsCompleted = Math.Max(0, src.dailyRunsCompleted)
                    };
                    if (src.runeMastery != null)
                    {
                        for (int j = 0; j < src.runeMastery.Count; j++)
                        {
                            RuneMasteryEntryDto entry = src.runeMastery[j];
                            if (entry != null && !string.IsNullOrWhiteSpace(entry.glyphId))
                            {
                                dst.runeMastery.Add(new RuneMasteryRecord
                                {
                                    glyphId = entry.glyphId.Trim().ToLowerInvariant(),
                                    castCount = Math.Max(0, entry.castCount)
                                });
                            }
                        }
                    }
                    state.deviceCounters.Add(dst);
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
            PlayerProgressionState normalized = state.Clone();
            normalized.LiftLegacyTotalsIntoDeviceCounters();

            var req = new UpdatePlayerProgressionRequestDto
            {
                roomsCleared = Math.Max(0, normalized.roomsCleared),
                bossesDefeated = Math.Max(0, normalized.bossesDefeated),
                dailyRunsCompleted = Math.Max(0, normalized.dailyRunsCompleted),
                progressionVersion = Math.Max(0, normalized.progressionVersion),
                runeMastery = new List<RuneMasteryEntryDto>(),
                deviceCounters = new List<DeviceProgressionCounterDto>(),
                unlockedAchievementIds = new List<string>()
            };

            if (normalized.runeMastery != null)
            {
                for (int i = 0; i < normalized.runeMastery.Count; i++)
                {
                    RuneMasteryRecord rec = normalized.runeMastery[i];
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

            if (normalized.deviceCounters != null)
            {
                for (int i = 0; i < normalized.deviceCounters.Count; i++)
                {
                    DeviceProgressionCounter c = normalized.deviceCounters[i];
                    if (c == null)
                    {
                        continue;
                    }
                    var dto = new DeviceProgressionCounterDto
                    {
                        deviceId = string.IsNullOrWhiteSpace(c.deviceId) ? PlayerProgressionState.LegacyDeviceId : c.deviceId.Trim(),
                        roomsCleared = Math.Max(0, c.roomsCleared),
                        bossesDefeated = Math.Max(0, c.bossesDefeated),
                        dailyRunsCompleted = Math.Max(0, c.dailyRunsCompleted),
                        runeMastery = new List<RuneMasteryEntryDto>()
                    };
                    if (c.runeMastery != null)
                    {
                        for (int j = 0; j < c.runeMastery.Count; j++)
                        {
                            RuneMasteryRecord rec = c.runeMastery[j];
                            if (rec != null && !string.IsNullOrWhiteSpace(rec.glyphId))
                            {
                                dto.runeMastery.Add(new RuneMasteryEntryDto
                                {
                                    glyphId = rec.glyphId,
                                    castCount = Math.Max(0, rec.castCount)
                                });
                            }
                        }
                    }
                    req.deviceCounters.Add(dto);
                }
            }

            if (normalized.unlockedAchievementIds != null)
            {
                for (int i = 0; i < normalized.unlockedAchievementIds.Count; i++)
                {
                    if (!string.IsNullOrWhiteSpace(normalized.unlockedAchievementIds[i]))
                    {
                        req.unlockedAchievementIds.Add(normalized.unlockedAchievementIds[i]);
                    }
                }
            }

            return req;
        }
    }
}
