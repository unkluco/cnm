using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using LightSouls.Account;
using LightSouls.Game;
using LightSouls.Game.Replay;
using NUnit.Framework;

namespace LightSouls.Replay.Tests
{
    public sealed class DailySessionControllerTests
    {
        private string _tempDir;
        private string _queuePath;
        private DailyRunSessionController _controller;

        private sealed class FakeProfileApi : IProfileApi
        {
            public Func<string, string, ApiResult<DailySubmitResponseDto>> SubmitHandler;
            public int SubmitCalls;
            public string LastToken;
            public string LastBody;

            public Task<ApiResult<RegisterResponseDto>> RegisterAsync(string username, string password, string displayName)
                => Task.FromResult(ApiResult<RegisterResponseDto>.Fail(400, "UNUSED", "Unused"));

            public Task<ApiResult<LoginResponseDto>> LoginAsync(string username, string password)
                => Task.FromResult(ApiResult<LoginResponseDto>.Fail(400, "UNUSED", "Unused"));

            public Task<ApiResult<PlayerProfileDto>> GetProfileAsync(string accessToken)
                => Task.FromResult(ApiResult<PlayerProfileDto>.Fail(400, "UNUSED", "Unused"));

            public Task<ApiResult<PlayerProfileDto>> UpdateStatsAsync(string accessToken, UpdateStatsRequestDto stats)
                => Task.FromResult(ApiResult<PlayerProfileDto>.Fail(400, "UNUSED", "Unused"));

            public Task<ApiResult<PlayerSaveDto>> GetSaveAsync(string accessToken)
                => Task.FromResult(ApiResult<PlayerSaveDto>.Fail(400, "UNUSED", "Unused"));

            public Task<ApiResult<PlayerSaveDto>> UpdateSaveAsync(string accessToken, UpdatePlayerSaveRequestDto save)
                => Task.FromResult(ApiResult<PlayerSaveDto>.Fail(400, "UNUSED", "Unused"));

            public Task<ApiResult<DailySubmitResponseDto>> SubmitDailyReplayAsync(string accessToken, string rawReplayJson)
            {
                SubmitCalls++;
                LastToken = accessToken;
                LastBody = rawReplayJson;
                ApiResult<DailySubmitResponseDto> result = SubmitHandler != null
                    ? SubmitHandler(accessToken, rawReplayJson)
                    : ApiResult<DailySubmitResponseDto>.Ok(200, new DailySubmitResponseDto { accepted = true, rank = 1, bestScore = 300 });
                return Task.FromResult(result);
            }

            public Task<ApiResult<DailyLeaderboardResponseDto>> GetDailyLeaderboardAsync(string utcDay = null, int limit = 20)
                => Task.FromResult(ApiResult<DailyLeaderboardResponseDto>.Ok(200, new DailyLeaderboardResponseDto { utcDay = utcDay ?? "2026-12-20" }));

            public Task<ApiResult<PlayerProgressionDto>> GetProgressionAsync(string accessToken)
                => Task.FromResult(ApiResult<PlayerProgressionDto>.Ok(200, new PlayerProgressionDto()));

            public Task<ApiResult<PlayerProgressionDto>> UpdateProgressionAsync(string accessToken, UpdatePlayerProgressionRequestDto progression)
                => Task.FromResult(ApiResult<PlayerProgressionDto>.Ok(200, new PlayerProgressionDto()));

            public Task<ApiResult<TelemetryBatchResponseDto>> PostTelemetryBatchAsync(string accessToken, TelemetryBatchRequestDto batch)
                => Task.FromResult(ApiResult<TelemetryBatchResponseDto>.Ok(200, new TelemetryBatchResponseDto()));

            public Task<ApiResult<DailyGhostUploadResponseDto>> UploadDailyGhostAsync(string accessToken, int seed, DailyGhostUploadRequestDto request)
                => Task.FromResult(ApiResult<DailyGhostUploadResponseDto>.Ok(200, new DailyGhostUploadResponseDto { accepted = true, seed = seed }));

            public Task<ApiResult<DailyGhostListResponseDto>> GetDailyGhostsAsync(int seed, int limit = 5)
                => Task.FromResult(ApiResult<DailyGhostListResponseDto>.Ok(200, new DailyGhostListResponseDto { seed = seed }));

            public Task<ApiResult<GravestoneUploadResponseDto>> UploadGravestoneAsync(string accessToken, string dungeonId, GravestoneUploadRequestDto request)
                => Task.FromResult(ApiResult<GravestoneUploadResponseDto>.Ok(200, new GravestoneUploadResponseDto { accepted = true }));

            public Task<ApiResult<GravestoneListResponseDto>> GetDungeonGravestonesAsync(string dungeonId, int limit = 3)
                => Task.FromResult(ApiResult<GravestoneListResponseDto>.Ok(200, new GravestoneListResponseDto { dungeonId = dungeonId ?? string.Empty }));
        }

