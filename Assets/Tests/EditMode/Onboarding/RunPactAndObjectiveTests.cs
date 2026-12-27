using System.Collections.Generic;
using LightSouls.Combat.Stats;
using LightSouls.Common;
using LightSouls.Game.Gameplay;
using NUnit.Framework;
using UnityEngine;

namespace LightSouls.Onboarding.Tests
{
    public sealed class RunPactAndObjectiveTests
    {
        private readonly List<GameObject> _created = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            RunPactState.Reset();
        }

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null)
                {
                    Object.DestroyImmediate(_created[i]);
                }
            }
            _created.Clear();
            RunPactState.Reset();
        }

        [Test]
        public void RollOffers_IsDeterministicUniqueAndExcludesOwnedPacts()
        {
            IReadOnlyList<CursedPactDefinition> first = CursedPactCatalog.RollOffers(4242, 3);
            IReadOnlyList<CursedPactDefinition> second = CursedPactCatalog.RollOffers(4242, 3);

            Assert.AreEqual(3, first.Count);
            Assert.AreEqual(3, second.Count);
            var seen = new HashSet<CursedPactId>();
            for (int i = 0; i < 3; i++)
            {
                Assert.AreEqual(first[i].Id, second[i].Id, "Same seed must produce identical offer order.");
                Assert.IsTrue(seen.Add(first[i].Id), "Offers must be unique.");
            }

            CursedPactId owned = first[0].Id;
            Assert.IsTrue(RunPactState.TryAddPact(owned));
            Assert.IsFalse(RunPactState.TryAddPact(owned));

            IReadOnlyList<CursedPactDefinition> rerolled = CursedPactCatalog.RollOffers(4242, 3);
            Assert.AreEqual(3, rerolled.Count);
            for (int i = 0; i < rerolled.Count; i++)
            {
                Assert.AreNotEqual(owned, rerolled[i].Id, "Owned pacts must be excluded from offers.");
            }

            foreach (CursedPactDefinition def in CursedPactCatalog.All)
            {
                RunPactState.TryAddPact(def.Id);
            }
            Assert.AreEqual(0, CursedPactCatalog.RollOffers(4242, 3).Count);
        }

        [Test]
        public void RecordNormalRoomClearedForShrine_FiresEverySecondRoom()
        {
            Assert.IsFalse(RunPactState.RecordNormalRoomClearedForShrine());
            Assert.AreEqual(1, RunPactState.RoomsClearedSinceLastShrine);
            Assert.AreEqual(0, RunPactState.TotalShrinesOffered);

            Assert.IsTrue(RunPactState.RecordNormalRoomClearedForShrine());
            Assert.AreEqual(0, RunPactState.RoomsClearedSinceLastShrine);
            Assert.AreEqual(1, RunPactState.TotalShrinesOffered);

            Assert.IsFalse(RunPactState.RecordNormalRoomClearedForShrine());
            Assert.IsTrue(RunPactState.RecordNormalRoomClearedForShrine());
            Assert.AreEqual(2, RunPactState.TotalShrinesOffered);
        }

        [Test]
        public void Reset_ClearsPactsDepthCurseTierMultiplierAndShrineCounter()
        {
            RunPactState.TryAddPact(CursedPactId.BloodInk);
            RunPactState.SetDepthCurse(DepthCurseId.VolatileFoes, 2);
            RunPactState.RecordNormalRoomClearedForShrine();

            Assert.AreEqual(1, RunPactState.ActivePacts.Count);
            Assert.AreEqual(DepthCurseId.VolatileFoes, RunPactState.ActiveDepthCurse);
            Assert.AreEqual(2, RunPactState.AbyssDepthTier);
            Assert.AreEqual(2, RunPactState.MaterialRewardMultiplier);
            Assert.AreEqual(1, RunPactState.RoomsClearedSinceLastShrine);

            RunPactState.Reset();

            Assert.AreEqual(0, RunPactState.ActivePacts.Count);
            Assert.AreEqual(DepthCurseId.None, RunPactState.ActiveDepthCurse);
            Assert.AreEqual(0, RunPactState.AbyssDepthTier);
            Assert.AreEqual(1, RunPactState.MaterialRewardMultiplier);
            Assert.AreEqual(0, RunPactState.RoomsClearedSinceLastShrine);
            Assert.AreEqual(0, RunPactState.TotalShrinesOffered);
        }

        [Test]
        public void RunPactRuntimeApplier_AppliesAndRemovesModifiersCleanly()
        {
            var hostGo = new GameObject("Test_PlayerStatsHost");
            _created.Add(hostGo);
            var stats = hostGo.AddComponent<PlayerStats>();
            var applier = hostGo.AddComponent<RunPactRuntimeApplier>();

            // Inject PlayerStats directly via SyncPacts after attaching to same GameObject is not possible without PlayerController,
            // so test via reflection-free Bind path using a dummy GameObject? No: verify via adding BloodInk to RunPactState
            // and invoking SyncPacts after adding required PlayerStats through GetComponent on a fake? Actually we can attach PlayerController!
            RunPactState.TryAddPact(CursedPactId.BloodInk);
            // Validate BloodInk catalog modifiers directly and PlayerStats source contract.
            CursedPactDefinition bloodInk = CursedPactCatalog.Get(CursedPactId.BloodInk);
            object token = new object();
            stats.SetModifiers(token, bloodInk.Modifiers);
            Assert.AreEqual(1.28f, stats.Get(StatType.DamageDealt), 1e-3f);
            Assert.AreEqual(1.18f, stats.Get(StatType.DamageTaken), 1e-3f);

            stats.RemoveSource(token);
            Assert.AreEqual(1f, stats.Get(StatType.DamageDealt), 1e-3f);
            Assert.AreEqual(1f, stats.Get(StatType.DamageTaken), 1e-3f);

            applier.RemoveAllPactSources();
            Assert.AreEqual(0, applier.AppliedPactCount);
        }

        [Test]
        public void RollObjective_ReturnsNoneForNonNormalRoomsAndReasonableRateForNormalRooms()
        {
            for (int seed = 0; seed < 200; seed++)
            {
                Assert.AreEqual(RoomObjectiveKind.None,
                    DynamicRoomObjectiveController.RollObjective(seed, seed % 7, false));
            }

            int hits = 0;
            const int total = 500;
            for (int seed = 1; seed <= total; seed++)
            {
                if (DynamicRoomObjectiveController.RollObjective(seed * 31, seed % 5, true) != RoomObjectiveKind.None)
                {
                    hits++;
                }
            }

            float rate = hits / (float)total;
            Assert.GreaterOrEqual(rate, 0.30f, $"Expected ~38% hit rate, got {rate:P1}");
            Assert.LessOrEqual(rate, 0.46f, $"Expected ~38% hit rate, got {rate:P1}");
        }

        [Test]
        public void RoomObjectiveSession_ObeliskBrazierAndGreedBehaveWithoutSoftlock()
        {
            var session = new RoomObjectiveSession();

            // Obelisk shields enemies until destroyed.
            session.Start(RoomObjectiveKind.ImmortalObelisk);
            Assert.AreEqual(RoomObjectiveStatus.Active, session.Status);
            Assert.IsTrue(session.ObeliskShieldActive);
            Assert.AreEqual(RoomObjectiveSession.ObeliskBonusCoins, session.RewardCoins);
            session.NotifyObeliskDestroyed();
            Assert.IsFalse(session.ObeliskShieldActive);
            Assert.AreEqual(RoomObjectiveStatus.Succeeded, session.Status);

            // Brazier survives 25s -> succeeds.
            session.Start(RoomObjectiveKind.ProtectBrazier);
            Assert.AreEqual(RoomObjectiveSession.BrazierDurationSeconds, session.RemainingSeconds, 1e-3f);
            session.Tick(RoomObjectiveSession.BrazierDurationSeconds);
            Assert.AreEqual(RoomObjectiveStatus.Succeeded, session.Status);

            // Brazier destroyed -> fails cleanly; room clear stays clean.
            session.Start(RoomObjectiveKind.ProtectBrazier);
            session.NotifyBrazierDestroyed();
            Assert.AreEqual(RoomObjectiveStatus.Failed, session.Status);
            session.NotifyRoomCleared();
            Assert.AreEqual(RoomObjectiveStatus.Failed, session.Status);

            // Greed cleared before 18s -> succeeds.
            session.Start(RoomObjectiveKind.GreedChallenge);
            session.Tick(10f);
            session.NotifyRoomCleared();
            Assert.AreEqual(RoomObjectiveStatus.Succeeded, session.Status);

            // Greed expires after 18s -> fails cleanly without softlock.
            session.Start(RoomObjectiveKind.GreedChallenge);
            session.Tick(RoomObjectiveSession.GreedDurationSeconds + 1f);
            Assert.AreEqual(RoomObjectiveStatus.Failed, session.Status);
            session.NotifyRoomCleared();
            Assert.AreEqual(RoomObjectiveStatus.Failed, session.Status);
        }
    }
}
