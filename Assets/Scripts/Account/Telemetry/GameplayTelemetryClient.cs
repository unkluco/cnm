using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace LightSouls.Account.Telemetry
{
    [Serializable]
    internal sealed class TelemetryQueueFile
    {
        public int version = 1;
        public string sessionId = string.Empty;
        public List<TelemetryEventRecord> events = new List<TelemetryEventRecord>();
    }

    public sealed class TelemetryFlushReport
    {
        public int Sent;
        public int Dropped;
        public int Remaining;
        public string LastError = string.Empty;
    }

    /// <summary>
    /// Privacy-first bounded offline telemetry client using atomic JSON persistence.
    /// Accepts only allowlisted event types, redacts sensitive strings, and never stores raw strokes or PII.
    /// </summary>
    public sealed class GameplayTelemetryClient
    {
        public const int MaxQueue = 100;
        public const int MaxBatchSize = 50;
        public const int MaxFileBytes = 65536;
        public const int MaxDetailLength = 256;
        private const string DefaultFileName = "telemetry_queue.json";

        private readonly string _storagePath;
        private readonly string _sessionId;
        private readonly List<TelemetryEventRecord> _queue = new List<TelemetryEventRecord>();
        private bool _flushInProgress;

        public string StoragePath => _storagePath;
        public string SessionId => _sessionId;
        public int PendingCount => _queue.Count;
        public IReadOnlyList<TelemetryEventRecord> PendingEvents => _queue;

        public GameplayTelemetryClient(string storagePath = null, string sessionId = null)
        {
            _storagePath = string.IsNullOrWhiteSpace(storagePath)
                ? Path.Combine(Application.persistentDataPath, DefaultFileName)
                : storagePath;
            _sessionId = string.IsNullOrWhiteSpace(sessionId)
                ? Guid.NewGuid().ToString("N")
                : sessionId.Trim();
            Load();
        }

        public bool TrackEvent(string eventType, string status = "", float metricMs = 0f, string detail = "")
        {
            if (!TelemetryEventTypes.IsAllowed(eventType))
            {
                return false;
            }

            string cleanDetail = CrashBreadcrumbBuffer.RedactSensitiveText(detail);
            if (cleanDetail.Length > MaxDetailLength)
            {
                cleanDetail = cleanDetail.Substring(0, MaxDetailLength);
            }

            string cleanStatus = CrashBreadcrumbBuffer.RedactSensitiveText(status);
            if (cleanStatus.Length > 48)
            {
                cleanStatus = cleanStatus.Substring(0, 48);
            }

            float safeMs = float.IsNaN(metricMs) || float.IsInfinity(metricMs) || metricMs < 0f ? 0f : metricMs;

            while (_queue.Count >= MaxQueue)
            {
                _queue.RemoveAt(0);
            }

            _queue.Add(new TelemetryEventRecord
            {
                eventType = eventType,
                status = cleanStatus,
                metricMs = safeMs,
                detail = cleanDetail,
                occurredAtUtc = DateTime.UtcNow.ToString("O")
            });

            Save();
            return true;
        }

        public async Task<TelemetryFlushReport> FlushAsync(IProfileApi api, string accessToken = null)
        {
            var report = new TelemetryFlushReport
            {
                Remaining = _queue.Count
            };

            if (api == null || _queue.Count == 0 || _flushInProgress)
            {
                return report;
            }

            _flushInProgress = true;
            try
            {
                int batchCount = Math.Min(MaxBatchSize, _queue.Count);
                var req = new TelemetryBatchRequestDto
                {
                    sessionId = _sessionId,
                    clientVersion = Application.version ?? "1.0.0",
                    events = new List<TelemetryEventDto>(batchCount)
                };

                for (int i = 0; i < batchCount; i++)
                {
                    TelemetryEventRecord rec = _queue[i];
                    req.events.Add(new TelemetryEventDto
                    {
                        eventType = rec.eventType,
                        status = rec.status,
                        metricMs = rec.metricMs,
                        detail = rec.detail,
                        occurredAtUtc = rec.occurredAtUtc
                    });
                }

                ApiResult<TelemetryBatchResponseDto> response = await api.PostTelemetryBatchAsync(accessToken, req);
                if (response != null && response.Success)
                {
                    _queue.RemoveRange(0, batchCount);
                    report.Sent = batchCount;
                    Save();
                }
                else
                {
                    long statusCode = response != null ? response.StatusCode : 0;
                    report.LastError = response != null ? response.ErrorCode : "NETWORK_ERROR";
                    if (statusCode == 400 || statusCode == 413 || statusCode == 422)
                    {
                        _queue.RemoveRange(0, batchCount);
                        report.Dropped = batchCount;
                        Save();
                    }
                }
            }
            finally
            {
                _flushInProgress = false;
                report.Remaining = _queue.Count;
            }

            return report;
        }

        private void Load()
        {
            _queue.Clear();
            if (!File.Exists(_storagePath))
            {
                return;
            }

            try
            {
                var info = new FileInfo(_storagePath);
                if (info.Length > MaxFileBytes)
                {
                    return;
                }

                string json = File.ReadAllText(_storagePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return;
                }

                TelemetryQueueFile parsed = JsonUtility.FromJson<TelemetryQueueFile>(json);
                if (parsed == null || parsed.events == null)
                {
                    return;
                }

                for (int i = 0; i < parsed.events.Count; i++)
                {
                    TelemetryEventRecord rec = parsed.events[i];
                    if (rec != null && TelemetryEventTypes.IsAllowed(rec.eventType))
                    {
                        _queue.Add(rec);
                    }
                }

                while (_queue.Count > MaxQueue)
                {
                    _queue.RemoveAt(0);
                }
            }
            catch (Exception ex)
            {
                _queue.Clear();
                Debug.LogWarning($"[Telemetry] Failed to load queue ({ex.GetType().Name}); resetting.");
            }
        }

        private void Save()
        {
            string dir = Path.GetDirectoryName(_storagePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var fileObj = new TelemetryQueueFile
            {
                version = 1,
                sessionId = _sessionId,
                events = _queue
            };

            string json = JsonUtility.ToJson(fileObj);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            while (bytes.Length > MaxFileBytes && _queue.Count > 0)
            {
                _queue.RemoveAt(0);
                json = JsonUtility.ToJson(fileObj);
                bytes = Encoding.UTF8.GetBytes(json);
            }

            string tmpPath = _storagePath + ".tmp";
            try
            {
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }

                if (File.Exists(_storagePath))
                {
                    try
                    {
                        File.Replace(tmpPath, _storagePath, null, true);
                    }
                    catch (Exception)
                    {
                        File.Delete(_storagePath);
                        File.Move(tmpPath, _storagePath);
                    }
                }
                else
                {
                    File.Move(tmpPath, _storagePath);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[Telemetry] Failed to persist queue ({ex.GetType().Name}).");
                try
                {
                    if (File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch (Exception)
                {
                    // Best-effort cleanup.
                }
            }
        }
    }
}
