using System;
using System.Collections;
using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Enemies;
using LightSouls.Combat.Juice;
using LightSouls.Combat.Runes;
using LightSouls.Combat.Stats;
using LightSouls.Common;
using LightSouls.Game;
using LightSouls.Game.Gameplay;
using LightSouls.MapGeneration;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LightSouls.Stability.Tests
{
    public sealed class SignatureGameplayPlayTests
    {
        private readonly List<string> _exceptions = new List<string>();

        private void HandleLog(string condition, string stackTrace, LogType type)
        {
            if (type == LogType.Exception)
            {
                _exceptions.Add(condition);
            }
        }

        private static IEnumerator WaitFor(Func<bool> ready, string message, float maxSeconds = 20f)
        {
            float until = Time.realtimeSinceStartup + maxSeconds;
            while (!ready() && Time.realtimeSinceStartup < until)
            {
                yield return null;
            }
            Assert.IsTrue(ready(), message);
        }

        private static IEnumerator LoadDungeon()
        {
            Time.timeScale = 1f;
            RunState.Reset();
            RunPactState.Reset();
            yield return SceneManager.LoadSceneAsync(SceneNames.Game);
            yield return WaitFor(
                () => Object.FindAnyObjectByType<PlayerController>() != null &&
                      Object.FindAnyObjectByType<DungeonGenerator>() != null &&
                      Object.FindAnyObjectByType<DungeonGenerator>().IsGenerated,
                "Game scene and dungeon did not finish loading.", 35f);
            yield return null;
        }

        [SetUp]
        public void SetUp()
        {
            _exceptions.Clear();
            Application.logMessageReceived += HandleLog;
        }

        [TearDown]
        public void TearDown()
        {
            Application.logMessageReceived -= HandleLog;
            Time.timeScale = 1f;
            Time.fixedDeltaTime = 0.02f;
            TerrainReactionRegistry.Clear();
            ElementalReactionResolver.ResetState();
            RuneResonanceTracker.ResetState();
            RunPactState.Reset();
            RunState.Reset();
        }

        [UnityTest]
        public IEnumerator SoulLightBulletTime_SlowsAndAlwaysRestoresTimeScale()
        {
            yield return LoadDungeon();
            PlayerController player = Object.FindAnyObjectByType<PlayerController>();
            Assert.IsNotNull(player);
            player.SetInputActive(false);

            SoulLightController soul = SoulLightController.GetOrAdd(player.gameObject);
            soul.AddSoulLight(100f);

            // 1. Begin -> slows to 0.35f; End -> restores to 1f.
            Assert.IsTrue(soul.TryBeginBulletTime(ignoreCombatLock: true));
            Assert.IsTrue(soul.IsBulletTimeActive);
            Assert.AreEqual(SoulLightController.BulletTimeScale, Time.timeScale, 1e-3f);
            soul.EndBulletTime();
            Assert.IsFalse(soul.IsBulletTimeActive);
            Assert.AreEqual(1f, Time.timeScale, 1e-3f);

            // 2. Expiry restores 1f.
            soul.AddSoulLight(100f);
            Assert.IsTrue(soul.TryBeginBulletTime(ignoreCombatLock: true));
            soul.Tick(SoulLightController.MaxBulletTimeDuration + 0.1f);
            Assert.IsFalse(soul.IsBulletTimeActive);
            Assert.AreEqual(1f, Time.timeScale, 1e-3f);

            // 3. Pause + Resume restores 1f cleanly without clobbering 0f during pause.
            soul.AddSoulLight(100f);
            Assert.IsTrue(soul.TryBeginBulletTime(ignoreCombatLock: true));
            Time.timeScale = 0f;
            soul.Tick(0.05f);
            Assert.IsFalse(soul.IsBulletTimeActive);
            Assert.AreEqual(0f, Time.timeScale, 1e-4f);
            Time.timeScale = SoulLightController.BulletTimeScale;
            soul.Tick(0.05f);
            Assert.AreEqual(1f, Time.timeScale, 1e-3f);

            // 4. Weapon swap / End path restores 1f.
            soul.AddSoulLight(100f);
            Assert.IsTrue(soul.TryBeginBulletTime(ignoreCombatLock: true));
            if (player.Combat != null)
            {
                player.Combat.SwitchWeapon();
            }
            soul.EndBulletTime();
            Assert.AreEqual(1f, Time.timeScale, 1e-3f);

            yield return null;
            Assert.IsEmpty(_exceptions, "Unexpected exceptions:\n" + string.Join("\n", _exceptions));
        }

        [UnityTest]
        public IEnumerator PerfectInkAndBossRuneClash_InterruptsStaggersExposesAndAddsSoulLight()
        {
            yield return LoadDungeon();
            PlayerController player = Object.FindAnyObjectByType<PlayerController>();
            DungeonGenerator generator = Object.FindAnyObjectByType<DungeonGenerator>();
            EnemySpawner spawner = Object.FindAnyObjectByType<EnemySpawner>();
            Assert.IsNotNull(player);
            Assert.IsNotNull(generator);
            Assert.IsNotNull(spawner);
            player.SetInputActive(false);

            // Perfect Ink threshold verification at 0.95.
            PerfectInkResult ink = PerfectInkEvaluator.Evaluate(0.95f);
            Assert.IsTrue(ink.IsPerfect);
            Assert.AreEqual(PerfectInkEvaluator.DamageMultiplier, ink.DamageMultiplier, 1e-3f);
            Assert.Greater(ink.SoulLightGain, 0f);

            RoomModule exitRoom = null;
            for (int i = 0; i < generator.SpawnedRooms.Count; i++)
            {
                RoomModule candidate = generator.SpawnedRooms[i];
                if (candidate != null && candidate.RoomType == RoomType.Exit)
                {
                    exitRoom = candidate;
                    break;
                }
            }
            Assert.IsNotNull(exitRoom);
            Assert.IsTrue(exitRoom.LifecycleController.EnterCombat());
            yield return null;

            BossEnemy boss = spawner.ActiveBoss;
            Assert.IsNotNull(boss);
            SoulLightController soul = SoulLightController.GetOrAdd(player.gameObject);
            soul.AddSoulLight(0f);
            float soulBefore = soul.CurrentSoulLight;

            boss.OpenClashWindow(RuneGlyph.Slash, 2.0f);
            Assert.IsTrue(RuneClashController.HasActiveClashWindow(out BossEnemy foundBoss, out RuneGlyph glyph, out _));
            Assert.AreSame(boss, foundBoss);
            Assert.AreEqual(RuneGlyph.Slash, glyph);

            Assert.IsTrue(RuneClashController.TryResolveClash(RuneGlyph.Slash, player.gameObject, out BossEnemy clashed, out _));
            Assert.AreSame(boss, clashed);
            Assert.IsTrue(boss.IsClashStaggered);
            Assert.Greater(soul.CurrentSoulLight, soulBefore);

            // Confirm exposed multiplier increases incoming damage cleanly (~1.25x).
            float hpBefore = boss.CurrentHealth;
            boss.TakeDamage(new DamageInfo(40f, player.gameObject, boss.transform.position));
            float dealt = hpBefore - boss.CurrentHealth;
            Assert.Greater(dealt, 45f, $"Expected exposed damage > 45 (1.25x of 40), got {dealt}");

            // Confirm warnings cleared.
            ArcaneTelegraph[] telegraphs = Object.FindObjectsByType<ArcaneTelegraph>(FindObjectsSortMode.None);
            for (int i = 0; i < telegraphs.Length; i++)
            {
                if (telegraphs[i] != null && telegraphs[i].name == "BossWarning_" + boss.Kind)
                {
                    Assert.IsFalse(telegraphs[i].IsVisible);
                }
            }

            Time.timeScale = 1f;
            yield return null;
            Assert.IsEmpty(_exceptions, "Unexpected exceptions:\n" + string.Join("\n", _exceptions));
        }

        [UnityTest]
        public IEnumerator TerrainReactionsWallSlamThermalShatterAndResonance_ExecuteCleanly()
        {
            yield return LoadDungeon();
            PlayerController player = Object.FindAnyObjectByType<PlayerController>();
            Assert.IsNotNull(player);

            // 1. TerrainReactionRegistry zone query.
            Bounds waterBounds = new Bounds(player.transform.position, new Vector3(6f, 2f, 6f));
            TerrainReactionRegistry.Register(901, TerrainReactionKind.Water, waterBounds);
            Assert.IsTrue(TerrainReactionRegistry.IsPointIn(player.transform.position, TerrainReactionKind.Water));
            TerrainReactionRegistry.Unregister(901);
            Assert.IsFalse(TerrainReactionRegistry.IsPointIn(player.transform.position, TerrainReactionKind.Water));

            // 2. 2-Stroke Resonance (Pull -> Burn = VortexCremation).
            var pullSkill = new RuneSkill(RuneGlyph.Vortex, "Vortex", RuneForm.Nova, 3f, 1f, 1f, 2f, 0f, 0, 0f, 0, RuneEffect.Pull, 1f, 1f);
            var burnSkill = new RuneSkill(RuneGlyph.Flame, "Flame", RuneForm.Nova, 3f, 1f, 1f, 2f, 0f, 0, 0f, 0, RuneEffect.Burn, 1f, 1f);
            Assert.IsFalse(RuneResonanceTracker.EvaluateAndRecord(player.gameObject, pullSkill, Time.time, out _));
            Assert.IsTrue(RuneResonanceTracker.EvaluateAndRecord(player.gameObject, burnSkill, Time.time + 0.5f, out RuneResonanceResult res));
            Assert.AreEqual(RuneResonanceKind.VortexCremation, res.Kind);

            // 3. Wall Slam & Thermal Shatter on a live enemy in combat.
            DungeonGenerator generator = Object.FindAnyObjectByType<DungeonGenerator>();
            EnemySpawner spawner = Object.FindAnyObjectByType<EnemySpawner>();
            RoomModule exitRoom = null;
            for (int i = 0; i < generator.SpawnedRooms.Count; i++)
            {
                RoomModule r = generator.SpawnedRooms[i];
                if (r != null && r.RoomType == RoomType.Exit)
                {
                    exitRoom = r;
                    break;
                }
            }
            Assert.IsNotNull(exitRoom);
            Assert.IsTrue(exitRoom.LifecycleController.EnterCombat());
            yield return null;

            BossEnemy target = spawner.ActiveBoss;
            Assert.IsNotNull(target);

            Assert.IsTrue(ElementalReactionResolver.TryTriggerWallSlam(
                player.gameObject, target, target.transform.position, true, 20f, out float bonus));
            Assert.Greater(bonus, 0f);

            StatusEffectReceiver receiver = StatusEffectReceiver.GetOrAdd(target.gameObject);
            receiver.ApplyFreeze(2.0f);
            Assert.IsTrue(receiver.IsFrozen);
            Assert.IsTrue(ElementalReactionResolver.TryTriggerThermalShatter(
                player.gameObject, target.gameObject, 20f, out _));
            Assert.IsFalse(receiver.IsFrozen);

            yield return null;
            Assert.IsEmpty(_exceptions, "Unexpected exceptions:\n" + string.Join("\n", _exceptions));
        }

        [UnityTest]
        public IEnumerator PactsObjectivesAndDualBossPortals_WorkEndToEnd()
        {
            yield return LoadDungeon();
            GameBootstrap bootstrap = Object.FindAnyObjectByType<GameBootstrap>();
            DungeonGenerator generator = Object.FindAnyObjectByType<DungeonGenerator>();
            EnemySpawner spawner = Object.FindAnyObjectByType<EnemySpawner>();
            PlayerController player = Object.FindAnyObjectByType<PlayerController>();
            Assert.IsNotNull(bootstrap);
            Assert.IsNotNull(generator);
            Assert.IsNotNull(spawner);
            Assert.IsNotNull(player);
            player.SetInputActive(false);

            // 1. Cursed Pact applies & resets cleanly on PlayerStats.
            PlayerStats stats = player.Stats;
            Assert.IsNotNull(stats);
            Assert.IsTrue(RunPactState.TryAddPact(CursedPactId.BloodInk));
            Assert.AreEqual(1.28f, stats.Get(StatType.DamageDealt), 1e-3f);
            RunPactState.Reset();
            Assert.AreEqual(1f, stats.Get(StatType.DamageDealt), 1e-3f);

            // 2. Dynamic Room Objective starts and completes cleanly.
            DynamicRoomObjectiveController objective = bootstrap.ObjectiveController;
            Assert.IsNotNull(objective);
            objective.Session.Start(RoomObjectiveKind.GreedChallenge);
            Assert.AreEqual(RoomObjectiveStatus.Active, objective.Session.Status);
            objective.CompleteRoomClear();
            Assert.AreEqual(RoomObjectiveKind.None, objective.Session.Kind);

            // 3. Defeating Boss opens Dual Boss Portals (Ember Return + Abyssal Depth).
            RoomModule exitRoom = null;
            for (int i = 0; i < generator.SpawnedRooms.Count; i++)
            {
                RoomModule r = generator.SpawnedRooms[i];
                if (r != null && r.RoomType == RoomType.Exit)
                {
                    exitRoom = r;
                    break;
                }
            }
            Assert.IsNotNull(exitRoom);
            Assert.IsTrue(exitRoom.LifecycleController.EnterCombat());
            yield return null;

            BossEnemy boss = spawner.ActiveBoss;
            Assert.IsNotNull(boss);
            boss.TakeDamage(new DamageInfo(boss.MaxHealth * 10f, player.gameObject, boss.transform.position));
            yield return null;

            Assert.IsTrue(bootstrap.IsExitPortalOpen, "Exit portal flag must be true after boss defeat.");
            Assert.IsTrue(bootstrap.HasDualPortalsOpen, "Dual boss portals must be open after boss defeat.");
            Assert.AreNotEqual(DepthCurseId.None, bootstrap.PendingAbyssCurse, "Abyssal portal must roll a valid depth curse.");

            yield return null;
            Assert.IsEmpty(_exceptions, "Unexpected exceptions:\n" + string.Join("\n", _exceptions));
        }
    }
}
