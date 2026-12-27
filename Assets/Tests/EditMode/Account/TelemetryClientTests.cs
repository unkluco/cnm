using System;
using System.IO;
using System.Threading.Tasks;
using LightSouls.Account;
using LightSouls.Account.Telemetry;
using NUnit.Framework;
using UnityEngine;

namespace LightSouls.Account.Tests
{
    public sealed class TelemetryClientTests
    {
        private string _tempDir;
        private string _queuePath;

        private sealed class FakeTelemetryApi : IProfileApi
        {
            public Func<TelemetryBatchRequestDto, ApiResult<TelemetryBatchResponseDto>> TelemetryHandler;
            public int TelemetryCalls;
            public int LastBatchSize;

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
                => Task.FromResult(ApiResult<DailySubmitResponseDto>.Fail(400, "UNUSED", "Unused"));
            public Task<ApiResult<DailyLeaderboardResponseDto>> GetDailyLeaderboardAsync(string utcDay = null, int limit = 20)
                => Task.FromResult(ApiResult<DailyLeaderboardResponseDto>.Fail(400, "UNUSED", "Unused"));
            public Task<ApiResult<PlayerProgressionDto>> GetProgressionAsync(string accessToken)
                => Task.FromResult(ApiResult<PlayerProgressionDto>.Fail(400, "UNUSED", "Unused"));
            public Task<ApiResult<PlayerProgressionDto>> UpdateProgressionAsync(string accessToken, UpdatePlayerProgressionRequestDto progression)
                => Task.FromResult(ApiResult<PlayerProgressionDto>.Fail(400, "UNUSED", "Unused"));

            public Task<ApiResult<TelemetryBatchResponseDto>> PostTelemetryBatchAsync(string accessToken, TelemetryBatchRequestDto batch)
            {
                TelemetryCalls++;
                LastBatchSize = batch != null && batch.events != null ? batch.events.Count : 0;
                ApiResult<TelemetryBatchResponseDto> res = TelemetryHandler != null
                    ? TelemetryHandler(batch)
                    : ApiResult<TelemetryBatchResponseDto>.Ok(200, new TelemetryBatchResponseDto { accepted = LastBatchSize });
                return Task.FromResult(res);
            }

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
            _tempDir = Path.Combine(Path.GetTempPath(), "LightSoulsTelemetryTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _queuePath = Path.Combine(_tempDir, "telemetry_queue.json");
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }

        [Test]
        public void CrashBreadcrumbBuffer_EnforcesRingCap_TruncatesStack_AndRedactsPii()
        {
            using var buffer = new CrashBreadcrumbBuffer(32);

            for (int i = 0; i < 40; i++)
            {
                string longStack = new string('s', 800);
                string msg = $"Error #{i} user=alice@example.com Bearer secretTok123 password=MySecret!1 eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.sig123";
                buffer.RecordManual(msg, longStack, LogType.Error);
            }

            // Ignored non-error log.
            buffer.RecordManual("harmless info", "", LogType.Log);

            Assert.AreEqual(32, buffer.Count);
            CrashBreadcrumb[] items = buffer.Snapshot();
            Assert.AreEqual(32, items.Length);
            StringAssert.Contains("Error #8", items[0].Message);
            StringAssert.Contains("Error #39", items[31].Message);
            Assert.LessOrEqual(items[31].StackTrace.Length, CrashBreadcrumbBuffer.MaxStackLength);

            StringAssert.DoesNotContain("alice@example.com", items[31].Message);
            StringAssert.DoesNotContain("secretTok123", items[31].Message);
            StringAssert.DoesNotContain("MySecret!1", items[31].Message);
            StringAssert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", items[31].Message);
            StringAssert.Contains("[REDACTED]", items[31].Message);
        }

        [Test]
        public async Task GameplayTelemetryClient_EnforcesAllowlist_CapsQueue_Persists_AndBatches()
        {
            var client = new GameplayTelemetryClient(_queuePath, "sess-123");

            Assert.IsFalse(client.TrackEvent("forbidden_custom_event", "ok", 1f, "bad"));
            Assert.AreEqual(0, client.PendingCount);

            for (int i = 0; i < GameplayTelemetryClient.MaxQueue + 5; i++)
            {
                Assert.IsTrue(client.TrackEvent(TelemetryEventTypes.RuneCast, "Accepted", 12.5f, $"cast-{i} email=bob@test.com"));
            }

            Assert.AreEqual(GameplayTelemetryClient.MaxQueue, client.PendingCount);
            StringAssert.DoesNotContain("bob@test.com", client.PendingEvents[0].detail);

            var reloaded = new GameplayTelemetryClient(_queuePath, "sess-123");
            Assert.AreEqual(GameplayTelemetryClient.MaxQueue, reloaded.PendingCount);

            var api = new FakeTelemetryApi();
            TelemetryFlushReport firstFlush = await reloaded.FlushAsync(api);
            Assert.AreEqual(GameplayTelemetryClient.MaxBatchSize, firstFlush.Sent);
            Assert.AreEqual(GameplayTelemetryClient.MaxBatchSize, api.LastBatchSize);
            Assert.AreEqual(50, reloaded.PendingCount);

            // Retryable 503 preserves remaining queue.
            api.TelemetryHandler = _ => ApiResult<TelemetryBatchResponseDto>.Fail(503, "BUSY", "Retry later", true);
            TelemetryFlushReport retryReport = await reloaded.FlushAsync(api);
            Assert.AreEqual(0, retryReport.Sent);
            Assert.AreEqual(0, retryReport.Dropped);
            Assert.AreEqual(50, reloaded.PendingCount);

            // Permanent 422 drops invalid batch cleanly.
            api.TelemetryHandler = _ => ApiResult<TelemetryBatchResponseDto>.Fail(422, "INVALID", "Bad payload", false);
            TelemetryFlushReport dropReport = await reloaded.FlushAsync(api);
            Assert.AreEqual(50, dropReport.Dropped);
            Assert.AreEqual(0, reloaded.PendingCount);
        }
    }
}
