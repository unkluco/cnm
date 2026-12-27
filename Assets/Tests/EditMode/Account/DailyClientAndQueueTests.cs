using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LightSouls.Account;
using NUnit.Framework;

namespace LightSouls.Account.Tests
{
    public class DailyClientAndQueueTests
    {
        private string tempDir;
        private string queuePath;

        private sealed class FakeDailyApi : IProfileApi
        {
            public Func<string, string, ApiResult<DailySubmitResponseDto>> SubmitHandler;
            public Func<string, int, ApiResult<DailyLeaderboardResponseDto>> LeaderboardHandler;
            public int SubmitCalls;
            public int LeaderboardCalls;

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
                ApiResult<DailySubmitResponseDto> result = SubmitHandler != null
                    ? SubmitHandler(accessToken, rawReplayJson)
                    : ApiResult<DailySubmitResponseDto>.Ok(200, new DailySubmitResponseDto { accepted = true });
                return Task.FromResult(result);
            }

            public Task<ApiResult<DailyLeaderboardResponseDto>> GetDailyLeaderboardAsync(string utcDay = null, int limit = 20)
            {
                LeaderboardCalls++;
                ApiResult<DailyLeaderboardResponseDto> result = LeaderboardHandler != null
                    ? LeaderboardHandler(utcDay, limit)
                    : ApiResult<DailyLeaderboardResponseDto>.Ok(200, new DailyLeaderboardResponseDto { utcDay = utcDay ?? "2026-12-20" });
                return Task.FromResult(result);
            }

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
            AccountSession.SetSessionForTesting("p1", "hero", "Hero", "token", DateTime.UtcNow.AddHours(1));
            tempDir = Path.Combine(Path.GetTempPath(), "LightSoulsDailyTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            queuePath = Path.Combine(tempDir, "daily_queue.json");
        }

        [TearDown]
        public void TearDown()
        {
            AccountSession.Clear();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }

        [Test]
        public void Enqueue_PersistsAtomically_AndReloadsRoundTrip()
        {
            var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var queue = new DailySubmissionQueue(queuePath);

            Assert.IsTrue(queue.Enqueue("2026-12-20", "digest-a", "{\"score\":100}", now));
            Assert.AreEqual(1, queue.Count);
            Assert.IsTrue(File.Exists(queuePath));
            Assert.IsFalse(File.Exists(queuePath + ".tmp"));

            var reloaded = new DailySubmissionQueue(queuePath);
            Assert.AreEqual(1, reloaded.Count);
            Assert.AreEqual("digest-a", reloaded.Items[0].finalDigest);
            Assert.AreEqual("{\"score\":100}", reloaded.Items[0].rawReplayJson);
        }

        [Test]
        public void Enqueue_DeduplicatesByFinalDigest()
        {
            var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var queue = new DailySubmissionQueue(queuePath);

            Assert.IsTrue(queue.Enqueue("2026-12-20", "digest-dup", "{\"score\":10}", now));
            Assert.IsFalse(queue.Enqueue("2026-12-20", "digest-dup", "{\"score\":20}", now));
            Assert.AreEqual(1, queue.Count);
            Assert.AreEqual("{\"score\":10}", queue.Items[0].rawReplayJson);
        }

        [Test]
        public void Enqueue_EvictsOldest_WhenExceedingMaxItems()
        {
            var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var queue = new DailySubmissionQueue(queuePath);

            for (int i = 0; i < DailySubmissionQueue.MaxItems + 3; i++)
            {
                Assert.IsTrue(queue.Enqueue("2026-12-20", $"digest-{i}", $"{{\"i\":{i}}}", now.AddSeconds(i)));
            }

            Assert.AreEqual(DailySubmissionQueue.MaxItems, queue.Count);
            Assert.AreEqual("digest-3", queue.Items[0].finalDigest);
            Assert.AreEqual($"digest-{DailySubmissionQueue.MaxItems + 2}", queue.Items[queue.Count - 1].finalDigest);
        }

        [Test]
        public void Enqueue_RejectsOversizedPayload_AndEmptyFields()
        {
            var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var queue = new DailySubmissionQueue(queuePath);

            string tooLarge = new string('x', DailySubmissionQueue.MaxItemBytes + 1);
            Assert.IsFalse(queue.Enqueue("2026-12-20", "digest-big", tooLarge, now));
            Assert.IsFalse(queue.Enqueue("", "digest-1", "{}", now));
            Assert.IsFalse(queue.Enqueue("2026-12-20", "", "{}", now));
            Assert.IsFalse(queue.Enqueue("2026-12-20", "digest-1", "   ", now));
            Assert.AreEqual(0, queue.Count);
        }

        [Test]
        public void Constructor_RecoversEmptyQueue_OnCorruptJson()
        {
            File.WriteAllText(queuePath, "{not-valid-json!!");
            var queue = new DailySubmissionQueue(queuePath);
            Assert.AreEqual(0, queue.Count);
        }

