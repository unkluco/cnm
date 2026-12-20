using System.Collections;
using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Director;
using LightSouls.Combat.Enemies;
using LightSouls.Common;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.TestTools;

namespace LightSouls.Stability.Tests
{
    public class CombatDirectorSoakPlayTests
    {
        private readonly List<GameObject> _created = new List<GameObject>();
        private NavMeshData _navData;
        private NavMeshDataInstance _navInstance;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            for (int i = 0; i < _created.Count; i++)
            {
                if (_created[i] != null)
                {
                    Object.Destroy(_created[i]);
                }
            }
            _created.Clear();

            var bullets = Object.FindObjectsByType<GameObject>(FindObjectsSortMode.None);
            for (int i = 0; i < bullets.Length; i++)
            {
                if (bullets[i] != null && bullets[i].name == "Enemy_Bullet")
                {
                    Object.Destroy(bullets[i]);
                }
            }

            if (_navInstance.valid)
            {
                _navInstance.Remove();
                _navInstance = default;
            }
            if (_navData != null)
            {
                Object.Destroy(_navData);
                _navData = null;
            }

            yield return null;
        }

        private GameObject Track(GameObject go)
        {
            _created.Add(go);
            return go;
        }

        private void BuildArenaNavMesh(GameObject floor)
        {
            Physics.SyncTransforms();
            var sources = new List<NavMeshBuildSource>();
            NavMeshBuilder.CollectSources(
                floor.transform,
                1 << 8,
                NavMeshCollectGeometry.PhysicsColliders,
                0,
                new List<NavMeshBuildMarkup>(),
                sources);

            _navData = NavMeshBuilder.BuildNavMeshData(
                NavMesh.GetSettingsByID(0),
                sources,
                new Bounds(Vector3.up, new Vector3(30f, 6f, 30f)),
                Vector3.zero,
                Quaternion.identity);

            Assert.NotNull(_navData, "Failed to build runtime NavMeshData for soak arena.");
            _navInstance = NavMesh.AddNavMeshData(_navData);
            Assert.IsTrue(_navInstance.valid, "NavMeshDataInstance must be valid.");
        }

        private static Vector3 SampleWalkable(Vector3 desired)
        {
            Assert.IsTrue(
                NavMesh.SamplePosition(desired, out NavMeshHit hit, 2.5f, NavMesh.AllAreas),
                "Could not sample walkable NavMesh point near " + desired);
            return hit.position;
        }

        private DirectedEnemyAdapter SpawnEnemy<T>(string name, Vector3 desiredPos, CombatDirector director) where T : EnemyBase
        {
            Vector3 spawnPos = SampleWalkable(desiredPos);
            var go = Track(new GameObject(name));
            go.transform.position = spawnPos;

            go.AddComponent<T>();
            var agent = go.GetComponent<NavMeshAgent>();
            if (agent != null)
            {
                agent.Warp(spawnPos);
            }

            var adapter = go.AddComponent<DirectedEnemyAdapter>();
            adapter.SetDirector(director);
            return adapter;
        }

        private static DirectedEnemyAdapter FindActiveTokenHolder(DirectedEnemyAdapter[] adapters)
        {
            for (int i = 0; i < adapters.Length; i++)
            {
                DirectedEnemyAdapter adapter = adapters[i];
                if (adapter == null || !adapter.isActiveAndEnabled) continue;
                if (adapter.Enemy == null || adapter.Enemy.IsDead) continue;
                if (adapter.HasToken) return adapter;
            }
            return null;
        }