        [SetUp]
        public void SetUp()
        {
            AccountSession.Clear();
            _tempDir = Path.Combine(Path.GetTempPath(), "LightSoulsDailySessionTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _queuePath = Path.Combine(_tempDir, "daily_queue.json");
        }

        [TearDown]
        public void TearDown()
        {
            if (_controller != null)
            {
                _controller.Dispose();
                _controller = null;
            }
            AccountSession.Clear();
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }

        private void RecordSampleRun(DailyRunSessionController controller)
        {
            Assert.IsTrue(controller.StartDailyRun("1.0.0", 2, _ => true));
            Assert.IsTrue(controller.RecordRoomEntered(5, 0));
            Assert.IsTrue(controller.RecordRuneCast(8, 0));
            Assert.IsTrue(controller.RecordEnemyDefeated(12, 1));
            Assert.IsTrue(controller.RecordRoomCleared(15, 0, 90, 300, 17));
        }

        [Test]
        public async Task OnlineCompletion_SubmitsImmediatelyWithoutEnqueuing()
        {
            var fixedUtc = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var api = new FakeProfileApi();
            var queue = new DailySubmissionQueue(_queuePath);
            _controller = new DailyRunSessionController(api, queue, utcClock: () => fixedUtc);

            AccountSession.SetSessionForTesting("p1", "hero", "Hero", "valid-token", DateTime.UtcNow.AddHours(1));
            RecordSampleRun(_controller);

            DailyRunCompletionResult result = await _controller.CompleteAndSubmitAsync(20, true);
            Assert.IsTrue(result.Completed);
            Assert.IsTrue(result.Submitted);
            Assert.IsFalse(result.QueuedOffline);
            Assert.AreEqual(1, api.SubmitCalls);
            Assert.AreEqual("valid-token", api.LastToken);
            Assert.AreEqual(0, queue.Count);
            Assert.AreEqual(12, _controller.LastHashPrefix.Length);
        }

        [Test]
        public async Task OfflineCompletion_EnqueuesAndAutoFlushesOnLogin()
        {
            var fixedUtc = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var api = new FakeProfileApi();
            var queue = new DailySubmissionQueue(_queuePath);
            _controller = new DailyRunSessionController(api, queue, utcClock: () => fixedUtc, autoFlushOnLogin: true);

            // Model authenticated p1 whose token expired offline during the run.
            AccountSession.SetSessionForTesting("p1", "hero", "Hero", "expired-token", DateTime.UtcNow.AddMinutes(-5));
            RecordSampleRun(_controller);
            DailyRunCompletionResult result = await _controller.CompleteAndSubmitAsync(20, true);

            Assert.IsTrue(result.Completed);
            Assert.IsFalse(result.Submitted);
            Assert.IsTrue(result.QueuedOffline);
            Assert.AreEqual(0, api.SubmitCalls);
            Assert.AreEqual(1, queue.Count);
            Assert.AreEqual("p1", queue.Items[0].ownerPlayerId);

            AccountSession.SetSessionForTesting("p1", "hero", "Hero", "relogin-token", DateTime.UtcNow.AddHours(1));

            int waitedMs = 0;
            while (queue.Count > 0 && waitedMs < 2000)
            {
                await Task.Delay(25);
                waitedMs += 25;
            }

            Assert.AreEqual(1, api.SubmitCalls);
            Assert.AreEqual("relogin-token", api.LastToken);
            Assert.AreEqual(0, queue.Count);
        }

        [Test]
        public async Task CrossAccountIsolation_P1QueuedItemNotSubmittedByP2_FlushesWhenP1Returns()
        {
            var fixedUtc = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var api = new FakeProfileApi();
            var queue = new DailySubmissionQueue(_queuePath);
            _controller = new DailyRunSessionController(api, queue, utcClock: () => fixedUtc, autoFlushOnLogin: true);

            AccountSession.SetSessionForTesting("p1", "hero1", "Hero 1", "expired-tok", DateTime.UtcNow.AddMinutes(-5));
            RecordSampleRun(_controller);
            DailyRunCompletionResult completion = await _controller.CompleteAndSubmitAsync(20, true);
            Assert.IsTrue(completion.QueuedOffline);
            Assert.AreEqual(1, queue.Count);
            Assert.AreEqual("p1", queue.Items[0].ownerPlayerId);

            // p2 logs in: must NOT submit or delete p1's queued run.
            AccountSession.SetSessionForTesting("p2", "hero2", "Hero 2", "p2-tok", DateTime.UtcNow.AddHours(1));
            DailyQueueFlushReport p2Report = await _controller.FlushPendingAsync();
            Assert.AreEqual(0, api.SubmitCalls);
            Assert.AreEqual(0, p2Report.Submitted);
            Assert.AreEqual(1, p2Report.SkippedWrongOwner);
            Assert.AreEqual(1, queue.Count);

            // p1 logs back in: auto-flushes p1's run.
            AccountSession.SetSessionForTesting("p1", "hero1", "Hero 1", "p1-relogin-tok", DateTime.UtcNow.AddHours(1));
            int waitedMs = 0;
            while (queue.Count > 0 && waitedMs < 2000)
            {
                await Task.Delay(25);
                waitedMs += 25;
            }

            Assert.AreEqual(1, api.SubmitCalls);
            Assert.AreEqual("p1-relogin-tok", api.LastToken);
            Assert.AreEqual(0, queue.Count);
        }

        [Test]
        public async Task LocalAdminRun_NeverEnqueues()
        {
            var fixedUtc = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var api = new FakeProfileApi();
            var queue = new DailySubmissionQueue(_queuePath);
            _controller = new DailyRunSessionController(api, queue, utcClock: () => fixedUtc, autoFlushOnLogin: false);

            AccountSession.SetLocalAdminSession();
            RecordSampleRun(_controller);
            DailyRunCompletionResult result = await _controller.CompleteAndSubmitAsync(20, true);

            Assert.IsTrue(result.Completed);
            Assert.IsFalse(result.Submitted);
            Assert.IsFalse(result.QueuedOffline);
            Assert.AreEqual(0, api.SubmitCalls);
            Assert.AreEqual(0, queue.Count);
            Assert.AreEqual("LOCAL_ADMIN_SANDBOX", result.ErrorCode);
        }

        [Test]
        public async Task TransientServerError_EnqueuesOffline_AndSucceedsOnRetry()
        {
            DateTime now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            bool failNext = true;
            var api = new FakeProfileApi
            {
                SubmitHandler = (_, __) => failNext
                    ? ApiResult<DailySubmitResponseDto>.Fail(503, "SERVICE_UNAVAILABLE", "Retry later", true)
                    : ApiResult<DailySubmitResponseDto>.Ok(200, new DailySubmitResponseDto { accepted = true, rank = 2, bestScore = 300 })
            };
            var queue = new DailySubmissionQueue(_queuePath);
            _controller = new DailyRunSessionController(api, queue, utcClock: () => now, autoFlushOnLogin: false);

            AccountSession.SetSessionForTesting("p1", "hero", "Hero", "tok", DateTime.UtcNow.AddHours(1));
            RecordSampleRun(_controller);

            DailyRunCompletionResult result = await _controller.CompleteAndSubmitAsync(20, true);
            Assert.IsTrue(result.Completed);
            Assert.IsFalse(result.Submitted);
            Assert.IsTrue(result.QueuedOffline);
            Assert.AreEqual(1, queue.Count);

            failNext = false;
            DailyQueueFlushReport report = await _controller.FlushPendingAsync();
            Assert.AreEqual(1, report.Submitted);
            Assert.AreEqual(0, report.Remaining);
            Assert.AreEqual(0, queue.Count);
        }

        [Test]
        public async Task PermanentClientRejection_IsNotEnqueued()
        {
            var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var api = new FakeProfileApi
            {
                SubmitHandler = (_, __) => ApiResult<DailySubmitResponseDto>.Fail(422, "INVALID_REPLAY_SCHEMA", "Bad schema", false)
            };
            var queue = new DailySubmissionQueue(_queuePath);
            _controller = new DailyRunSessionController(api, queue, utcClock: () => now, autoFlushOnLogin: false);

            AccountSession.SetSessionForTesting("p1", "hero", "Hero", "tok", DateTime.UtcNow.AddHours(1));
            RecordSampleRun(_controller);

            DailyRunCompletionResult result = await _controller.CompleteAndSubmitAsync(20, true);
            Assert.IsTrue(result.Completed);
            Assert.IsFalse(result.Submitted);
            Assert.IsFalse(result.QueuedOffline);
            Assert.AreEqual(0, queue.Count);
            Assert.AreEqual("INVALID_REPLAY_SCHEMA", result.ErrorCode);
        }

        [Test]
        public void PitchTelemetryOverlay_FormatTelemetry_IncludesAllJudgeMetrics()
        {
            var sb = new StringBuilder(384);
            string text = PitchTelemetryOverlay.FormatTelemetry(
                sb,
                60.2f,
                16.6f,
                true,
                14.5f,
                "Accepted",
                true,
                true,
                2,
                3,
                5,
                "2026-12-20",
                1431930203,
                "abcdef012345",
                1);

            StringAssert.Contains("FPS: 60.2 (16.6 ms)", text);
            StringAssert.Contains("14.5 ms · Accepted", text);
            StringAssert.Contains("OOD: LSOO ON", text);
            StringAssert.Contains("tokens 2/3 · agents 5", text);
            StringAssert.Contains("Daily: 2026-12-20 · seed 1431930203", text);
            StringAssert.Contains("Hash: abcdef012345 · queue 1", text);
        }
    }
}