        [Test]
        public async Task FlushPendingAsync_ServerError_SchedulesExponentialBackoff()
        {
            var t0 = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var queue = new DailySubmissionQueue(queuePath);
            queue.Enqueue("2026-12-20", "digest-503", "{\"id\":1}", t0);

            var api = new FakeDailyApi
            {
                SubmitHandler = (_, __) => ApiResult<DailySubmitResponseDto>.Fail(503, "SERVICE_UNAVAILABLE", "Busy", true)
            };

            DailyQueueFlushReport first = await queue.FlushPendingAsync(api, "token", t0);
            Assert.AreEqual(1, first.Attempted);
            Assert.AreEqual(1, first.Deferred);
            Assert.AreEqual(1, first.Remaining);
            Assert.AreEqual(1, queue.Items[0].attempts);
            Assert.AreEqual(t0.AddSeconds(2).Ticks, queue.Items[0].nextAttemptUtcTicks);

            // Before backoff elapses: skipped.
            DailyQueueFlushReport skipped = await queue.FlushPendingAsync(api, "token", t0.AddSeconds(1));
            Assert.AreEqual(0, skipped.Attempted);
            Assert.AreEqual(1, api.SubmitCalls);

            // After backoff elapses: retried with doubled delay (4s).
            DailyQueueFlushReport second = await queue.FlushPendingAsync(api, "token", t0.AddSeconds(2));
            Assert.AreEqual(1, second.Attempted);
            Assert.AreEqual(2, api.SubmitCalls);
            Assert.AreEqual(2, queue.Items[0].attempts);
            Assert.AreEqual(t0.AddSeconds(6).Ticks, queue.Items[0].nextAttemptUtcTicks);
        }

        [Test]
        public async Task FlushPendingAsync_Unauthorized_KeepsItemPausedWithoutDropping()
        {
            var t0 = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var queue = new DailySubmissionQueue(queuePath);
            queue.Enqueue("2026-12-20", "digest-auth", "{\"id\":1}", t0);

            var api = new FakeDailyApi
            {
                SubmitHandler = (_, __) => ApiResult<DailySubmitResponseDto>.Fail(401, "TOKEN_EXPIRED", "Expired", false)
            };

            DailyQueueFlushReport report = await queue.FlushPendingAsync(api, "expired-token", t0);
            Assert.IsTrue(report.PausedForAuth);
            Assert.AreEqual(1, report.Remaining);
            Assert.AreEqual(0, report.Dropped);
            Assert.AreEqual(0, queue.Items[0].attempts);
        }

        [Test]
        public async Task FlushPendingAsync_PermanentClientErrors_DropCleanly()
        {
            var t0 = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var queue = new DailySubmissionQueue(queuePath);
            queue.Enqueue("2026-12-20", "digest-409", "{\"id\":409}", t0);
            queue.Enqueue("2026-12-20", "digest-422", "{\"id\":422}", t0);

            var api = new FakeDailyApi
            {
                SubmitHandler = (_, body) => body.Contains("409")
                    ? ApiResult<DailySubmitResponseDto>.Fail(409, "DAILY_DIGEST_CONFLICT", "Conflict", false)
                    : ApiResult<DailySubmitResponseDto>.Fail(422, "INVALID_REPLAY_SCHEMA", "Invalid", false)
            };

            DailyQueueFlushReport report = await queue.FlushPendingAsync(api, "token", t0);
            Assert.AreEqual(2, report.Dropped);
            Assert.AreEqual(0, report.Remaining);
            Assert.AreEqual(0, new DailySubmissionQueue(queuePath).Count);
        }

        [Test]
        public async Task FlushPendingAsync_AcceptedAndDuplicate_DequeueCleanly()
        {
            var t0 = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var queue = new DailySubmissionQueue(queuePath);
            queue.Enqueue("2026-12-20", "digest-ok", "{\"id\":\"ok\"}", t0);
            queue.Enqueue("2026-12-20", "digest-dup", "{\"id\":\"dup\"}", t0);

            var api = new FakeDailyApi
            {
                SubmitHandler = (_, body) => ApiResult<DailySubmitResponseDto>.Ok(200, new DailySubmitResponseDto
                {
                    accepted = true,
                    duplicate = body.Contains("dup"),
                    finalDigest = body.Contains("dup") ? "digest-dup" : "digest-ok"
                })
            };

            DailyQueueFlushReport report = await queue.FlushPendingAsync(api, "token", t0);
            Assert.AreEqual(2, report.Submitted);
            Assert.AreEqual(0, report.Dropped);
            Assert.AreEqual(0, report.Remaining);
            Assert.AreEqual(0, queue.Count);
        }