        [UnityTest]
        public IEnumerator SixEnemiesWithDynamicCarvingObstacleRespectTokenBudgetAndRevocation()
        {
            // Uses NavMeshBuilder directly because LightSouls.Stability.Tests.asmdef does not reference Unity.AI.Navigation.
            var floor = Track(GameObject.CreatePrimitive(PrimitiveType.Plane));
            floor.name = "SoakArenaFloor";
            floor.layer = 8;
            floor.transform.position = Vector3.zero;
            floor.transform.localScale = new Vector3(2.4f, 1f, 2.4f); // 24x24m
            BuildArenaNavMesh(floor);

            var playerGo = Track(new GameObject("Player"));
            playerGo.tag = "Player";
            playerGo.layer = 6;
            playerGo.transform.position = SampleWalkable(Vector3.zero);
            var playerCol = playerGo.AddComponent<CapsuleCollider>();
            playerCol.height = 1.8f;
            playerCol.radius = 0.4f;
            playerCol.center = Vector3.up * 0.9f;
            var playerHealth = playerGo.AddComponent<HealthComponent>();
            playerHealth.ScaleMaximum(100f);

            var config = new CombatDirectorConfig
            {
                MaxTokenBudget = 2,
                DefaultLeaseSeconds = 1.2f,
                UnitCooldownSeconds = 0.5f,
                InnerRingRadius = 2.2f,
                OuterRingRadius = 4.2f,
                SlotCount = 8,
                StallTimeoutSeconds = 0.6f,
                ObstacleLayerMask = 1 << 8
            };

            var directorGo = Track(new GameObject("CombatDirector"));
            var director = directorGo.AddComponent<CombatDirector>();
            director.SetConfig(config);
            director.SetTarget(playerGo.transform);

            var wall = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            wall.name = "DynamicCarvingWall";
            wall.layer = 8;
            wall.transform.position = new Vector3(0f, 1f, 2.0f);
            wall.transform.localScale = new Vector3(5.0f, 2.0f, 0.5f);
            var obstacle = wall.AddComponent<NavMeshObstacle>();
            obstacle.shape = NavMeshObstacleShape.Box;
            obstacle.size = Vector3.one;
            obstacle.carving = true;
            wall.SetActive(false);

            var adapters = new DirectedEnemyAdapter[6];
            adapters[0] = SpawnEnemy<MeleeEnemy>("Melee_0", new Vector3(0f, 0f, 4.5f), director);
            adapters[1] = SpawnEnemy<MeleeEnemy>("Melee_1", new Vector3(3.5f, 0f, 0f), director);
            adapters[2] = SpawnEnemy<MeleeEnemy>("Melee_2", new Vector3(-3.5f, 0f, 0f), director);
            adapters[3] = SpawnEnemy<MeleeEnemy>("Melee_3", new Vector3(0f, 0f, -4.0f), director);
            adapters[4] = SpawnEnemy<RangedEnemy>("Ranged_0", new Vector3(4.5f, 0f, 4.5f), director);
            adapters[5] = SpawnEnemy<RangedEnemy>("Ranged_1", new Vector3(-4.5f, 0f, -4.5f), director);

            // Allow Start() and initial CombatDirector tick to grant first tokens.
            yield return null;
            yield return null;

            Assert.AreEqual(6, director.RegisteredCount);

            bool didStun = false;
            bool didKill = false;
            const int totalFrames = 120;

            for (int frame = 0; frame < totalFrames; frame++)
            {
                if (frame == 20 || frame == 90)
                {
                    wall.SetActive(true);
                }
                else if (frame == 55)
                {
                    wall.SetActive(false);
                }

                if (!didStun && frame >= 30)
                {
                    DirectedEnemyAdapter holder = FindActiveTokenHolder(adapters);
                    if (holder != null)
                    {
                        bool stunned = holder.Enemy.TryStun(0.8f, out float applied);
                        Assert.IsTrue(stunned && applied > 0f, "Active token holder should accept stun.");
                        Assert.IsFalse(holder.HasToken, "Stun must immediately revoke active token on adapter.");
                        Assert.IsFalse(director.TokenPool.HasActiveToken(holder.AgentId), "Stun must immediately revoke active token in pool.");
                        didStun = true;
                    }
                }

                if (didStun && !didKill && frame >= 65)
                {
                    DirectedEnemyAdapter doomed = FindActiveTokenHolder(adapters);
                    if (doomed != null)
                    {
                        int doomedId = doomed.AgentId;
                        doomed.Enemy.TakeDamage(new DamageInfo
                        {
                            Amount = 9999f,
                            Source = playerGo,
                            HitPoint = doomed.transform.position
                        });
                        Assert.IsTrue(doomed.Enemy.IsDead, "Lethal damage must kill enemy.");
                        Assert.IsFalse(doomed.HasToken, "Death must immediately revoke active token on adapter.");
                        Assert.IsFalse(director.TokenPool.HasActiveToken(doomedId), "Death must immediately revoke active token in pool.");
                        didKill = true;
                    }
                }

                Assert.LessOrEqual(director.UsedTokenBudget, config.MaxTokenBudget, "Token budget exceeded on frame " + frame);
                Assert.LessOrEqual(director.MaxObservedLeaseAgeSeconds, config.DefaultLeaseSeconds + 0.5f, "Max lease age exceeded on frame " + frame);

                yield return null;
            }

            Assert.IsTrue(didStun, "Expected to stun an active token holder during soak.");
            Assert.IsTrue(didKill, "Expected to kill an active token holder during soak.");
            Assert.GreaterOrEqual(director.TotalTokensGranted, 3, "Expected at least 3 token grants across soak.");
            Assert.GreaterOrEqual(director.DistinctAgentsGrantedCount, 2, "Expected tokens distributed across at least 2 distinct agents.");
            Assert.GreaterOrEqual(director.TotalTokensRevoked, 2, "Expected stun and death to increment revocation counter.");
        }
    }
}
