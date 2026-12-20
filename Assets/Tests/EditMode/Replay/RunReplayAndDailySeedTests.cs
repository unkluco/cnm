using System;
using LightSouls.Game.Replay;
using NUnit.Framework;

namespace LightSouls.Replay.Tests
{
    public sealed class RunReplayAndDailySeedTests
    {
        private const string KnownUtcDay = "2026-12-20";
        private const int KnownSeed = 1431930203;

        private static RunReplayLog BuildValidDailyLog()
        {
            var recorder = new RunReplayRecorder();
            recorder.StartRun(KnownUtcDay, KnownSeed, true, "1.0.0", 3);

            Assert.IsTrue(recorder.RecordEvent(0, ReplayEventKind.RunStart, 0, 0));
            Assert.IsTrue(recorder.RecordEvent(5, ReplayEventKind.RoomEntered, 0, 0));
            Assert.IsTrue(recorder.RecordEvent(12, ReplayEventKind.RuneCast, 1, 2));
            Assert.IsTrue(recorder.RecordEvent(20, ReplayEventKind.EnemyDefeated, 10, 1));
            Assert.IsTrue(recorder.RecordEvent(25, ReplayEventKind.RoomCleared, 0, 100));
            Assert.IsTrue(recorder.RecordRoomCheckpoint(25, 0, 95, 250, 42));
            Assert.IsTrue(recorder.RecordEvent(30, ReplayEventKind.RunEnded, 1, 250));

            return recorder.FinalizeLog();
        }

        [Test]
        public void DeriveDailySeed_MatchesCrossPlatformVector()
        {
            int seedFromString = DailySeedProvider.DeriveDailySeed(KnownUtcDay);
            int seedFromDate = DailySeedProvider.DeriveDailySeed(new DateTime(2026, 12, 20, 18, 30, 0, DateTimeKind.Utc));

            Assert.AreEqual(KnownSeed, seedFromString);
            Assert.AreEqual(KnownSeed, seedFromDate);
            Assert.Greater(seedFromString, 0);
            Assert.LessOrEqual(seedFromString, int.MaxValue);
        }

        [Test]
        public void DeriveDailySeed_RejectsInvalidDates()
        {
            Assert.Throws<ArgumentException>(() => DailySeedProvider.DeriveDailySeed("2026-13-01"));
            Assert.Throws<ArgumentException>(() => DailySeedProvider.DeriveDailySeed("2025-02-29"));
            Assert.Throws<ArgumentException>(() => DailySeedProvider.DeriveDailySeed("2026/12/20"));
            Assert.Throws<ArgumentException>(() => DailySeedProvider.DeriveDailySeed("2026-12-20 "));
            Assert.Throws<ArgumentException>(() => DailySeedProvider.DeriveDailySeed(""));
            Assert.Throws<ArgumentException>(() => DailySeedProvider.DeriveDailySeed((string)null));

            Assert.DoesNotThrow(() => DailySeedProvider.DeriveDailySeed("2024-02-29"));
        }

        [Test]
        public void ReplayRoundTrip_SucceedsAndVerifies()
        {
            RunReplayLog original = BuildValidDailyLog();
            string json = original.ToJson();

            bool ok = RunReplayLog.TryFromJson(json, out RunReplayLog parsed, out string error);
            Assert.IsTrue(ok, error);
            Assert.IsNotNull(parsed);
            Assert.AreEqual(KnownUtcDay, parsed.utcDay);
            Assert.AreEqual(KnownSeed, parsed.seed);
            Assert.AreEqual(original.finalDigest, parsed.finalDigest);
            Assert.AreEqual(original.events.Count, parsed.events.Count);
            Assert.AreEqual(original.checkpoints.Count, parsed.checkpoints.Count);
        }

        [Test]
        public void VerifyIntegrity_DetectsTamperedScoreHpSeedAndDigest()
        {
            RunReplayLog tamperedScore = BuildValidDailyLog();
            RoomCheckpoint cp = tamperedScore.checkpoints[0];
            cp.score += 1;
            tamperedScore.checkpoints[0] = cp;
            Assert.IsFalse(tamperedScore.VerifyIntegrity(out _));

            RunReplayLog tamperedHp = BuildValidDailyLog();
            RoomCheckpoint cpHp = tamperedHp.checkpoints[0];
            cpHp.hp += 5;
            tamperedHp.checkpoints[0] = cpHp;
            Assert.IsFalse(tamperedHp.VerifyIntegrity(out _));

            RunReplayLog tamperedSeed = BuildValidDailyLog();
            tamperedSeed.seed += 1;
            Assert.IsFalse(tamperedSeed.VerifyIntegrity(out _));

            RunReplayLog tamperedDigest = BuildValidDailyLog();
            tamperedDigest.finalDigest = new string('0', 64);
            Assert.IsFalse(tamperedDigest.VerifyIntegrity(out _));
        }

        [Test]
        public void TryFromJson_RejectsOversizedPayloadAndUnsupportedVersion()
        {
            string oversized = "{\"utcDay\":\"2026-12-20\",\"gameVersion\":\"" + new string('a', RunReplayLog.MaxPayloadBytes) + "\"}";
            Assert.IsFalse(RunReplayLog.TryFromJson(oversized, out _, out _));

            RunReplayLog log = BuildValidDailyLog();
            log.formatVersion = 99;
            string badVersionJson = log.ToJson();
            Assert.IsFalse(RunReplayLog.TryFromJson(badVersionJson, out _, out _));
        }

        [Test]
        public void Recorder_RejectsNonMonotonicTicksAndEventCap()
        {
            var recorder = new RunReplayRecorder();
            recorder.StartRun(KnownUtcDay, KnownSeed, true, "1.0.0", 1);

            Assert.IsTrue(recorder.RecordEvent(10, ReplayEventKind.RunStart));
            Assert.IsFalse(recorder.RecordEvent(9, ReplayEventKind.RoomEntered));

            Assert.IsTrue(recorder.RecordRoomCheckpoint(10, 0, 100, 0, 1));
            Assert.IsFalse(recorder.RecordRoomCheckpoint(9, 1, 100, 0, 2));
            Assert.IsFalse(recorder.RecordRoomCheckpoint(11, 1, -1, 0, 2));

            int added = 1;
            while (added < RunReplayLog.MaxEvents)
            {
                Assert.IsTrue(recorder.RecordEvent(10 + added, ReplayEventKind.RuneCast));
                added++;
            }

            Assert.IsFalse(recorder.RecordEvent(10 + added, ReplayEventKind.RuneCast));
            RunReplayLog finalized = recorder.FinalizeLog();
            Assert.AreEqual(RunReplayLog.MaxEvents, finalized.events.Count);
            Assert.IsTrue(finalized.VerifyIntegrity(out string err), err);
        }
    }
}
