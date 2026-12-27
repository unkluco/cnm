using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Account
{
    [Serializable]
    public sealed class DailyQueuedSubmission
    {
        public string ownerPlayerId;
        public string utcDay;
        public string finalDigest;
        public string rawReplayJson;
        public int attempts;
        public long enqueuedUtcTicks;
        public long nextAttemptUtcTicks;
    }

    [Serializable]
    internal sealed class DailySubmissionQueueFile
    {
        public int version = 1;
        public string ownerPlayerId;
        public List<DailyQueuedSubmission> items = new List<DailyQueuedSubmission>();
    }

    public sealed class DailyQueueFlushReport
    {
        public int Attempted;
        public int Submitted;
        public int Dropped;
        public int Deferred;
        public int SkippedWrongOwner;
        public int Remaining;
        public bool PausedForAuth;
        public string LastError = string.Empty;
    }

    /// <summary>
    /// Bounded persistent offline queue for verified Daily Run replay submissions.
    /// Uses atomic temp-file replacement so crashes never corrupt existing queued items.
    /// </summary>
    public sealed class DailySubmissionQueue
    {
        public const int MaxItems = 20;
        public const int MaxItemBytes = 65536;
        public const int MaxFileBytes = 256 * 1024;
        public const int MaxBackoffSeconds = 300;

        private const string DefaultFileName = "daily_submission_queue.json";

        private readonly string storagePath;
        private readonly string ownerPlayerId;
        private readonly List<DailyQueuedSubmission> items = new List<DailyQueuedSubmission>();

        public string StoragePath => storagePath;
        public string OwnerPlayerId => ownerPlayerId;
        public int Count => items.Count;
        public IReadOnlyList<DailyQueuedSubmission> Items => items;

        public DailySubmissionQueue(string storagePath = null, string ownerPlayerId = null)
        {
            bool usesDefaultPath = string.IsNullOrWhiteSpace(storagePath);
            this.ownerPlayerId = !string.IsNullOrWhiteSpace(ownerPlayerId)
                ? ownerPlayerId.Trim()
                : (usesDefaultPath ? AccountStorageScope.ActivePlayerId : string.Empty);
            this.storagePath = usesDefaultPath
                ? AccountStorageScope.GetAccountFilePath(DefaultFileName, ownerPlayerId)
                : storagePath;
            Load();
        }

        public bool Enqueue(string utcDay, string finalDigest, string rawReplayJson, DateTime utcNow, string ownerPlayerId = null)
        {
            string resolvedOwner = !string.IsNullOrWhiteSpace(ownerPlayerId)
                ? ownerPlayerId.Trim()
                : (!string.IsNullOrWhiteSpace(this.ownerPlayerId)
                    ? this.ownerPlayerId
                    : AccountSession.PlayerId);
            if (string.IsNullOrWhiteSpace(resolvedOwner) ||
                string.Equals(resolvedOwner, AccountSession.LocalAdminPlayerId, StringComparison.Ordinal))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(utcDay) ||
                string.IsNullOrWhiteSpace(finalDigest) ||
                string.IsNullOrWhiteSpace(rawReplayJson))
            {
                return false;
            }

            if (Encoding.UTF8.GetByteCount(rawReplayJson) > MaxItemBytes)
            {
                return false;
            }

            string normalizedDigest = finalDigest.Trim();
            for (int i = 0; i < items.Count; i++)
            {
                if (string.Equals(items[i].ownerPlayerId, resolvedOwner, StringComparison.Ordinal) &&
                    string.Equals(items[i].finalDigest, normalizedDigest, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            while (items.Count >= MaxItems)
            {
                items.RemoveAt(0);
            }

            long nowTicks = NormalizeUtcTicks(utcNow);
            items.Add(new DailyQueuedSubmission
            {
                ownerPlayerId = resolvedOwner,
                utcDay = utcDay.Trim(),
                finalDigest = normalizedDigest,
                rawReplayJson = rawReplayJson,
                attempts = 0,
                enqueuedUtcTicks = nowTicks,
                nextAttemptUtcTicks = nowTicks
            });

            Save();
            return true;
        }

        public async Task<DailyQueueFlushReport> FlushPendingAsync(IProfileApi api, string accessToken, DateTime utcNow, string currentPlayerId = null)
        {
            var report = new DailyQueueFlushReport
            {
                Remaining = items.Count
            };

            if (api == null)
            {
                report.LastError = "API_MISSING";
                return report;
            }

            if (string.IsNullOrEmpty(accessToken))
            {
                report.PausedForAuth = items.Count > 0;
                report.LastError = items.Count > 0 ? "UNAUTHORIZED" : string.Empty;
                return report;
            }

            string expectedOwner = !string.IsNullOrWhiteSpace(currentPlayerId)
                ? currentPlayerId.Trim()
                : AccountSession.PlayerId;
            if (string.IsNullOrWhiteSpace(expectedOwner) ||
                string.Equals(expectedOwner, AccountSession.LocalAdminPlayerId, StringComparison.Ordinal))
            {
                report.LastError = items.Count > 0 ? "OWNER_MISMATCH" : string.Empty;
                return report;
            }

            long nowTicks = NormalizeUtcTicks(utcNow);
            bool dirty = false;
            int index = 0;

            while (index < items.Count)
            {
                DailyQueuedSubmission entry = items[index];
                if (entry == null || entry.nextAttemptUtcTicks > nowTicks)
                {
                    index++;
                    continue;
                }

                // Preserve entries belonging to another account or lacking an owner stamp without submitting or deleting.
                if (string.IsNullOrEmpty(entry.ownerPlayerId) ||
                    !string.Equals(entry.ownerPlayerId, expectedOwner, StringComparison.Ordinal))
                {
                    report.SkippedWrongOwner++;
                    index++;
                    continue;
                }

                report.Attempted++;
                ApiResult<DailySubmitResponseDto> result = await api.SubmitDailyReplayAsync(accessToken, entry.rawReplayJson);

                if (result != null && result.Success)
                {
                    items.RemoveAt(index);
                    dirty = true;

                    if (result.Data != null && result.Data.accepted)
                    {
                        report.Submitted++;
                    }
                    else
                    {
                        report.Dropped++;
                        string reason = result.Data != null ? result.Data.reason : string.Empty;
                        report.LastError = string.IsNullOrWhiteSpace(reason) ? "REJECTED" : reason;
                    }
                    continue;
                }

                long statusCode = result != null ? result.StatusCode : 0;

                // Keep queued item paused on 401 so user can re-authenticate without losing their run.
                if (statusCode == 401)
                {
                    report.PausedForAuth = true;
                    report.Deferred++;
                    report.LastError = "UNAUTHORIZED";
                    break;
                }

                if (IsPermanentRejection(statusCode))
                {
                    items.RemoveAt(index);
                    dirty = true;
                    report.Dropped++;
                    report.LastError = FormatShortError(result);
                    continue;
                }

                if (IsRetryable(result, statusCode))
                {
                    entry.attempts++;
                    int backoffSeconds = Math.Min(MaxBackoffSeconds, 1 << Math.Min(entry.attempts, 9));
                    int retryAfter = result != null ? Math.Max(0, result.RetryAfterSeconds) : 0;
                    int delaySeconds = Math.Max(backoffSeconds, retryAfter);
                    entry.nextAttemptUtcTicks = nowTicks + TimeSpan.FromSeconds(delaySeconds).Ticks;
                    dirty = true;
                    report.Deferred++;
                    report.LastError = FormatShortError(result);
                    index++;
                    continue;
                }

                items.RemoveAt(index);
                dirty = true;
                report.Dropped++;
                report.LastError = FormatShortError(result);
            }

            if (dirty)
            {
                Save();
            }

            report.Remaining = items.Count;
            return report;
        }

        private void Load()
        {
            items.Clear();

            if (!File.Exists(storagePath))
            {
                return;
            }

            try
            {
                var fileInfo = new FileInfo(storagePath);
                if (fileInfo.Length > MaxFileBytes)
                {
                    Debug.LogWarning($"[DailySubmissionQueue] Queue file exceeds {MaxFileBytes} bytes; resetting.");
                    return;
                }

                string json = File.ReadAllText(storagePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return;
                }

                DailySubmissionQueueFile parsed = JsonUtility.FromJson<DailySubmissionQueueFile>(json);
                if (parsed == null || parsed.items == null)
                {
                    Debug.LogWarning("[DailySubmissionQueue] Corrupt queue file; starting empty.");
                    return;
                }

                for (int i = 0; i < parsed.items.Count; i++)
                {
                    DailyQueuedSubmission entry = parsed.items[i];
                    if (entry == null ||
                        string.IsNullOrWhiteSpace(entry.utcDay) ||
                        string.IsNullOrWhiteSpace(entry.finalDigest) ||
                        string.IsNullOrWhiteSpace(entry.rawReplayJson))
                    {
                        continue;
                    }

                    if (Encoding.UTF8.GetByteCount(entry.rawReplayJson) > MaxItemBytes)
                    {
                        continue;
                    }

                    items.Add(entry);
                }

                while (items.Count > MaxItems)
                {
                    items.RemoveAt(0);
                }
            }
            catch (Exception ex)
            {
                items.Clear();
                Debug.LogWarning($"[DailySubmissionQueue] Failed to load queue file ({ex.GetType().Name}); starting empty.");
            }
        }

        private void Save()
        {
            string directory = Path.GetDirectoryName(storagePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var wrapper = new DailySubmissionQueueFile
            {
                version = 1,
                ownerPlayerId = !string.IsNullOrWhiteSpace(this.ownerPlayerId)
                    ? this.ownerPlayerId
                    : (items.Count > 0 ? (items[0].ownerPlayerId ?? string.Empty) : string.Empty),
                items = items
            };

            string json = JsonUtility.ToJson(wrapper);
            byte[] bytes = Encoding.UTF8.GetBytes(json);

            // Guarantee we never persist a file that Load() would later reject as oversized.
            while (bytes.Length > MaxFileBytes && items.Count > 0)
            {
                items.RemoveAt(0);
                json = JsonUtility.ToJson(wrapper);
                bytes = Encoding.UTF8.GetBytes(json);
            }

            string tmpPath = storagePath + ".tmp";
            try
            {
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }

                if (File.Exists(storagePath))
                {
                    try
                    {
                        File.Replace(tmpPath, storagePath, null, true);
                    }
                    catch (Exception)
                    {
                        // Fallback for filesystems where File.Replace is unsupported.
                        File.Delete(storagePath);
                        File.Move(tmpPath, storagePath);
                    }
                }
                else
                {
                    File.Move(tmpPath, storagePath);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[DailySubmissionQueue] Failed to persist queue atomically ({ex.GetType().Name}).");
                try
                {
                    if (File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch (Exception)
                {
                    // Best-effort cleanup of temp file.
                }
            }
        }

        private static long NormalizeUtcTicks(DateTime utcNow)
        {
            return utcNow.Kind == DateTimeKind.Local ? utcNow.ToUniversalTime().Ticks : utcNow.Ticks;
        }

        private static bool IsPermanentRejection(long statusCode)
        {
            return statusCode == 400 ||
                   statusCode == 403 ||
                   statusCode == 404 ||
                   statusCode == 409 ||
                   statusCode == 413 ||
                   statusCode == 422;
        }

        private static bool IsRetryable(ApiResult<DailySubmitResponseDto> result, long statusCode)
        {
            if (result == null)
            {
                return true;
            }

            return result.Retryable || statusCode == 0 || statusCode == 429 || statusCode >= 500;
        }

        private static string FormatShortError(ApiResult<DailySubmitResponseDto> result)
        {
            if (result == null)
            {
                return "NETWORK_ERROR";
            }

            if (!string.IsNullOrWhiteSpace(result.ErrorCode))
            {
                return result.ErrorCode;
            }

            return $"HTTP_{result.StatusCode}";
        }
    }
}
