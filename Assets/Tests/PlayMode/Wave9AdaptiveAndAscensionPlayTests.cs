using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using LightSouls.Combat;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Director;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Juice;
using LightSouls.Combat.UI;
using LightSouls.Common;
using LightSouls.Game;
using LightSouls.Game.Gameplay;
using LightSouls.MapGeneration;
using LightSouls.MapGeneration.Hazards;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LightSouls.Stability.Tests
{
    public sealed class Wave9AdaptiveAndAscensionPlayTests
    {
        private static PlayerController Player() => Object.FindAnyObjectByType<PlayerController>();

        private static IEnumerator WaitFor(Func<bool> ready, string message, float max = 20f)
        {
            float until = Time.realtimeSinceStartup + max;
            while (!ready() && Time.realtimeSinceStartup < until) yield return null;
            Assert.IsTrue(ready(), message);
        }

        private static IEnumerator LoadDungeon()
        {
            Time.timeScale = 1f;
            yield return SceneManager.LoadSceneAsync(SceneNames.Game);
            yield return WaitFor(() => Player() != null && Object.FindAnyObjectByType<DungeonGenerator>()?.IsGenerated == true,
                "Dungeon did not finish generating.", 35f);
            yield return null;
        }

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            Time.timeScale = 1f;
            AscensionRunState.Reset();
            PlayerHabitProfiler.RunInstance.Reset();
            RunState.Reset();
            yield return SceneManager.LoadSceneAsync(SceneNames.MainMenu);
        }

        [UnityTest]
        public IEnumerator AdaptedBoss_ShowsTraitOnHud_AndPillarChargeStaggerRefillsSoulLight()
        {
            RunState.Reset();
            AscensionRunState.StartRun(seed: 202609, startingFloor: 2);
            PlayerHabitProfiler.RunInstance.Reset();
            for (int i = 0; i < 8; i++)
            {
                PlayerHabitProfiler.RunInstance.RecordElementalUse(CombatVfxElement.Ember, Time.time + i * 0.01f);
                PlayerHabitProfiler.RunInstance.RecordAttack(isRanged: false, Time.time + i * 0.01f);
            }

            yield return LoadDungeon();
            var generator = Object.FindAnyObjectByType<DungeonGenerator>();
            var spawner = Object.FindAnyObjectByType<EnemySpawner>();
            var player = Player();
            player.SetInputActive(false);

            var exitRoom = generator.SpawnedRooms.Single(r => r.RoomType == RoomType.Exit);
            Assert.IsTrue(exitRoom.LifecycleController.EnterCombat());
            yield return null;

            BossEnemy boss = spawner.ActiveBoss;
            Assert.NotNull(boss);
            Assert.IsTrue(boss.HasAdaptation, "Ascension floor 2 boss should adapt to dominant Ember habit.");
            Assert.AreEqual(BossAdaptationTraitId.AshCarapace, boss.ActiveAdaptation.Id);

            BossEncounterHud hud = Object.FindAnyObjectByType<BossEncounterHud>();
            Assert.NotNull(hud);
            Assert.IsTrue(hud.IsAdaptationBannerVisible, "BossEncounterHud must display the adaptation banner.");
            Assert.IsTrue(hud.AdaptationBannerText.Contains(boss.ActiveAdaptation.GetLocalizedName()));

            BossArenaDressing dressing = exitRoom.GetComponent<BossArenaDressing>();
            Assert.NotNull(dressing);
            Assert.That(dressing.ActivePillars.Count, Is.InRange(2, 4), "Boss arena must spawn 2-4 destructible pillars.");

            DestructibleArenaPillar pillar = dressing.ActivePillars[0];
            Assert.IsTrue(pillar.PillarCollider.enabled);
            Assert.IsTrue(pillar.Obstacle.enabled);

            // Drain player Soul Light so crystal pickup restoration is observable.
            SoulLightController soul = SoulLightController.GetOrAdd(player.gameObject);
            Assert.NotNull(soul);
            soul.TryBeginBulletTime(ignoreCombatLock: true);
            soul.EndBulletTime();

            Assert.IsTrue(pillar.TryShatterByCharge(boss.gameObject, Vector3.forward));
            yield return null;

            Assert.IsFalse(pillar.PillarCollider.enabled);
            Assert.IsFalse(pillar.Obstacle.enabled);
            Assert.IsTrue(boss.IsArenaStaggered, "Boss must be staggered when shattering a pillar via charge.");
            Assert.NotNull(pillar.SpawnedCrystal);

            var pickup = pillar.SpawnedCrystal.GetComponent<ArenaSoulCrystalPickup>();
            Assert.NotNull(pickup);
            Assert.IsTrue(pickup.Collect(player.gameObject));
            Assert.AreEqual(SoulLightController.MaxSoulLight, soul.CurrentSoulLight, 0.1f);
        }

        [UnityTest]
        public IEnumerator DualBossEncore_Floor5_ScalesHpSyncsTokens_AndOpensDraftAfterBothFall()
        {
            RunState.Reset();
            AscensionRunState.StartRun(seed: 55005, startingFloor: 5);
            Assert.IsTrue(AscensionRunState.IsCurrentFloorDualBoss);

            yield return LoadDungeon();
            var generator = Object.FindAnyObjectByType<DungeonGenerator>();
            var bootstrap = Object.FindAnyObjectByType<GameBootstrap>();
            var player = Player();
            player.SetInputActive(false);

            var exitRoom = generator.SpawnedRooms.Single(r => r.RoomType == RoomType.Exit);
            Assert.IsTrue(exitRoom.LifecycleController.EnterCombat());
            yield return null;

            AscensionTowerController tower = bootstrap.AscensionController;
            Assert.NotNull(tower);
            Assert.AreEqual(2, tower.AliveDualBossCount, "Floor 5 Dual-Boss Encore must spawn exactly 2 bosses.");

            BossEnemy bossA = tower.ActiveDualBosses[0];
            BossEnemy bossB = tower.ActiveDualBosses[1];
            Assert.AreNotEqual(bossA.Kind, bossB.Kind);
            Assert.AreEqual(bossA.Definition.Health * 0.65f, bossA.MaxHealth, 1.5f);
            Assert.AreEqual(bossB.Definition.Health * 0.65f, bossB.MaxHealth, 1.5f);

            BossEncounterHud[] huds = Object.FindObjectsByType<BossEncounterHud>();
            Assert.AreEqual(2, huds.Length);
            Assert.Greater(Mathf.Abs(huds[0].PanelAnchoredY - huds[1].PanelAnchoredY), 80f);

            CombatDirector director = exitRoom.GetComponent<CombatDirector>();
            Assert.NotNull(director);
            Assert.IsTrue(director.IsDualBossSyncActive);
            director.TickDirector(Time.time + 0.5f, 0.2f);
            int grantedBossTokens = 0;
            foreach (DirectedEnemyAdapter adapter in director.RegisteredAdapters)
            {
                if (adapter != null && adapter.Boss != null && adapter.HasToken) grantedBossTokens++;
            }
            Assert.LessOrEqual(grantedBossTokens, 1, "Dual-boss token sync must never grant both bosses tokens simultaneously.");

            // Killing only the first boss must NOT clear the floor or open the draft.
            bossA.TakeDamage(new DamageInfo(bossA.MaxHealth * 4f, player.gameObject, bossA.transform.position));
            yield return null;
            Assert.AreEqual(1, tower.AliveDualBossCount);
            Assert.AreNotEqual(RoomLifecycleState.Cleared, exitRoom.LifecycleController.State);

            // Killing the second boss clears the floor and opens the between-floor Mutator Draft.
            bossB.TakeDamage(new DamageInfo(bossB.MaxHealth * 4f, player.gameObject, bossB.transform.position));
            yield return null;
            Assert.AreEqual(RoomLifecycleState.Cleared, exitRoom.LifecycleController.State);
            Assert.NotNull(tower.ActiveOverlay);
            Assert.IsTrue(tower.ActiveOverlay.IsOpen);
            Assert.AreEqual(2, tower.ActiveOverlay.RenderedCardCount);
            Assert.Greater(AscensionRunState.TotalScore, 0);
        }

        [UnityTest]
        public IEnumerator TacticalBarrel_SlidesIntoEnemy_AndStopsSafelyAtWall()
        {
            var wall = new GameObject("Wave9Wall");
            wall.layer = 8;
            var wallCol = wall.AddComponent<BoxCollider>();
            wallCol.size = new Vector3(0.5f, 3f, 6f);
            wall.transform.position = new Vector3(4.5f, 1.5f, 0f);

            var barrelA = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            barrelA.transform.position = new Vector3(0f, 0.55f, 0f);
            var hazardA = barrelA.AddComponent<ExplosiveBarrelHazard>();
            var displacerA = hazardA.GetOrAddDisplacer();

            var enemy = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            enemy.layer = 7;
            enemy.transform.position = new Vector3(2.8f, 1f, 12.0f);
            var enemyHp = enemy.AddComponent<HealthComponent>();

            var barrelB = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            barrelB.transform.position = new Vector3(0f, 0.55f, 12.0f);
            var hazardB = barrelB.AddComponent<ExplosiveBarrelHazard>();
            var displacerB = hazardB.GetOrAddDisplacer();
            Physics.SyncTransforms();

            Assert.IsTrue(displacerA.PushFrom(new Vector3(-1f, 0f, 0f), 10f, 20f));
            Assert.IsTrue(displacerB.TryBeginSlide(Vector3.right, 8f, 20f));

            float end = Time.realtimeSinceStartup + 2f;
            while ((displacerA.IsSliding || displacerB.IsSliding) && Time.realtimeSinceStartup < end)
            {
                yield return new WaitForFixedUpdate();
            }

            Assert.IsTrue(displacerA.StoppedByWall);
            Assert.Less(barrelA.transform.position.x, wall.transform.position.x - 0.5f);
            Assert.IsTrue(displacerB.TriggeredEnemyImpact);
            Assert.IsTrue(hazardB.IsDead);
            Assert.Less(enemyHp.CurrentHealth, enemyHp.MaxHealth);

            Object.Destroy(wall);
            Object.Destroy(barrelA);
            Object.Destroy(barrelB);
            Object.Destroy(enemy);
        }
    }
}
