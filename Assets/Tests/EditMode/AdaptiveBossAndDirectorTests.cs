using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Director;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Runes;
using LightSouls.Combat.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AI;

namespace LightSouls.MapGeneration.Tests
{
    public sealed class AdaptiveBossAndDirectorTests
    {
        private readonly List<GameObject> _created = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null)
                {
                    BossEnemy b = _created[i].GetComponent<BossEnemy>();
                    if (b != null) b.ApplyAdaptation(null);
                    Object.DestroyImmediate(_created[i]);
                }
            }
            _created.Clear();
            PlayerHabitProfiler.RunInstance.Reset();
        }

        private GameObject Track(GameObject go)
        {
            _created.Add(go);
            return go;
        }

        [Test]
        public void PlayerHabitProfiler_TracksFourDimensions_AndAppliesHalfLifeDecay()
        {
            var profiler = new PlayerHabitProfiler(halfLifeSeconds: 30f);

            for (int i = 0; i < 6; i++)
            {
                profiler.RecordElementalUse(CombatVfxElement.Ember, timestamp: 10f + i);
                profiler.RecordAttack(isRanged: false, timestamp: 10f + i);
                profiler.RecordRuneCast(RuneGlyph.Flame, timestamp: 10f + i);
            }
            for (int i = 0; i < 8; i++)
            {
                profiler.RecordDash(timestamp: 12f + i);
            }
            profiler.RecordElementalUse(CombatVfxElement.Frost, timestamp: 16f);

            PlayerHabitSnapshot snap = profiler.CaptureSnapshot(now: 20f);
            Assert.AreEqual(CombatVfxElement.Ember, snap.DominantElement);
            Assert.Greater(snap.FireShare, 0.80f);
            Assert.Greater(snap.MeleeShare, 0.99f);
            Assert.AreEqual(RuneGlyph.Flame, snap.DominantGlyph);
            Assert.AreEqual(1.0f, snap.RepeatedGlyphRatio, 0.001f);
            Assert.AreEqual(8, snap.DashCountRecent);
            Assert.Greater(snap.DashHabitScore, 0.5f);

            // Advance 90s (3 half-lives): stale dash window expires and old habits fade
            for (int i = 0; i < 20; i++)
            {
                profiler.RecordElementalUse(CombatVfxElement.Storm, timestamp: 110f + i * 0.2f);
            }
            PlayerHabitSnapshot decayed = profiler.CaptureSnapshot(now: 115f);
            Assert.AreEqual(CombatVfxElement.Storm, decayed.DominantElement);
            Assert.Greater(decayed.StormShare, 0.90f);
            Assert.AreEqual(0, decayed.DashCountRecent);
        }

        [Test]
        public void BossAdaptationSelector_GatesDungeon1_AndMapsHabitsToFairCounterTraits()
        {
            var fireProfiler = new PlayerHabitProfiler();
            for (int i = 0; i < 5; i++) fireProfiler.RecordElementalUse(CombatVfxElement.Ember, 1f + i);
            PlayerHabitSnapshot fireSnap = fireProfiler.CaptureSnapshot(6f);

            Assert.IsNull(BossAdaptationSelector.Select(fireSnap, dungeonOrAscensionDepth: 1, isAscensionMode: false));
            BossAdaptationSpec fireTrait = BossAdaptationSelector.Select(fireSnap, dungeonOrAscensionDepth: 2, isAscensionMode: false);
            Assert.NotNull(fireTrait);
            Assert.AreEqual(BossAdaptationTraitId.AshCarapace, fireTrait.Id);
            Assert.GreaterOrEqual(fireTrait.ResistanceMultiplier, 0.70f);
            Assert.AreEqual(1.35f, fireTrait.WeaknessMultiplier, 0.001f);

            var dashProfiler = new PlayerHabitProfiler();
            for (int i = 0; i < 12; i++) dashProfiler.RecordDash(1f + i);
            BossAdaptationSpec dashTrait = BossAdaptationSelector.Select(dashProfiler.CaptureSnapshot(13f), 2, false);
            Assert.NotNull(dashTrait);
            Assert.AreEqual(BossAdaptationTraitId.DashHunter, dashTrait.Id);

            var meleeProfiler = new PlayerHabitProfiler();
            for (int i = 0; i < 8; i++) meleeProfiler.RecordAttack(isRanged: false, 1f + i);
            Assert.AreEqual(BossAdaptationTraitId.CloseQuartersThorns, BossAdaptationSelector.Select(meleeProfiler.CaptureSnapshot(10f), 2, false).Id);

            var rangedProfiler = new PlayerHabitProfiler();
            for (int i = 0; i < 8; i++) rangedProfiler.RecordAttack(isRanged: true, 1f + i);
            Assert.AreEqual(BossAdaptationTraitId.RangedAegis, BossAdaptationSelector.Select(rangedProfiler.CaptureSnapshot(10f), 2, false).Id);

            var glyphProfiler = new PlayerHabitProfiler();
            for (int i = 0; i < 8; i++) glyphProfiler.RecordRuneCast(RuneGlyph.Lightning, 1f + i);
            BossAdaptationSpec glyphTrait = BossAdaptationSelector.Select(glyphProfiler.CaptureSnapshot(10f), 2, false);
            Assert.AreEqual(BossAdaptationTraitId.GlyphNullifier, glyphTrait.Id);
            Assert.AreEqual(RuneGlyph.Lightning, glyphTrait.AdaptedGlyph);
        }

        [Test]
        public void BossEnemy_ComputesResistanceAndCounterplayMultiplier_AndHudStacksAndDisplaysTrait()
        {
            BossEnemy bossA = CreateStubBoss("StubBossA");
            BossEnemy bossB = CreateStubBoss("StubBossB");

            BossAdaptationSpec ash = BossAdaptationSelector.CreateSpec(BossAdaptationTraitId.AshCarapace);
            bossA.ApplyAdaptation(ash);
            Assert.AreEqual(0.75f, bossA.ComputeAdaptedDamageMultiplier(CombatVfxElement.Ember, 2f), 0.001f);
            Assert.AreEqual(1.35f, bossA.ComputeAdaptedDamageMultiplier(CombatVfxElement.Ember, 2f, isCounterplayTrigger: true), 0.001f);
            Assert.AreEqual(1.0f, bossA.ComputeAdaptedDamageMultiplier(CombatVfxElement.Frost, 2f), 0.001f);

            BossAdaptationSpec glyph = BossAdaptationSelector.CreateSpec(BossAdaptationTraitId.GlyphNullifier, RuneGlyph.Cleave);
            bossB.ApplyAdaptation(glyph);
            Assert.AreEqual(0.75f, bossB.ComputeAdaptedDamageMultiplier(CombatVfxElement.Steel, 2f, RuneGlyph.Cleave), 0.001f);
            Assert.AreEqual(1.35f, bossB.ComputeAdaptedDamageMultiplier(CombatVfxElement.Steel, 2f, RuneGlyph.Thrust), 0.001f);

            bossA.ApplyArenaStagger(2.0f, 1.25f);
            Assert.IsTrue(bossA.IsArenaStaggered);

            // HUD creation and Dual-Boss non-overlapping vertical stacking
            BossEncounterHud hudA = BossEncounterHud.Create(bossA);
            BossEncounterHud hudB = BossEncounterHud.Create(bossB);
            Track(hudA.gameObject);
            Track(hudB.gameObject);

            Assert.IsTrue(hudA.IsAdaptationBannerVisible);
            Assert.IsTrue(hudA.AdaptationBannerText.Contains(ash.GetLocalizedName()));
            Assert.IsTrue(hudB.IsAdaptationBannerVisible);
            Assert.AreNotEqual(hudA.PanelAnchoredY, hudB.PanelAnchoredY, "Dual-Boss HUD bars must stack without overlapping.");
            Assert.Greater(Mathf.Abs(hudA.PanelAnchoredY - hudB.PanelAnchoredY), 80f);
        }

        [Test]
        public void CombatDirector_DualBossSync_GrantsAtMostOneBossTokenAtATime()
        {
            var dirGo = Track(new GameObject("TestCombatDirector"));
            var director = dirGo.AddComponent<CombatDirector>();
            director.EnforceDualBossTokenSync = true;
            director.DualBossStaggerCooldownSeconds = 0.8f;

            var targetGo = Track(new GameObject("Target"));
            targetGo.transform.position = Vector3.zero;
            director.SetTarget(targetGo.transform);

            BossEnemy bossA = CreateStubBoss("DualBossA");
            BossEnemy bossB = CreateStubBoss("DualBossB");
            bossA.transform.position = new Vector3(-2f, 0f, 3f);
            bossB.transform.position = new Vector3(2f, 0f, 3f);

            var adapterA = bossA.gameObject.AddComponent<DirectedEnemyAdapter>();
            var adapterB = bossB.gameObject.AddComponent<DirectedEnemyAdapter>();
            adapterA.ConfigureRole(CombatRole.Boss, false);
            adapterB.ConfigureRole(CombatRole.Boss, false);
            adapterA.SetDirector(director);
            adapterB.SetDirector(director);

            Assert.AreEqual(2, director.RegisteredBossCount);
            Assert.IsTrue(director.IsDualBossSyncActive);

            director.TickDirector(1.0f, 0.2f);
            int bossesWithToken = (adapterA.HasToken ? 1 : 0) + (adapterB.HasToken ? 1 : 0);
            Assert.AreEqual(1, bossesWithToken, "Exactly one boss should receive the attack token at a time.");
            Assert.IsTrue(director.CanBossStartAttack(adapterA.HasToken ? bossA : bossB));
            Assert.IsFalse(director.CanBossStartAttack(adapterA.HasToken ? bossB : bossA));

            // Completing attack triggers stagger cooldown before the next boss can claim the token.
            DirectedEnemyAdapter holder = adapterA.HasToken ? adapterA : adapterB;
            director.NotifyAttackCompleted(holder);
            director.TickDirector(1.2f, 0.2f);
            Assert.IsFalse(adapterA.HasToken);
            Assert.IsFalse(adapterB.HasToken);

            director.TickDirector(2.0f, 0.2f);
            bossesWithToken = (adapterA.HasToken ? 1 : 0) + (adapterB.HasToken ? 1 : 0);
            Assert.AreEqual(1, bossesWithToken, "After stagger cooldown, a single boss may attack next.");
        }

        private BossEnemy CreateStubBoss(string name)
        {
            var go = Track(new GameObject(name));
            go.AddComponent<NavMeshAgent>();
            go.AddComponent<CapsuleCollider>();
            go.AddComponent<HealthComponent>();
            return go.AddComponent<BossEnemy>();
        }
    }
}
