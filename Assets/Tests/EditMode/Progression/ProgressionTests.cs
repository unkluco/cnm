using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LightSouls.Account;
using LightSouls.Combat.Runes;
using LightSouls.Game.Progression;
using NUnit.Framework;

namespace LightSouls.Progression.Tests
{
    public sealed class ProgressionTests
    {
        private string _tempDir;
        private string _storePath;

        private sealed class FakeProgressionApi : IProfileApi
        {
            public Func<string, ApiResult<PlayerProgressionDto>> GetHandler;
            public Func<string, UpdatePlayerProgressionRequestDto, ApiResult<PlayerProgressionDto>> PutHandler;
            public int GetCalls;
            public int PutCalls;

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
            {
                GetCalls++;
                return Task.FromResult(GetHandler != null ? GetHandler(accessToken) : ApiResult<PlayerProgressionDto>.Ok(200, new PlayerProgressionDto()));
            }

            public Task<ApiResult<PlayerProgressionDto>> UpdateProgressionAsync(string accessToken, UpdatePlayerProgressionRequestDto progression)
            {
                PutCalls++;
                return Task.FromResult(PutHandler != null ? PutHandler(accessToken, progression) : ApiResult<PlayerProgressionDto>.Ok(200, new PlayerProgressionDto()));
            }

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
            _tempDir = Path.Combine(Path.GetTempPath(), "LightSoulsProgressionTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            _storePath = Path.Combine(_tempDir, "player_progression.json");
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
        public void MasteryCurve_AndAllFiveAchievements_UnlockIdempotently()
        {
            Assert.AreEqual(0, PlayerProgressionState.ComputeMasteryLevel(0));
            Assert.AreEqual(1, PlayerProgressionState.ComputeMasteryLevel(1));
            Assert.AreEqual(2, PlayerProgressionState.ComputeMasteryLevel(5));
            Assert.AreEqual(3, PlayerProgressionState.ComputeMasteryLevel(15));
            Assert.AreEqual(4, PlayerProgressionState.ComputeMasteryLevel(35));
            Assert.AreEqual(5, PlayerProgressionState.ComputeMasteryLevel(75));

            var unlockedEvents = new List<string>();
            var tracker = new RuneMasteryTracker(_storePath);
            tracker.AchievementUnlocked += id => unlockedEvents.Add(id);

            for (int i = 0; i < 5; i++) tracker.RecordRuneCast(RuneGlyph.Diagonal);
            Assert.IsTrue(tracker.IsAchievementUnlocked(AchievementCatalog.DashDancerId));
            Assert.AreEqual(2, tracker.GetMasteryLevel(RuneGlyph.Diagonal));

            for (int i = 0; i < 5; i++) tracker.RecordRuneCast(RuneGlyph.Slash);
            Assert.IsTrue(tracker.IsAchievementUnlocked(AchievementCatalog.RuneApprenticeId));

            for (int i = 0; i < 5; i++) tracker.RecordRoomCleared();
            Assert.IsTrue(tracker.IsAchievementUnlocked(AchievementCatalog.DungeonConquerorId));

            tracker.RecordBossDefeated();
            Assert.IsTrue(tracker.IsAchievementUnlocked(AchievementCatalog.BossSlayerId));

            tracker.RecordDailyRunCompleted();
            Assert.IsTrue(tracker.IsAchievementUnlocked(AchievementCatalog.DailyWarriorId));

            Assert.AreEqual(5, unlockedEvents.Count);
            Assert.IsEmpty(tracker.RecordBossDefeated());
            Assert.AreEqual(5, unlockedEvents.Count);
        }

        [Test]
        public void Persistence_AtomicRoundTrip_AndCorruptFileRecovery()
        {
            var tracker = new RuneMasteryTracker(_storePath);
            tracker.RecordRuneCast(RuneGlyph.Flame);
            tracker.RecordRoomCleared();
            Assert.IsTrue(File.Exists(_storePath));
            Assert.IsFalse(File.Exists(_storePath + ".tmp"));

            var reloaded = new RuneMasteryTracker(_storePath);
            Assert.AreEqual(1, reloaded.GetCastCount(RuneGlyph.Flame));
            Assert.AreEqual(1, reloaded.State.roomsCleared);

            File.WriteAllText(_storePath, "{corrupt-json!!!");
            var recovered = new RuneMasteryTracker(_storePath);
            Assert.AreEqual(0, recovered.State.roomsCleared);
            Assert.AreEqual(0, recovered.GetCastCount(RuneGlyph.Flame));
        }

        [Test]
        public async Task CloudSync_ResolvesHttp409WithMonotonicMaxMergeAndRetry()
        {
            var tracker = new RuneMasteryTracker(_storePath, deviceId: "devA", ownerPlayerId: "p1");
            tracker.RecordRuneCast(RuneGlyph.Slash);
            tracker.RecordRuneCast(RuneGlyph.Slash);
            tracker.RecordRoomCleared();
            tracker.RecordRoomCleared();

            int getStep = 0;
            int putStep = 0;
            var api = new FakeProgressionApi
            {
                GetHandler = _ =>
                {
                    getStep++;
                    if (getStep == 1)
                    {
                        return ApiResult<PlayerProgressionDto>.Ok(200, new PlayerProgressionDto
                        {
                            playerId = "p1",
                            progressionVersion = 1,
                            roomsCleared = 1,
                            bossesDefeated = 1,
                            runeMastery = new List<RuneMasteryEntryDto>
                            {
                                new RuneMasteryEntryDto { glyphId = "ring", castCount = 4 }
                            },
                            unlockedAchievementIds = new List<string> { AchievementCatalog.BossSlayerId }
                        });
                    }
                    return ApiResult<PlayerProgressionDto>.Ok(200, new PlayerProgressionDto
                    {
                        playerId = "p1",
                        progressionVersion = 2,
                        roomsCleared = 5,
                        bossesDefeated = 1,
                        dailyRunsCompleted = 1,
                        runeMastery = new List<RuneMasteryEntryDto>
                        {
                            new RuneMasteryEntryDto { glyphId = "slash", castCount = 1 }
                        },
                        unlockedAchievementIds = new List<string> { AchievementCatalog.BossSlayerId, AchievementCatalog.DailyWarriorId }
                    });
                },
                PutHandler = (_, req) =>
                {
                    putStep++;
                    if (putStep == 1)
                    {
                        return ApiResult<PlayerProgressionDto>.Fail(409, "PROGRESSION_VERSION_CONFLICT", "Conflict", false);
                    }
                    Assert.AreEqual(2, req.progressionVersion);
                    // Legacy remote totals without deviceCounters lift into "_legacy"; G-Counter sums "_legacy" + "devA".
                    Assert.AreEqual(7, req.roomsCleared);
                    Assert.AreEqual(1, req.bossesDefeated);
                    Assert.AreEqual(1, req.dailyRunsCompleted);
                    return ApiResult<PlayerProgressionDto>.Ok(200, new PlayerProgressionDto
                    {
                        playerId = "p1",
                        progressionVersion = 3,
                        roomsCleared = req.roomsCleared,
                        bossesDefeated = req.bossesDefeated,
                        dailyRunsCompleted = req.dailyRunsCompleted,
                        runeMastery = req.runeMastery,
                        deviceCounters = req.deviceCounters,
                        unlockedAchievementIds = req.unlockedAchievementIds
                    });
                }
            };

            ProgressionSyncResult result = await ProgressionCloudSync.SyncAsync(tracker, api, "tok", "p1");
            Assert.IsTrue(result.Success);
            Assert.IsTrue(result.ResolvedConflict);
            Assert.AreEqual(3, result.ServerVersion);
            Assert.AreEqual(2, api.GetCalls);
            Assert.AreEqual(2, api.PutCalls);

            // G-Counter merge preserved devA(slash=2,rooms=2) + _legacy(slash=1,ring=4,rooms=5,boss=1,daily=1).
            Assert.AreEqual(3, tracker.GetCastCount(RuneGlyph.Slash));
            Assert.AreEqual(4, tracker.GetCastCount(RuneGlyph.Ring));
            Assert.AreEqual(7, tracker.State.roomsCleared);
            Assert.AreEqual(1, tracker.State.bossesDefeated);
            Assert.AreEqual(1, tracker.State.dailyRunsCompleted);
            Assert.IsTrue(tracker.IsAchievementUnlocked(AchievementCatalog.BossSlayerId));
            Assert.IsTrue(tracker.IsAchievementUnlocked(AchievementCatalog.DungeonConquerorId));
            Assert.IsTrue(tracker.IsAchievementUnlocked(AchievementCatalog.DailyWarriorId));
        }

        [Test]
        public void MergeMonotonic_MultiDeviceGCounter_BothStart10_Add3And4_ConvergesTo17()
        {
            // Both start from legacy aggregate 10 casts with no deviceCounters.
            var devA = new PlayerProgressionState { ownerPlayerId = "p1" };
            devA.SetCastCount(RuneGlyphs.Id(RuneGlyph.Slash), 10);
            for (int i = 0; i < 3; i++) devA.IncrementDeviceRuneCast("devA", RuneGlyph.Slash);

            var devB = new PlayerProgressionState { ownerPlayerId = "p1" };
            devB.SetCastCount(RuneGlyphs.Id(RuneGlyph.Slash), 10);
            for (int i = 0; i < 4; i++) devB.IncrementDeviceRuneCast("devB", RuneGlyph.Slash);

            Assert.AreEqual(13, devA.GetCastCount(RuneGlyphs.Id(RuneGlyph.Slash)));
            Assert.AreEqual(14, devB.GetCastCount(RuneGlyphs.Id(RuneGlyph.Slash)));

            PlayerProgressionState ab = PlayerProgressionState.MergeMonotonic(devA, devB);
            PlayerProgressionState ba = PlayerProgressionState.MergeMonotonic(devB, devA);
            PlayerProgressionState idempotent = PlayerProgressionState.MergeMonotonic(ab, ab);
            PlayerProgressionState assoc = PlayerProgressionState.MergeMonotonic(
                PlayerProgressionState.MergeMonotonic(devA, devB),
                devA);

            Assert.AreEqual(17, ab.GetCastCount(RuneGlyphs.Id(RuneGlyph.Slash)));
            Assert.AreEqual(17, ba.GetCastCount(RuneGlyphs.Id(RuneGlyph.Slash)));
            Assert.AreEqual(17, idempotent.GetCastCount(RuneGlyphs.Id(RuneGlyph.Slash)));
            Assert.AreEqual(17, assoc.GetCastCount(RuneGlyphs.Id(RuneGlyph.Slash)));
        }

        [Test]
        public async Task CloudSync_Http409Retry_TwoDevicesConvergeTo17()
        {
            var tracker = new RuneMasteryTracker(_storePath, deviceId: "devA", ownerPlayerId: "p1");
            tracker.State.SetCastCount(RuneGlyphs.Id(RuneGlyph.Slash), 10);
            for (int i = 0; i < 3; i++) tracker.RecordRuneCast(RuneGlyph.Slash);
            Assert.AreEqual(13, tracker.GetCastCount(RuneGlyph.Slash));

            PlayerProgressionDto baseServer = new PlayerProgressionDto
            {
                playerId = "p1",
                progressionVersion = 1,
                runeMastery = new List<RuneMasteryEntryDto>
                {
                    new RuneMasteryEntryDto { glyphId = "slash", castCount = 10 }
                },
                deviceCounters = new List<DeviceProgressionCounterDto>
                {
                    new DeviceProgressionCounterDto
                    {
                        deviceId = PlayerProgressionState.LegacyDeviceId,
                        runeMastery = new List<RuneMasteryEntryDto>
                        {
                            new RuneMasteryEntryDto { glyphId = "slash", castCount = 10 }
                        }
                    }
                }
            };

            PlayerProgressionDto devBServer = new PlayerProgressionDto
            {
                playerId = "p1",
                progressionVersion = 2,
                runeMastery = new List<RuneMasteryEntryDto>
                {
                    new RuneMasteryEntryDto { glyphId = "slash", castCount = 14 }
                },
                deviceCounters = new List<DeviceProgressionCounterDto>
                {
                    new DeviceProgressionCounterDto
                    {
                        deviceId = PlayerProgressionState.LegacyDeviceId,
                        runeMastery = new List<RuneMasteryEntryDto>
                        {
                            new RuneMasteryEntryDto { glyphId = "slash", castCount = 10 }
                        }
                    },
                    new DeviceProgressionCounterDto
                    {
                        deviceId = "devB",
                        runeMastery = new List<RuneMasteryEntryDto>
                        {
                            new RuneMasteryEntryDto { glyphId = "slash", castCount = 4 }
                        }
                    }
                }
            };

            int getStep = 0;
            int putStep = 0;
            var api = new FakeProgressionApi
            {
                GetHandler = _ =>
                {
                    getStep++;
                    return ApiResult<PlayerProgressionDto>.Ok(200, getStep == 1 ? baseServer : devBServer);
                },
                PutHandler = (_, req) =>
                {
                    putStep++;
                    if (putStep == 1)
                    {
                        return ApiResult<PlayerProgressionDto>.Fail(409, "PROGRESSION_VERSION_CONFLICT", "Conflict", false);
                    }
                    return ApiResult<PlayerProgressionDto>.Ok(200, new PlayerProgressionDto
                    {
                        playerId = "p1",
                        progressionVersion = 3,
                        runeMastery = req.runeMastery,
                        deviceCounters = req.deviceCounters
                    });
                }
            };

            ProgressionSyncResult result = await ProgressionCloudSync.SyncAsync(tracker, api, "tok", "p1");
            Assert.IsTrue(result.Success);
            Assert.IsTrue(result.ResolvedConflict);
            Assert.AreEqual(17, tracker.GetCastCount(RuneGlyph.Slash));
        }

        [Test]
        public async Task CloudSync_RejectsOwnerMismatch_WithoutMergingOrUploading()
        {
            var tracker = new RuneMasteryTracker(_storePath, deviceId: "devA", ownerPlayerId: "p1");
            tracker.RecordRuneCast(RuneGlyph.Flame);
            Assert.AreEqual("p1", tracker.State.ownerPlayerId);

            var api = new FakeProgressionApi();
            ProgressionSyncResult result = await ProgressionCloudSync.SyncAsync(tracker, api, "tok-p2", "p2");

            Assert.IsFalse(result.Success);
            Assert.AreEqual("OWNER_MISMATCH", result.ErrorCode);
            Assert.AreEqual(0, api.GetCalls);
            Assert.AreEqual(0, api.PutCalls);
        }
    }
}
