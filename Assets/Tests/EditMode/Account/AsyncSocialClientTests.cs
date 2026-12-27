using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LightSouls.Account;
using LightSouls.Account.Social;
using NUnit.Framework;

namespace LightSouls.Account.Tests
{
    public sealed class AsyncSocialClientTests
    {
        private string _tempDir;
        private string _cachePath;

        private sealed class FakeSocialApi : IProfileApi
        {
            public Func<int, DailyGhostUploadRequestDto, ApiResult<DailyGhostUploadResponseDto>> GhostUploadHandler;
            public Func<int, int, ApiResult<DailyGhostListResponseDto>> GhostListHandler;
            public Func<string, GravestoneUploadRequestDto, ApiResult<GravestoneUploadResponseDto>> GravestoneUploadHandler;
            public Func<string, int, ApiResult<GravestoneListResponseDto>> GravestoneListHandler;
            public int GhostUploadCalls;
            public int GhostGetCalls;
            public int GravestoneUploadCalls;
            public int GravestoneGetCalls;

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
                => Task.FromResult(ApiResult<PlayerProgressionDto>.Ok(200, new PlayerProgressionDto()));
            public Task<ApiResult<PlayerProgressionDto>> UpdateProgressionAsync(string accessToken, UpdatePlayerProgressionRequestDto progression)
                => Task.FromResult(ApiResult<PlayerProgressionDto>.Ok(200, new PlayerProgressionDto()));
            public Task<ApiResult<TelemetryBatchResponseDto>> PostTelemetryBatchAsync(string accessToken, TelemetryBatchRequestDto batch)
                => Task.FromResult(ApiResult<TelemetryBatchResponseDto>.Ok(200, new TelemetryBatchResponseDto()));

            public Task<ApiResult<DailyGhostUploadResponseDto>> UploadDailyGhostAsync(string accessToken, int seed, DailyGhostUploadRequestDto request)
            {
                GhostUploadCalls++;
                ApiResult<DailyGhostUploadResponseDto> res = GhostUploadHandler != null
                    ? GhostUploadHandler(seed, request)
                    : ApiResult<DailyGhostUploadResponseDto>.Ok(200, new DailyGhostUploadResponseDto { accepted = true, keptInTop = true, rank = 1, seed = seed, totalForSeed = 1 });
                return Task.FromResult(res);
            }

            public Task<ApiResult<DailyGhostListResponseDto>> GetDailyGhostsAsync(int seed, int limit = 5)
            {
                GhostGetCalls++;
                ApiResult<DailyGhostListResponseDto> res = GhostListHandler != null
                    ? GhostListHandler(seed, limit)
                    : ApiResult<DailyGhostListResponseDto>.Ok(200, new DailyGhostListResponseDto { seed = seed });
                return Task.FromResult(res);
            }

            public Task<ApiResult<GravestoneUploadResponseDto>> UploadGravestoneAsync(string accessToken, string dungeonId, GravestoneUploadRequestDto request)
            {
                GravestoneUploadCalls++;
                ApiResult<GravestoneUploadResponseDto> res = GravestoneUploadHandler != null
                    ? GravestoneUploadHandler(dungeonId, request)
                    : ApiResult<GravestoneUploadResponseDto>.Ok(200, new GravestoneUploadResponseDto { accepted = true });
                return Task.FromResult(res);
            }

            public Task<ApiResult<GravestoneListResponseDto>> GetDungeonGravestonesAsync(string dungeonId, int limit = 3)
            {
                GravestoneGetCalls++;
                ApiResult<GravestoneListResponseDto> res = GravestoneListHandler != null
                    ? GravestoneListHandler(dungeonId, limit)
                    : ApiResult<GravestoneListResponseDto>.Ok(200, new GravestoneListResponseDto { dungeonId = dungeonId });
                return Task.FromResult(res);
            }
        }

