using System;
using System.Threading.Tasks;
using LightSouls.Account;
using LightSouls.Common;
using LightSouls.MapGeneration;
using UnityEngine;

namespace LightSouls.Game.Replay
{
    public sealed class DailyRunCompletionResult
    {
        public bool Completed;
        public bool Submitted;
        public bool QueuedOffline;
        public string FinalDigest = string.Empty;
        public string SubmitJson = string.Empty;
        public DailySubmitResponseDto Response;
        public string ErrorCode = string.Empty;
        public string ErrorMessage = string.Empty;
        public int PendingQueueCount;
    }

    /// <summary>
    /// Connects DailyDungeonCoordinator, DailySubmissionQueue, AccountSession, and IProfileApi
    /// into one complete lifecycle: Start Daily -> Record -> Complete -> Submit or Enqueue offline -> Auto-flush.
    /// </summary>
    public sealed class DailyRunSessionController : IDisposable
    {
        private readonly IProfileApi _api;
        private DailySubmissionQueue _queue;
        private readonly bool _ownsScopedQueue;
        private readonly DailyDungeonCoordinator _coordinator;
        private readonly SoulEchoRecorderBuffer _echoBuffer = new SoulEchoRecorderBuffer();
        private readonly Func<DateTime> _utcClock;
        private readonly bool _autoFlushOnLogin;

        private bool _disposed;
        private bool _isFlushing;
        private string _activeRunOwnerPlayerId = string.Empty;

        public static DailyRunSessionController ActiveInstance { get; private set; }

        public DailyDungeonCoordinator Coordinator => _coordinator;
        public DailySubmissionQueue Queue => _queue;
        public bool IsActive => _coordinator.IsActive;
        public DailyRunSession ActiveSession => _coordinator.ActiveSession;
        public bool HasActiveSession => _coordinator.IsActive;
        public int PendingQueueCount => _queue != null ? _queue.Count : 0;
        public string LastFinalDigest { get; private set; } = string.Empty;
        public byte[] LastSoulEchoBytes { get; private set; }
        public string LastSoulEchoBase64 { get; private set; } = string.Empty;
        public bool IsSoulEchoGhostEnabled => GameSettings.SoulEchoGhostEnabled;
        public string LastError => _coordinator.LastError;
        public DailyQueueFlushReport LastFlushReport { get; private set; }