        [Test]
        public void DailyLeaderboardPanel_FormattingHelpers_ReturnExpectedText()
        {
            var empty = DailyLeaderboardPanel.FormatRows(new DailyLeaderboardResponseDto(), "p1");
            Assert.AreEqual("Chưa có dữ liệu xếp hạng.", empty);

            var data = new DailyLeaderboardResponseDto
            {
                utcDay = "2026-12-20",
                entries = new List<DailyLeaderboardEntryDto>
                {
                    new DailyLeaderboardEntryDto { rank = 1, playerId = "p1", displayName = "An", bestScore = 500, bestTicks = 120 },
                    new DailyLeaderboardEntryDto { rank = 2, playerId = "p2", displayName = "Binh", bestScore = 400, bestTicks = 150 }
                }
            };

            string formatted = DailyLeaderboardPanel.FormatRows(data, "p2");
            StringAssert.Contains("#1 An — 500 (120)", formatted);
            StringAssert.Contains("#2 Binh — 400 (150)", formatted);
            StringAssert.Contains("► #2 Binh", formatted);
            StringAssert.DoesNotContain("► #1 An", formatted);

            Assert.AreEqual("Đang đồng bộ...", DailyLeaderboardPanel.FormatSyncStatus(2, true, null));
            Assert.AreEqual("Chờ mạng (3 lượt)", DailyLeaderboardPanel.FormatSyncStatus(3, false, null));
            Assert.AreEqual("Đã cập nhật", DailyLeaderboardPanel.FormatSyncStatus(0, false, null));
            Assert.AreEqual("Mất kết nối", DailyLeaderboardPanel.FormatSyncStatus(1, false, "Mất kết nối"));
        }

        [Test]
        public void Enqueue_RejectsEmptyOwnerAndLocalAdmin()
        {
            var now = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            var queue = new DailySubmissionQueue(queuePath);

            AccountSession.Clear();
            Assert.IsFalse(queue.Enqueue("2026-12-20", "digest-guest", "{\"id\":1}", now));

            AccountSession.SetLocalAdminSession();
            Assert.IsFalse(queue.Enqueue("2026-12-20", "digest-admin", "{\"id\":2}", now));
            Assert.AreEqual(0, queue.Count);
        }

        [Test]
        public async Task FlushPendingAsync_SkipsWrongOwnerAndLegacyEmptyOwnerWithoutDeleting()
        {
            var t0 = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);
            // Seed file with a legacy entry lacking ownerPlayerId plus a valid p1 entry.
            string seededJson = "{\"version\":1,\"ownerPlayerId\":\"\",\"items\":[" +
                                "{\"ownerPlayerId\":\"\",\"utcDay\":\"2026-12-20\",\"finalDigest\":\"digest-legacy\",\"rawReplayJson\":\"{\\\"id\\\":\\\"legacy\\\"}\",\"attempts\":0,\"enqueuedUtcTicks\":" + t0.Ticks + ",\"nextAttemptUtcTicks\":" + t0.Ticks + "}," +
                                "{\"ownerPlayerId\":\"p1\",\"utcDay\":\"2026-12-20\",\"finalDigest\":\"digest-p1\",\"rawReplayJson\":\"{\\\"id\\\":\\\"p1\\\"}\",\"attempts\":0,\"enqueuedUtcTicks\":" + t0.Ticks + ",\"nextAttemptUtcTicks\":" + t0.Ticks + "}" +
                                "]}";
            File.WriteAllText(queuePath, seededJson);

            var queue = new DailySubmissionQueue(queuePath);
            Assert.AreEqual(2, queue.Count);

            var api = new FakeDailyApi();

            // p2 must skip both without submitting or deleting.
            DailyQueueFlushReport p2Report = await queue.FlushPendingAsync(api, "tok-p2", t0, "p2");
            Assert.AreEqual(0, api.SubmitCalls);
            Assert.AreEqual(0, p2Report.Submitted);
            Assert.AreEqual(2, p2Report.SkippedWrongOwner);
            Assert.AreEqual(2, p2Report.Remaining);
            Assert.AreEqual(2, queue.Count);

            // p1 submits only p1's entry; legacy empty-owner entry remains untouched and skipped.
            DailyQueueFlushReport p1Report = await queue.FlushPendingAsync(api, "tok-p1", t0, "p1");
            Assert.AreEqual(1, api.SubmitCalls);
            Assert.AreEqual(1, p1Report.Submitted);
            Assert.AreEqual(1, p1Report.SkippedWrongOwner);
            Assert.AreEqual(1, p1Report.Remaining);
            Assert.AreEqual("digest-legacy", queue.Items[0].finalDigest);
        }

        [Test]
        public void DailyLeaderboardPanel_SanitizesRichTextDisplayName()
        {
            var data = new DailyLeaderboardResponseDto
            {
                utcDay = "2026-12-20",
                experimental = true,
                entries = new List<DailyLeaderboardEntryDto>
                {
                    new DailyLeaderboardEntryDto { rank = 1, playerId = "p1", displayName = "<color=red>Evil</color>\r\nName", bestScore = 100, bestTicks = 50 }
                }
            };

            string formatted = DailyLeaderboardPanel.FormatRows(data, "p2");
            StringAssert.DoesNotContain("<", formatted);
            StringAssert.DoesNotContain(">", formatted);
            StringAssert.DoesNotContain("\n", formatted);
            StringAssert.DoesNotContain("\r", formatted);
            StringAssert.Contains("#1 color=redEvil/colorName — 100 (50)", formatted);
        }
    }
}
