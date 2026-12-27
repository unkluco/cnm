using System.Collections.Generic;
using LightSouls.Common;
using LightSouls.Game.Gameplay;
using NUnit.Framework;
using UnityEngine;

namespace LightSouls.Onboarding.Tests
{
    public sealed class AscensionTowerTests
    {
        private readonly List<GameObject> _created = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            AscensionRunState.Reset();
            while (BackButtonStack.TryCloseTop()) { }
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
            while (BackButtonStack.TryCloseTop()) { }
            AscensionRunState.Reset();
        }

        [Test]
        public void DeriveFloorSeed_AndRollDraftPair_AreDeterministicAndRespectExclusionGroups()
        {
            int seedA = AscensionRunState.DeriveFloorSeed(7777, 3, 0xA5C3);
            int seedB = AscensionRunState.DeriveFloorSeed(7777, 3, 0xA5C3);
            int seedNext = AscensionRunState.DeriveFloorSeed(7777, 4, 0xA5C3);

            Assert.AreEqual(seedA, seedB);
            Assert.AreNotEqual(seedA, seedNext);

            UnityEngine.Random.InitState(111);
            IReadOnlyList<AscensionMutatorDefinition> pair1 = AscensionMutatorCatalog.RollDraftPair(7777, 3, null);
            UnityEngine.Random.InitState(999999);
            IReadOnlyList<AscensionMutatorDefinition> pair2 = AscensionMutatorCatalog.RollDraftPair(7777, 3, null);

            Assert.AreEqual(2, pair1.Count);
            Assert.AreEqual(pair1[0].Id, pair2[0].Id);
            Assert.AreEqual(pair1[1].Id, pair2[1].Id);
            Assert.AreNotEqual(pair1[0].Id, pair1[1].Id);
            Assert.AreNotEqual(pair1[0].ExclusionGroup, pair1[1].ExclusionGroup);
        }

        [Test]
        public void AscensionRunState_SnapshotRoundTrip_AndBoundedMultipliers()
        {
            AscensionRunState.StartRun(seed: 12345, startingFloor: 1);
            Assert.IsTrue(AscensionRunState.TryAddMutator(AscensionMutatorId.SwiftFoes, 1, maxStacks: 3));
            Assert.IsTrue(AscensionRunState.TryAddMutator(AscensionMutatorId.SwiftFoes, 1, maxStacks: 3));
            Assert.IsTrue(AscensionRunState.TryAddMutator(AscensionMutatorId.SwiftFoes, 1, maxStacks: 3));
            Assert.IsFalse(AscensionRunState.TryAddMutator(AscensionMutatorId.SwiftFoes, 1, maxStacks: 3), "Stack cap must be enforced.");

            AscensionRunState.AdvanceFloor();
            AscensionRunState.AddScore(200);
            AscensionRunSnapshot snap = AscensionRunState.CaptureSnapshot();

            AscensionRunState.Reset();
            Assert.IsFalse(AscensionRunState.IsActive);
            Assert.AreEqual(0, AscensionRunState.TotalScore);

            AscensionRunState.RestoreSnapshot(snap, AscensionMutatorCatalog.GetHeatValue);
            Assert.IsTrue(AscensionRunState.IsActive);
            Assert.AreEqual(12345, AscensionRunState.RunSeed);
            Assert.AreEqual(2, AscensionRunState.CurrentFloor);
            Assert.AreEqual(3, AscensionRunState.TotalHeat);
            Assert.AreEqual(snap.TotalScore, AscensionRunState.TotalScore);
            Assert.AreEqual(3, AscensionRunState.GetMutatorStacks(AscensionMutatorId.SwiftFoes));

            // Extreme stacking must remain strictly bounded by hard caps.
            for (int i = 0; i < 40; i++)
            {
                AscensionRunState.AdvanceFloor();
                AscensionRunState.TryAddMutator(AscensionMutatorId.ScorchingArena, 2, maxStacks: 50);
            }
            Assert.LessOrEqual(AscensionRunState.ScoreMultiplier, AscensionRunState.MaxScoreMultiplier);
            Assert.LessOrEqual(AscensionRunState.MaterialMultiplier, AscensionRunState.MaxMaterialMultiplier);

            AscensionModifierAggregate agg = AscensionMutatorCatalog.Aggregate(AscensionRunState.ActiveMutators, AscensionRunState.CurrentFloor);
            Assert.LessOrEqual(agg.EnemySpeedMultiplier, 1.75f);
            Assert.LessOrEqual(agg.EnemyHpMultiplier, 3.5f);
            Assert.LessOrEqual(agg.EnemyDamageMultiplier, 2.5f);
            Assert.GreaterOrEqual(agg.EnemyRecoveryMultiplier, 0.65f);
            Assert.LessOrEqual(agg.ClashWindowReductionSeconds, 0.55f);
        }

        [Test]
        public void DualBossMilestone_TriggersEveryFifthFloor_WithDistinctBossIndices()
        {
            Assert.IsFalse(AscensionRunState.IsDualBossFloor(1));
            Assert.IsFalse(AscensionRunState.IsDualBossFloor(4));
            Assert.IsTrue(AscensionRunState.IsDualBossFloor(5));
            Assert.IsTrue(AscensionRunState.IsDualBossFloor(10));
            Assert.IsFalse(AscensionRunState.IsDualBossFloor(11));

            for (int floor = 5; floor <= 50; floor += 5)
            {
                AscensionTowerController.PickDualBossIndices(5, 4242, floor, out int a, out int b);
                Assert.That(a, Is.InRange(0, 4));
                Assert.That(b, Is.InRange(0, 4));
                Assert.AreNotEqual(a, b, $"Floor {floor} dual-boss pair must be distinct.");
            }
        }

        [Test]
        public void MutatorDraftOverlay_RendersTwoChoices_AndHandlesPickAndBackStack()
        {
            var go = new GameObject("TestMutatorOverlay");
            _created.Add(go);
            var overlay = go.AddComponent<MutatorDraftOverlay>();

            IReadOnlyList<AscensionMutatorDefinition> choices = AscensionMutatorCatalog.RollDraftPair(555, 2, null);
            AscensionMutatorId? picked = null;
            bool extracted = false;

            overlay.Open(2, 1, 1.4f, 1.18f, choices, id => picked = id, () => extracted = true);
            Assert.IsTrue(overlay.IsOpen);
            Assert.AreEqual(2, overlay.RenderedCardCount);
            Assert.IsTrue(BackButtonStack.HasOpenPanel);

            Assert.IsTrue(overlay.SimulatePickIndex(1));
            Assert.IsFalse(overlay.IsOpen);
            Assert.IsFalse(BackButtonStack.HasOpenPanel);
            Assert.AreEqual(choices[1].Id, picked);
            Assert.IsFalse(extracted);
        }
    }
}
