using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Bosses;
using LightSouls.Common;
using LightSouls.MapGeneration.Hazards;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AI;

namespace LightSouls.MapGeneration.Tests
{
    public sealed class DestructibleArenaPropsTests
    {
        private readonly List<GameObject> _created = new List<GameObject>();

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
        }

        private GameObject Track(GameObject go)
        {
            _created.Add(go);
            return go;
        }

        [Test]
        public void ComputeSafePillarPositions_EnforcesWallInsetSpawnClearanceAndCenterCorridor()
        {
            var bounds = new Bounds(new Vector3(0f, 1.5f, 0f), new Vector3(24f, 4f, 24f));
            Vector3 bossSpawn = Vector3.zero;
            Vector3 playerSpawn = new Vector3(0f, 0f, -6f);

            List<Vector3> positions = DestructibleArenaPillar.ComputeSafePillarPositions(bounds, 0f, bossSpawn, playerSpawn, 4);
            Assert.That(positions.Count, Is.InRange(2, 4));

            for (int i = 0; i < positions.Count; i++)
            {
                Vector3 p = positions[i];
                Assert.GreaterOrEqual(p.x, bounds.min.x + 2.2f - 0.01f);
                Assert.LessOrEqual(p.x, bounds.max.x - 2.2f + 0.01f);
                Assert.GreaterOrEqual(p.z, bounds.min.z + 2.2f - 0.01f);
                Assert.LessOrEqual(p.z, bounds.max.z - 2.2f + 0.01f);
                Assert.GreaterOrEqual(Mathf.Abs(p.x - bounds.center.x), 2.6f - 0.01f, "Center corridor must remain clear.");
                Assert.GreaterOrEqual(Vector3.Distance(p, bossSpawn), 4.8f - 0.01f, "Boss spawn clearance violated.");
                Assert.GreaterOrEqual(Vector3.Distance(p, playerSpawn), 3.2f - 0.01f, "Player spawn clearance violated.");
            }
        }

        [Test]
        public void DestructibleArenaPillar_ShatterByCharge_DisablesBlockersDropsCrystalAndStaggersBoss()
        {
            DestructibleArenaPillar pillar = DestructibleArenaPillar.CreateProcedural(new Vector3(4f, 0f, 4f));
            Track(pillar.gameObject);

            Assert.AreEqual(8, pillar.gameObject.layer, "Intact pillars must sit on Environment layer 8 to block projectiles.");
            Assert.IsTrue(pillar.PillarCollider.enabled);
            Assert.IsTrue(pillar.Obstacle.enabled);
            Assert.IsTrue(pillar.Obstacle.carving);

            var bossGo = Track(new GameObject("ChargeTestBoss"));
            bossGo.AddComponent<NavMeshAgent>();
            bossGo.AddComponent<CapsuleCollider>();
            bossGo.AddComponent<HealthComponent>();
            var boss = bossGo.AddComponent<BossEnemy>();

            int chargeEvents = 0;
            int crystalEvents = 0;
            pillar.ShatteredByCharge += (p, charger) =>
            {
                chargeEvents++;
                boss.ApplyArenaStagger(p.StaggerDurationOnCharge, 1.35f);
            };
            pillar.SoulCrystalCollected += (_, __) => crystalEvents++;

            Assert.IsTrue(pillar.TryShatterByCharge(bossGo, Vector3.forward));
            Assert.IsFalse(pillar.TryShatterByCharge(bossGo, Vector3.forward), "Second shatter must be ignored.");
            Assert.AreEqual(1, chargeEvents);
            Assert.IsTrue(pillar.IsShattered);
            Assert.IsFalse(pillar.PillarCollider.enabled, "Ghost collider must be disabled immediately on shatter.");
            Assert.IsFalse(pillar.Obstacle.carving, "NavMesh carving must stop immediately on shatter.");
            Assert.IsFalse(pillar.Obstacle.enabled);
            Assert.IsTrue(boss.IsArenaStaggered, "Boss should be staggered after charging through a pillar.");

            Assert.NotNull(pillar.SpawnedCrystal);
            Track(pillar.SpawnedCrystal);
            var pickup = pillar.SpawnedCrystal.GetComponent<ArenaSoulCrystalPickup>();
            Assert.NotNull(pickup);
            Assert.IsTrue(pickup.Collect(bossGo));
            Assert.IsFalse(pickup.Collect(bossGo));
            Assert.AreEqual(1, crystalEvents);
        }

