using System;
using System.Collections.Generic;
using System.IO;
using LightSouls.Common;
using LightSouls.Game.Replay;
using LightSouls.MapGeneration;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LightSouls.Replay.Tests
{
    public sealed class SoulEchoAndGravestoneTests
    {
        private string _tempDir;
        private bool _prevGhostSetting;

        [SetUp]
        public void SetUp()
        {
            _prevGhostSetting = GameSettings.SoulEchoGhostEnabled;
            _tempDir = Path.Combine(Path.GetTempPath(), "LightSoulsEchoTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        [TearDown]
        public void TearDown()
        {
            GameSettings.SetSoulEchoGhostEnabled(_prevGhostSetting);
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }

        [Test]
        public void SoulEchoCodec_RoundTrip_PreservesPathAndEventsWithinTolerance()
        {
            var keyframes = new List<SoulEchoKeyframe>
            {
                new SoulEchoKeyframe(0.0f, 1.25f, -2.50f, 0f),
                new SoulEchoKeyframe(0.5f, 3.75f, -0.25f, 90f),
                new SoulEchoKeyframe(1.2f, 8.00f, 4.10f, 225f)
            };
            var events = new List<SoulEchoEvent>
            {
                new SoulEchoEvent(0.45f, SoulEchoEventKind.RuneCast, 3, 0),
                new SoulEchoEvent(1.10f, SoulEchoEventKind.PerfectInkCast, 8, 1)
            };

            byte[] encoded = SoulEchoCodec.Encode(202610, keyframes, events);
            Assert.LessOrEqual(encoded.Length, SoulEchoCodec.MaxWireBytes);

            bool ok = SoulEchoCodec.TryDecode(encoded, out SoulEchoTrack decoded, out string error);
            Assert.IsTrue(ok, error);
            Assert.AreEqual(202610, decoded.Seed);
            Assert.AreEqual(3, decoded.KeyframeCount);
            Assert.AreEqual(2, decoded.EventCount);

            int cursor = 0;
            Assert.IsTrue(decoded.SampleAt(0.5f, ref cursor, out Vector3 midPos, out float midYaw));
            Assert.AreEqual(3.75f, midPos.x, 0.02f);
            Assert.AreEqual(-0.25f, midPos.z, 0.02f);
            Assert.LessOrEqual(Mathf.Abs(Mathf.DeltaAngle(90f, midYaw)), 2.0f);

            // Scrub backwards via binary search.
            Assert.IsTrue(decoded.SampleAt(0.0f, ref cursor, out Vector3 startPos, out float startYaw));
            Assert.AreEqual(1.25f, startPos.x, 0.02f);
            Assert.AreEqual(-2.50f, startPos.z, 0.02f);
            Assert.LessOrEqual(Mathf.Abs(Mathf.DeltaAngle(0f, startYaw)), 2.0f);

            int evCursor = 0;
            Assert.IsTrue(decoded.TryDequeueEvent(0.5f, ref evCursor, out SoulEchoEvent ev0));
            Assert.AreEqual(SoulEchoEventKind.RuneCast, ev0.Kind);
            Assert.AreEqual(3, ev0.GlyphId);
            Assert.IsFalse(decoded.TryDequeueEvent(0.5f, ref evCursor, out _));
            Assert.IsTrue(decoded.TryDequeueEvent(1.2f, ref evCursor, out SoulEchoEvent ev1));
            Assert.AreEqual(SoulEchoEventKind.PerfectInkCast, ev1.Kind);
            Assert.AreEqual(8, ev1.GlyphId);
        }

        [Test]
        public void SoulEchoCodec_TenMinuteDenseRun_StaysWithin16KbWireBudget()
        {
            var keyframes = new List<SoulEchoKeyframe>(6000);
            for (int i = 0; i < 6000; i++)
            {
                float t = i * 0.1f; // 600 seconds (10 minutes) at 10 Hz
                keyframes.Add(new SoulEchoKeyframe(t, Mathf.Sin(t * 0.3f) * 18f, Mathf.Cos(t * 0.2f) * 18f, (t * 25f) % 360f));
            }
            var events = new List<SoulEchoEvent>(200);
            for (int i = 0; i < 200; i++)
            {
                events.Add(new SoulEchoEvent(i * 2.9f, (i % 4 == 0) ? SoulEchoEventKind.PerfectInkCast : SoulEchoEventKind.RuneCast, (byte)(i % 12), 0));
            }

            byte[] encoded = SoulEchoCodec.Encode(99999, keyframes, events);
            string base64 = Convert.ToBase64String(encoded);

            Assert.LessOrEqual(encoded.Length, SoulEchoCodec.MaxBinaryBytes);
            Assert.LessOrEqual(base64.Length, SoulEchoCodec.MaxWireBytes, "Base64 payload must fit in <= 16 KB.");
            Assert.IsTrue(SoulEchoCodec.TryDecodeBase64(base64, out SoulEchoTrack decoded, out string err), err);
            Assert.AreEqual(200, decoded.EventCount);
            Assert.Greater(decoded.KeyframeCount, 100);
        }

        [Test]
        public void SoulEchoCodec_CorruptedAndOversizePayloads_FailSafelyWithoutThrowing()
        {
            var kf = new List<SoulEchoKeyframe> { new SoulEchoKeyframe(0f, 0f, 0f, 0f), new SoulEchoKeyframe(1f, 2f, 0f, 45f) };
            byte[] valid = SoulEchoCodec.Encode(7, kf, null);

            // Bit flip breaks CRC32.
            byte[] flipped = (byte[])valid.Clone();
            flipped[flipped.Length - 1] ^= 0x5A;
            Assert.IsFalse(SoulEchoCodec.TryDecode(flipped, out _, out string crcErr));
            StringAssert.Contains("CRC32", crcErr);

            // Bad magic.
            byte[] badMagic = (byte[])valid.Clone();
            badMagic[0] ^= 0xFF;
            Assert.IsFalse(SoulEchoCodec.TryDecode(badMagic, out _, out string magicErr));
            StringAssert.Contains("magic", magicErr);

            // Truncated.
            byte[] truncated = new byte[10];
            Assert.IsFalse(SoulEchoCodec.TryDecode(truncated, out _, out _));

            // Oversize.
            byte[] oversize = new byte[SoulEchoCodec.MaxWireBytes + 1];
            Assert.IsFalse(SoulEchoCodec.TryDecode(oversize, out _, out _));

            // Null/empty base64.
            Assert.IsFalse(SoulEchoCodec.TryDecodeBase64("", out _, out _));
            Assert.IsFalse(SoulEchoCodec.TryDecodeBase64("not!valid!b64", out _, out _));
        }

        [Test]
        public void RunReplayRecorder_RecordsEchoSamples_WithoutBreakingReplayDigest()
        {
            var recorder = new RunReplayRecorder();
            recorder.StartRun("2026-12-27", DailySeedProvider.DeriveDailySeed("2026-12-27"), true, "1.0.0", 1);
            Assert.IsTrue(recorder.RecordEvent(0, ReplayEventKind.RunStart));
            Assert.IsTrue(recorder.RecordMotionSample(0f, new Vector3(0f, 0f, 0f), 0f));
            // Same spot within heartbeat window should be suppressed.
            Assert.IsFalse(recorder.RecordMotionSample(0.2f, new Vector3(0.01f, 0f, 0.01f), 1f));
            Assert.IsTrue(recorder.RecordMotionSample(0.5f, new Vector3(1.5f, 0f, 0f), 90f));
            Assert.IsTrue(recorder.RecordEchoRuneCast(0.5f, 4, true));
            Assert.IsTrue(recorder.RecordEvent(10, ReplayEventKind.RunEnded, 1, 100));

            RunReplayLog log = recorder.FinalizeLog();
            Assert.IsTrue(log.VerifyIntegrity(out string reason), reason);
            Assert.AreEqual(2, recorder.EchoKeyframeCount);
            Assert.AreEqual(1, recorder.EchoEventCount);
            byte[] echoBytes = recorder.BuildSoulEchoPayload();
            Assert.IsTrue(SoulEchoCodec.TryDecode(echoBytes, out SoulEchoTrack track, out string err), err);
            Assert.AreEqual(2, track.KeyframeCount);
            Assert.AreEqual(1, track.EventCount);
        }

        [Test]
        public void SoulEchoGhostPlayer_AdvancesSmoothly_AndHonorsSettingsToggle()
        {
            var go = new GameObject("TestGhostPlayer");
            var player = go.AddComponent<SoulEchoGhostPlayer>();
            try
            {
                var kf = new List<SoulEchoKeyframe>
                {
                    new SoulEchoKeyframe(0f, 0f, 0f, 0f),
                    new SoulEchoKeyframe(2f, 10f, 0f, 180f)
                };
                var ev = new List<SoulEchoEvent>
                {
                    new SoulEchoEvent(0.8f, SoulEchoEventKind.PerfectInkCast, 5, 1)
                };
                byte[] payload = SoulEchoCodec.Encode(123, kf, ev);

                Assert.IsTrue(player.LoadPayload(payload, out string err), err);
                player.StartPlayback(0.5f);

                // Warm up steady-state cursor and verify interpolated midpoint.
                player.Advance(1.0f);
                Assert.AreEqual(5.0f, player.CurrentPosition.x, 0.05f);
                Assert.AreEqual(0.5f, player.CurrentPosition.y, 0.01f);
                Assert.AreEqual(1, player.EmittedRuneEventCount);
                Assert.AreEqual(5, player.LastEmittedGlyphId);

                GameSettings.SetSoulEchoGhostEnabled(false);
                Assert.IsFalse(player.IsVisualVisible);
                GameSettings.SetSoulEchoGhostEnabled(true);
                Assert.IsTrue(player.IsVisualVisible);

                // Steady-state Advance must not allocate GC memory (probe 100 steps).
                player.Seek(0f);
                GC.Collect();
                long before = GC.GetTotalMemory(true);
                for (int i = 0; i < 100; i++)
                {
                    player.Advance(0.01f);
                }
                long after = GC.GetTotalMemory(false);
                Assert.LessOrEqual(after - before, 4096, "Ghost Advance loop should avoid steady-state allocations.");
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void FallenGravestoneStore_CapsAt16_AndPersistsAtomically()
        {
            string path = Path.Combine(_tempDir, "gravestones.json");
            var store = new FallenGravestoneStore(path);
            for (int i = 0; i < 20; i++)
            {
                store.RecordDeath(new FallenGravestoneRecord
                {
                    gravestoneId = "g_" + i,
                    dungeonId = i % 2 == 0 ? "crypt" : "ember",
                    floorDepth = i + 1,
                    dominantGlyph = "flame"
                });
            }

            Assert.AreEqual(FallenGravestoneStore.MaxRecords, store.Count);
            Assert.IsFalse(File.Exists(path + ".tmp"));

            var reloaded = new FallenGravestoneStore(path);
            Assert.AreEqual(FallenGravestoneStore.MaxRecords, reloaded.Count);
            Assert.NotNull(reloaded.PickForDungeon("crypt", 42));
        }

        [Test]
        public void FallenGravestone_EnforcesMaxOnePerRoom_AndSummonExpiresCleanly()
        {
            var roomGo = new GameObject("TestCombatRoom");
            var room = roomGo.AddComponent<RoomModule>();
            var lifecycle = roomGo.AddComponent<RoomLifecycleController>();
            var interactor = new GameObject("TestPlayer");
            FallenGravestoneController first = null;
            try
            {
                lifecycle.Configure(room, null);
                first = FallenGravestoneController.TrySpawnInRoom(room, new FallenGravestoneRecord { dungeonId = "crypt" }, 15f);
                Assert.NotNull(first);

                // Second gravestone in same room must be refused.
                FallenGravestoneController second = FallenGravestoneController.TrySpawnInRoom(room, new FallenGravestoneRecord { dungeonId = "crypt" }, 15f);
                Assert.IsNull(second);

                Assert.IsTrue(first.CanInteract(interactor));
                first.Interact(interactor);
                Assert.IsFalse(first.CanInteract(interactor));
                Assert.IsTrue(first.IsSummonActive);
                Assert.AreEqual(15f, first.RemainingSummonSeconds, 0.05f);

                // Ally does not implement IDamageable and does not derive from EnemyBase.
                Assert.IsNull(first.ActiveAlly.GetComponent<IDamageable>());
                Assert.AreNotEqual("EnemyBase", first.ActiveAlly.GetType().BaseType.Name);

                // Advancing past 15s expires ally cleanly.
                first.ActiveAlly.Step(15.5f);
                Assert.IsFalse(first.IsSummonActive);
            }
            finally
            {
                if (first != null && first.ActiveAlly != null) Object.DestroyImmediate(first.ActiveAlly.gameObject);
                if (first != null) Object.DestroyImmediate(first.gameObject);
                Object.DestroyImmediate(interactor);
                Object.DestroyImmediate(roomGo);
            }
        }
    }
}