        public string LastHashPrefix
        {
            get
            {
                if (!string.IsNullOrEmpty(LastFinalDigest))
                {
                    return LastFinalDigest.Length > 12 ? LastFinalDigest.Substring(0, 12) : LastFinalDigest;
                }

                if (_coordinator.IsActive)
                {
                    DailyRunSession session = _coordinator.ActiveSession;
                    string genesis = RunReplayLog.ComputeGenesisHash(
                        RunReplayLog.CurrentFormatVersion,
                        session.UtcDay,
                        session.Seed);
                    return genesis.Length > 12 ? genesis.Substring(0, 12) : genesis;
                }

                return "-";
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            ActiveInstance = null;
        }

        public DailyRunSessionController(
            IProfileApi api,
            DailySubmissionQueue queue = null,
            DailyDungeonCoordinator coordinator = null,
            Func<DateTime> utcClock = null,
            bool autoFlushOnLogin = true)
        {
            _api = api;
            _ownsScopedQueue = queue == null;
            _queue = queue ?? new DailySubmissionQueue(ownerPlayerId: AccountStorageScope.ActivePlayerId);
            _coordinator = coordinator ?? new DailyDungeonCoordinator();
            _utcClock = utcClock ?? (() => DateTime.UtcNow);
            _autoFlushOnLogin = autoFlushOnLogin;

            ActiveInstance = this;
            if (_autoFlushOnLogin || _ownsScopedQueue)
            {
                AccountSession.Changed += HandleSessionChanged;
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_autoFlushOnLogin || _ownsScopedQueue)
            {
                AccountSession.Changed -= HandleSessionChanged;
            }

            if (ActiveInstance == this)
            {
                ActiveInstance = null;
            }
        }

        public bool StartDailyRun(string gameVersion, int saveVersion, DungeonGenerator generator = null)
        {
            DateTime now = GetUtcNow();
            bool started = _coordinator.StartDailyRun(now, gameVersion, saveVersion, generator);
            if (started)
            {
                _activeRunOwnerPlayerId = AccountSession.PlayerId ?? string.Empty;
                LastFinalDigest = string.Empty;
                LastSoulEchoBytes = null;
                LastSoulEchoBase64 = string.Empty;
                _echoBuffer.Reset(_coordinator.ActiveSession.Seed);
            }
            return started;
        }

        public bool StartDailyRun(string gameVersion, int saveVersion, Func<int, bool> seedGeneratorCallback)
        {
            DateTime now = GetUtcNow();
            bool started = _coordinator.StartDailyRun(now, gameVersion, saveVersion, seedGeneratorCallback);
            if (started)
            {
                _activeRunOwnerPlayerId = AccountSession.PlayerId ?? string.Empty;
                LastFinalDigest = string.Empty;
                LastSoulEchoBytes = null;
                LastSoulEchoBase64 = string.Empty;
                _echoBuffer.Reset(_coordinator.ActiveSession.Seed);
            }
            return started;
        }

        public void SetSoulEchoGhostEnabled(bool enabled) => GameSettings.SetSoulEchoGhostEnabled(enabled);

        public bool RecordGhostSample(float timeSeconds, Vector3 position, float yawDeg)
        {
            return _coordinator.IsActive && _echoBuffer.RecordMotion(timeSeconds, position, yawDeg);
        }

        public bool RecordGhostRuneCast(float timeSeconds, int glyphId, bool perfectInk = false)
        {
            if (!_coordinator.IsActive)
                return false;
            SoulEchoEventKind kind = perfectInk ? SoulEchoEventKind.PerfectInkCast : SoulEchoEventKind.RuneCast;
            byte clampedGlyph = glyphId >= 0 && glyphId <= 255 ? (byte)glyphId : (byte)255;
            return _echoBuffer.RecordEvent(timeSeconds, kind, clampedGlyph, perfectInk ? (byte)1 : (byte)0);
        }

        public byte[] BuildCurrentSoulEchoBytes(int maxBytes = SoulEchoCodec.MaxBinaryBytes)
        {
            return _echoBuffer.BuildPayload(maxBytes);
        }

        public bool AttachGhostPlayer(SoulEchoGhostPlayer ghostPlayer, byte[] ghostPayload, float floorY = 0f)
        {
            if (ghostPlayer == null || ghostPayload == null || !_coordinator.IsActive)
                return false;
            if (!ghostPlayer.LoadPayload(ghostPayload, out _))
                return false;
            ghostPlayer.StartPlayback(floorY);
            return true;
        }

        public bool RecordRoomEntered(int tick, int roomIndex) => _coordinator.RecordRoomEntered(tick, roomIndex);
        public bool RecordRuneCast(int tick, int glyphId) => _coordinator.RecordRuneCast(tick, glyphId);
        public bool RecordEnemyDefeated(int tick, int enemyKind) => _coordinator.RecordEnemyDefeated(tick, enemyKind);
        public bool RecordDamageTaken(int tick, int amount) => _coordinator.RecordDamageTaken(tick, amount);
        public bool RecordRoomCleared(int tick, int roomIndex, int currentHp, int score, int rngCursor)
            => _coordinator.RecordRoomCleared(tick, roomIndex, currentHp, score, rngCursor);
        public bool RecordBossDefeated(int tick, int bossKind) => _coordinator.RecordBossDefeated(tick, bossKind);

        public async Task<DailyRunCompletionResult> CompleteAndSubmitAsync(int tick, bool victory)
        {
            var result = new DailyRunCompletionResult
            {
                PendingQueueCount = PendingQueueCount
            };

            if (!_coordinator.IsActive)
            {
                result.ErrorCode = "NO_ACTIVE_DAILY";
                result.ErrorMessage = "No active daily run.";
                return result;
            }

            DailyRunSession session = _coordinator.ActiveSession;
            if (!_coordinator.CompleteDailyRun(tick, victory, out string submitJson))
            {
                result.ErrorCode = "COMPLETE_FAILED";
                result.ErrorMessage = _coordinator.LastError ?? "Failed to finalize daily replay.";
                return result;
            }

            if (!RunReplayLog.TryFromJson(submitJson, out RunReplayLog verifiedLog, out string parseError))
            {
                result.ErrorCode = "REPLAY_INVALID";
                result.ErrorMessage = parseError ?? "Replay verification failed.";
                return result;
            }

            result.Completed = true;
            result.SubmitJson = submitJson;
            result.FinalDigest = verifiedLog.finalDigest;
            LastFinalDigest = verifiedLog.finalDigest;
            LastSoulEchoBytes = _echoBuffer.KeyframeCount > 0 || _echoBuffer.EventCount > 0
                ? _echoBuffer.BuildPayload(SoulEchoCodec.MaxBinaryBytes)
                : null;
            LastSoulEchoBase64 = LastSoulEchoBytes != null
                ? Convert.ToBase64String(LastSoulEchoBytes)
                : string.Empty;

            DateTime now = GetUtcNow();
            if (AccountSession.IsLocalAdmin)
            {
                result.ErrorCode = "LOCAL_ADMIN_SANDBOX";
                result.ErrorMessage = "Local admin sandbox runs are never submitted or queued.";
                result.PendingQueueCount = PendingQueueCount;
                return result;
            }

            if (_api == null || !AccountSession.IsCloudSyncEnabled)
            {
                result.QueuedOffline = TryEnqueueOwned(session.UtcDay, verifiedLog.finalDigest, submitJson, now);
                result.ErrorCode = _api == null ? "API_MISSING" : "OFFLINE_OR_LOGGED_OUT";
                result.ErrorMessage = result.QueuedOffline
                    ? "Queued daily replay for automatic sync."
                    : "Unable to queue daily replay offline.";
                result.PendingQueueCount = PendingQueueCount;
                return result;
            }

            ApiResult<DailySubmitResponseDto> apiResult = await _api.SubmitDailyReplayAsync(AccountSession.AccessToken, submitJson);
            if (apiResult != null && apiResult.Success && apiResult.Data != null && apiResult.Data.accepted)
            {
                result.Submitted = true;
                result.Response = apiResult.Data;
                result.PendingQueueCount = PendingQueueCount;
                return result;
            }

            if (apiResult != null && apiResult.Success && apiResult.Data != null && !apiResult.Data.accepted)
            {
                result.Response = apiResult.Data;
                result.ErrorCode = string.IsNullOrEmpty(apiResult.Data.reason) ? "REJECTED" : apiResult.Data.reason;
                result.ErrorMessage = "Server rejected daily replay.";
                result.PendingQueueCount = PendingQueueCount;
                return result;
            }

            long statusCode = apiResult != null ? apiResult.StatusCode : 0;
            bool permanentRejection = statusCode == 400 ||
                                      statusCode == 403 ||
                                      statusCode == 404 ||
                                      statusCode == 409 ||
                                      statusCode == 413 ||
                                      statusCode == 422;

            result.ErrorCode = apiResult != null && !string.IsNullOrEmpty(apiResult.ErrorCode)
                ? apiResult.ErrorCode
                : "HTTP_" + statusCode;
            result.ErrorMessage = apiResult != null ? apiResult.ErrorMessage : "Network failure.";

            if (!permanentRejection)
            {
                result.QueuedOffline = TryEnqueueOwned(session.UtcDay, verifiedLog.finalDigest, submitJson, now);
            }

            result.PendingQueueCount = PendingQueueCount;
            return result;
        }

        public async Task<DailyQueueFlushReport> FlushPendingAsync()
        {
            if (_isFlushing)
            {
                return new DailyQueueFlushReport
                {
                    Remaining = PendingQueueCount,
                    LastError = "FLUSH_IN_PROGRESS"
                };
            }

            _isFlushing = true;
            try
            {
                RebindScopedQueueIfNeeded();
                string token = AccountSession.IsCloudSyncEnabled ? AccountSession.AccessToken : string.Empty;
                string currentPlayerId = AccountSession.IsCloudSyncEnabled ? AccountSession.PlayerId : string.Empty;
                DailyQueueFlushReport report = await _queue.FlushPendingAsync(_api, token, GetUtcNow(), currentPlayerId);
                LastFlushReport = report;
                return report;
            }
            finally
            {
                _isFlushing = false;
            }
        }

        private bool TryEnqueueOwned(string utcDay, string finalDigest, string submitJson, DateTime utcNow)
        {
            if (AccountSession.IsLocalAdmin)
            {
                return false;
            }

            string ownerId = ResolveRunOwnerPlayerId();
            if (string.IsNullOrWhiteSpace(ownerId))
            {
                return false;
            }

            DailySubmissionQueue targetQueue = _ownsScopedQueue &&
                !string.Equals(_queue.OwnerPlayerId, ownerId, StringComparison.Ordinal)
                ? new DailySubmissionQueue(ownerPlayerId: ownerId)
                : _queue;

            return targetQueue.Enqueue(utcDay, finalDigest, submitJson, utcNow, ownerId);
        }

        private string ResolveRunOwnerPlayerId()
        {
            if (!string.IsNullOrWhiteSpace(_activeRunOwnerPlayerId) &&
                !string.Equals(_activeRunOwnerPlayerId, AccountSession.LocalAdminPlayerId, StringComparison.Ordinal))
            {
                return _activeRunOwnerPlayerId;
            }

            if (!string.IsNullOrWhiteSpace(AccountSession.PlayerId) &&
                !string.Equals(AccountSession.PlayerId, AccountSession.LocalAdminPlayerId, StringComparison.Ordinal))
            {
                return AccountSession.PlayerId;
            }

            return string.Empty;
        }

        private void RebindScopedQueueIfNeeded()
        {
            if (!_ownsScopedQueue || AccountSession.IsLocalAdmin)
            {
                return;
            }

            string activeId = AccountStorageScope.ActivePlayerId;
            if (!string.Equals(_queue.OwnerPlayerId, activeId, StringComparison.Ordinal))
            {
                _queue = new DailySubmissionQueue(ownerPlayerId: activeId);
            }
        }

        private void HandleSessionChanged()
        {
            if (_disposed)
            {
                return;
            }

            RebindScopedQueueIfNeeded();
            if (!_autoFlushOnLogin || !AccountSession.IsCloudSyncEnabled || _api == null || _queue.Count == 0 || _isFlushing)
            {
                return;
            }

            _ = FlushOnLoginSafeAsync();
        }

        private async Task FlushOnLoginSafeAsync()
        {
            try
            {
                await FlushPendingAsync();
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[DailyRunSessionController] Auto-flush failed: " + ex.GetType().Name);
            }
        }

        private DateTime GetUtcNow()
        {
            DateTime now = _utcClock();
            return now.Kind == DateTimeKind.Utc ? now : now.ToUniversalTime();
        }
    }
}