        [Test]
        public void TacticalBarrelDisplacer_StopsSafelyBeforeWall_WithoutTunneling()
        {
            var wall = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            wall.name = "ArenaWall";
            wall.layer = 8;
            wall.transform.position = new Vector3(4f, 1.5f, 0f);
            wall.transform.localScale = new Vector3(0.6f, 3f, 6f);

            var barrelGo = Track(GameObject.CreatePrimitive(PrimitiveType.Cylinder));
            barrelGo.transform.position = new Vector3(0f, 0.55f, 0f);
            var hazard = barrelGo.AddComponent<ExplosiveBarrelHazard>();
            var displacer = hazard.GetOrAddDisplacer();
            Physics.SyncTransforms();

            Assert.IsTrue(displacer.PushFrom(new Vector3(-2f, 0f, 0f), distance: 10f, speed: 20f));
            for (int i = 0; i < 40 && displacer.IsSliding; i++)
            {
                displacer.StepSlide(0.05f);
            }

            Assert.IsFalse(displacer.IsSliding);
            Assert.IsTrue(displacer.StoppedByWall, "Barrel must report wall clamp stop.");
            Assert.Less(barrelGo.transform.position.x, wall.transform.position.x - 0.5f, "Barrel must never tunnel past the wall.");
            Assert.IsFalse(hazard.IsDead, "Hitting a wall alone should not detonate the barrel.");
        }

        [Test]
        public void TacticalBarrelDisplacer_DetonatesOnEnemyImpact_AndChainIgnitesNeighbor()
        {
            var enemyGo = Track(GameObject.CreatePrimitive(PrimitiveType.Capsule));
            enemyGo.name = "TargetEnemy";
            enemyGo.layer = 7;
            enemyGo.transform.position = new Vector3(3.2f, 1f, 0f);
            var enemyHp = enemyGo.AddComponent<HealthComponent>();

            var primaryGo = Track(GameObject.CreatePrimitive(PrimitiveType.Cylinder));
            primaryGo.transform.position = new Vector3(0f, 0.55f, 0f);
            var primaryBarrel = primaryGo.AddComponent<ExplosiveBarrelHazard>();
            var displacer = primaryBarrel.GetOrAddDisplacer();

            var neighborGo = Track(GameObject.CreatePrimitive(PrimitiveType.Cylinder));
            neighborGo.transform.position = new Vector3(4.5f, 0.55f, 0.8f);
            var neighborBarrel = neighborGo.AddComponent<ExplosiveBarrelHazard>();
            Physics.SyncTransforms();

            Assert.IsTrue(displacer.TryBeginSlide(Vector3.right, distance: 8f, speed: 20f));
            for (int i = 0; i < 30 && displacer.IsSliding; i++)
            {
                displacer.StepSlide(0.05f);
            }

            Assert.IsTrue(displacer.TriggeredEnemyImpact);
            Assert.IsTrue(primaryBarrel.IsDead);
            Assert.Greater(primaryBarrel.LastExplosionDamage, 40f, "Tactical slide impact should boost explosion damage.");
            Assert.Less(enemyHp.CurrentHealth, enemyHp.MaxHealth, "Enemy must take damage from the barrel impact explosion.");
            Assert.AreEqual(ExplosiveBarrelHazard.BarrelState.Ignited, neighborBarrel.State, "Neighbor barrel should chain-ignite.");
        }
    }
}