        [SetUp]
        public void SetUp()
        {
            AccountSession.Clear();
            _tempDir = Path.Combine(Path.GetTempPath(), "LightSoulsSocialTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _cachePath = Path.Combine(_tempDir, "async_social_cache.json");
        }

        [TearDown]
        public void TearDown()
        {
            AccountSession.Clear();
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }

        [Test]
        public async Task DailyGhost_OfflineFallback_RejectsOversize_AndCapsTop5Cache()
        {
            var api = new FakeSocialApi();
            var client = new AsyncSocialClient(api, _cachePath);

            // Logged out -> accepted locally, 0 online calls.
            for (int i = 0; i < 7; i++)
            {
                var up = await client.UploadDailyGhostAsync(202610, 100 + i * 50, 50000 - i * 1000, "TFNFQwEAAAAAAAAA");
                Assert.IsTrue(up.AcceptedLocal);
                Assert.IsFalse(up.SyncedOnline);
            }
            Assert.AreEqual(0, api.GhostUploadCalls);

            // Oversize payload (>16 KB) rejected.
            var tooBig = await client.UploadDailyGhostAsync(202610, 999, 1000, new string('A', 17000));
            Assert.IsFalse(tooBig.AcceptedLocal);
            Assert.AreEqual("GHOST_PAYLOAD_TOO_LARGE", tooBig.ErrorCode);

            // Reload from disk and fetch when cloud fails -> serves top 5 from cache.
            api.GhostListHandler = (s, lim) => ApiResult<DailyGhostListResponseDto>.Fail(0, "NETWORK_UNAVAILABLE", "offline", true);
            var reloaded = new AsyncSocialClient(api, _cachePath);
            var fetch = await reloaded.GetDailyGhostsAsync(202610, 5);
            Assert.IsTrue(fetch.FromCache);
            Assert.IsFalse(fetch.SyncedOnline);
            Assert.AreEqual(5, fetch.Ghosts.Count);
            Assert.AreEqual(400, fetch.Ghosts[0].score);
        }

        [Test]
        public async Task DailyGhost_AndGravestones_SyncOnlineAndCache()
        {
            AccountSession.SetSessionForTesting("p1", "soul", "Soul", "tok", DateTime.UtcNow.AddMinutes(30));
            var api = new FakeSocialApi
            {
                GravestoneListHandler = (id, lim) => ApiResult<GravestoneListResponseDto>.Ok(200, new GravestoneListResponseDto
                {
                    dungeonId = id,
                    totalReturned = 2,
                    gravestones = new List<GravestoneEntryDto>
                    {
                        new GravestoneEntryDto { gravestoneId = "g1", dungeonId = id, epitaphCode = "last_stand", causeCode = "boss_strike", dominantGlyph = "flame" },
                        new GravestoneEntryDto { gravestoneId = "g2", dungeonId = id, epitaphCode = "ink_spent", causeCode = "enemy_swarm", dominantGlyph = "slash" }
                    }
                })
            };
            var client = new AsyncSocialClient(api, _cachePath);

            var ghostUp = await client.UploadDailyGhostAsync(777, 1500, 42000, "TFNFQwEAAAAAAAAA");
            Assert.IsTrue(ghostUp.AcceptedLocal);
            Assert.IsTrue(ghostUp.SyncedOnline);
            Assert.AreEqual(1, ghostUp.Rank);

            var graveUp = await client.UploadGravestoneAsync("crypt", new GravestoneUploadRequestDto
            {
                epitaphCode = "guardian_fall",
                causeCode = "boss_strike",
                floorDepth = 3,
                roomIndex = 2,
                dominantGlyph = "lightning"
            });
            Assert.IsTrue(graveUp.AcceptedLocal);
            Assert.IsTrue(graveUp.SyncedOnline);

            var graveFetch = await client.GetDungeonGravestonesAsync("crypt", 3);
            Assert.IsTrue(graveFetch.SyncedOnline);
            Assert.IsFalse(graveFetch.FromCache);
            Assert.AreEqual(2, graveFetch.Gravestones.Count);
            Assert.IsFalse(File.Exists(_cachePath + ".tmp"));
        }
    }
}
