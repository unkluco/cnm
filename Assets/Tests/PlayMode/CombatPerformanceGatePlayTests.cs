using System;
using System.Collections;
using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Director;
using LightSouls.Combat.Enemies;
using LightSouls.Combat.Juice;
using LightSouls.Game;
using LightSouls.MapGeneration;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.Profiling;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LightSouls.Stability.Tests
{
    public class CombatPerformanceGatePlayTests
    {
        private readonly List<GameObject> _created = new List<GameObject>();
        private NavMeshData _navData;
        private NavMeshDataInstance _navInstance;

        [UnityTearDown]
        public IEnumerator TearDown()
        {
            for (int i = _created.Count - 1; i >= 0; i--)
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

            Time.timeScale = 1f;
            CombatJuiceSettings.ResetForTests();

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

            Assert.NotNull(_navData, "Failed to build runtime NavMeshData for perf gate arena.");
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

        private EnemyBase SpawnEnemy<T>(string name, Vector3 desiredPos) where T : EnemyBase
        {
            Vector3 spawnPos = SampleWalkable(desiredPos);
            var go = Track(new GameObject(name));
            go.transform.position = spawnPos;

            var enemy = go.AddComponent<T>();
            var agent = go.GetComponent<NavMeshAgent>();
            if (agent != null)
            {
                agent.Warp(spawnPos);
            }

            return enemy;
        }

        private GameObject CreatePlayer(Vector3 pos)
        {
            var playerGo = Track(new GameObject("Player"));
            playerGo.tag = "Player";
            playerGo.layer = 6;
            playerGo.transform.position = SampleWalkable(pos);
            var playerCol = playerGo.AddComponent<CapsuleCollider>();
            playerCol.height = 1.8f;
            playerCol.radius = 0.4f;
            playerCol.center = Vector3.up * 0.9f;
            var playerHealth = playerGo.AddComponent<HealthComponent>();
            playerHealth.ScaleMaximum(100f);
            return playerGo;
        }

        private (RoomLifecycleController lifecycle, RoomCombatDirectorBridge bridge) CreateRoomWithBridge(
            CombatDirectorConfig config,
            Transform target)
        {
            var roomGo = Track(new GameObject("CombatRoom"));
            var module = roomGo.AddComponent<RoomModule>();
            var lifecycle = roomGo.AddComponent<RoomLifecycleController>();
            module.Configure(
                RoomType.Combat,
                new Bounds(new Vector3(0f, 1.75f, 0f), new Vector3(24f, 4f, 24f)),
                null,
                null,
                new List<Transform>(),
                new List<Transform>(),
                null,
                null,
                lifecycle);
            lifecycle.Configure(module, null);
            lifecycle.InitializeLifecycle();

            var bridge = roomGo.AddComponent<RoomCombatDirectorBridge>();
            bridge.Bind(lifecycle, config, target);
            return (lifecycle, bridge);
        }

        [UnityTest]
        public IEnumerator RoomCombatDirectorBridge_AttachesEnemiesAndRevokesOnClear()
        {
            var floor = Track(GameObject.CreatePrimitive(PrimitiveType.Plane));
            floor.layer = 8;
            floor.transform.position = Vector3.zero;
            floor.transform.localScale = new Vector3(2.4f, 1f, 2.4f);
            BuildArenaNavMesh(floor);

            GameObject playerGo = CreatePlayer(Vector3.zero);
            var config = new CombatDirectorConfig
            {
                MaxTokenBudget = 2,
                DefaultLeaseSeconds = 1.5f,
                UnitCooldownSeconds = 0.4f,
                ObstacleLayerMask = 1 << 8
            };

            (RoomLifecycleController lifecycle, RoomCombatDirectorBridge bridge) =
                CreateRoomWithBridge(config, playerGo.transform);

            var enemies = new EnemyBase[]
            {
                SpawnEnemy<MeleeEnemy>("BridgeMelee_0", new Vector3(3f, 0f, 0f)),
                SpawnEnemy<MeleeEnemy>("BridgeMelee_1", new Vector3(-3f, 0f, 0f))
            };

            Assert.IsTrue(lifecycle.EnterCombat());
            Assert.NotNull(bridge.Director);
            Assert.IsTrue(bridge.Director.enabled);

            int firstAttach = bridge.AttachToRoomEnemies(enemies);
            int secondAttach = bridge.AttachToRoomEnemies(enemies);
            Assert.AreEqual(2, firstAttach);
            Assert.AreEqual(2, secondAttach);
            Assert.AreEqual(2, bridge.AttachedEnemyCount);
            Assert.AreEqual(1, enemies[0].GetComponents<DirectedEnemyAdapter>().Length);

            yield return null;
            yield return null;

            Assert.IsTrue(lifecycle.ClearRoom());
            Assert.IsFalse(bridge.Director.enabled);
            Assert.AreEqual(0, bridge.Director.UsedTokenBudget);
            Assert.AreEqual(0, bridge.Director.ActiveLeaseCount);
            Assert.AreEqual(0, bridge.AttachedEnemyCount);
        }

        [UnityTest]
        public IEnumerator SixEnemiesPerfGate_RespectsBudgetHitStopAndZeroStaleLeases()
        {
            CombatJuiceSettings.ResetForTests();
            Time.timeScale = 1f;

            var floor = Track(GameObject.CreatePrimitive(PrimitiveType.Plane));
            floor.name = "PerfGateFloor";
            floor.layer = 8;
            floor.transform.position = Vector3.zero;
            floor.transform.localScale = new Vector3(2.4f, 1f, 2.4f);
            BuildArenaNavMesh(floor);

            GameObject playerGo = CreatePlayer(Vector3.zero);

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

            (RoomLifecycleController lifecycle, RoomCombatDirectorBridge bridge) =
                CreateRoomWithBridge(config, playerGo.transform);

            var wall = Track(GameObject.CreatePrimitive(PrimitiveType.Cube));
            wall.name = "PerfGateObstacle";
            wall.layer = 8;
            wall.transform.position = new Vector3(0f, 1f, 2.0f);
            wall.transform.localScale = new Vector3(5.0f, 2.0f, 0.5f);
            var obstacle = wall.AddComponent<NavMeshObstacle>();
            obstacle.shape = NavMeshObstacleShape.Box;
            obstacle.size = Vector3.one;
            obstacle.carving = true;
            wall.SetActive(false);

            var cameraPivot = Track(new GameObject("CameraPivot"));
            cameraPivot.transform.SetParent(playerGo.transform, false);
            var shaker = cameraPivot.AddComponent<TraumaCameraShaker>();

            var hitStopGo = Track(new GameObject("HitStopController"));
            var hitStop = hitStopGo.AddComponent<SafeHitStopController>();

            var enemies = new EnemyBase[6];
            enemies[0] = SpawnEnemy<MeleeEnemy>("Melee_0", new Vector3(0f, 0f, 4.5f));
            enemies[1] = SpawnEnemy<MeleeEnemy>("Melee_1", new Vector3(3.5f, 0f, 0f));
            enemies[2] = SpawnEnemy<MeleeEnemy>("Melee_2", new Vector3(-3.5f, 0f, 0f));
            enemies[3] = SpawnEnemy<MeleeEnemy>("Melee_3", new Vector3(0f, 0f, -4.0f));
            enemies[4] = SpawnEnemy<RangedEnemy>("Ranged_0", new Vector3(4.5f, 0f, 4.5f));
            enemies[5] = SpawnEnemy<RangedEnemy>("Ranged_1", new Vector3(-4.5f, 0f, -4.5f));

            Assert.IsTrue(lifecycle.EnterCombat());
            int attached = bridge.AttachToRoomEnemies(enemies);
            Assert.AreEqual(6, attached);

            CombatDirector director = bridge.Director;
            Assert.NotNull(director);
            Assert.IsTrue(director.enabled);

            const int totalFrames = 120;
            const int warmupFrames = 10;
            const int measuredCapacity = totalFrames - warmupFrames;
            var frameTimesMs = new float[measuredCapacity];
            int measuredFrames = 0;
            long allocStartBytes = 0L;

            for (int frame = 0; frame < totalFrames; frame++)
            {
                if (frame > 0 && frame % 25 == 0)
                {
                    wall.SetActive(!wall.activeSelf);
                    hitStop.TriggerHitStop(0.04f);
                    shaker.AddTrauma(0.6f);
                }

                yield return null;

                if (frame == warmupFrames - 1)
                {
                    allocStartBytes = Profiler.GetTotalAllocatedMemoryLong();
                }
                else if (frame >= warmupFrames)
                {
                    frameTimesMs[measuredFrames] = Time.unscaledDeltaTime * 1000f;
                    measuredFrames++;
                }

                Assert.LessOrEqual(director.UsedTokenBudget, config.MaxTokenBudget, "Token budget exceeded on frame " + frame);
            }

            // Allow any hit-stop triggered near the end of the loop to finish cleanly via unscaledDeltaTime.
            float settleDeadline = Time.unscaledTime + SafeHitStopController.MaxDurationSeconds + 0.1f;
            while (hitStop.IsHitStopActive && Time.unscaledTime < settleDeadline)
            {
                yield return null;
            }

            long allocEndBytes = Profiler.GetTotalAllocatedMemoryLong();
            float allocDeltaKB = (allocEndBytes - allocStartBytes) / 1024f;

            float sumMs = 0f;
            for (int i = 0; i < measuredFrames; i++)
            {
                sumMs += frameTimesMs[i];
            }
            float avgMs = measuredFrames > 0 ? sumMs / measuredFrames : 0f;

            Array.Sort(frameTimesMs, 0, measuredFrames);
            int p95Index = measuredFrames > 0 ? Mathf.Clamp(Mathf.CeilToInt(measuredFrames * 0.95f) - 1, 0, measuredFrames - 1) : 0;
            float p95Ms = measuredFrames > 0 ? frameTimesMs[p95Index] : 0f;

            Debug.Log($"[PERF_GATE] frames={measuredFrames} avgMs={avgMs:F2} p95Ms={p95Ms:F2} peakBudget={director.PeakUsedTokenBudget}/{config.MaxTokenBudget} hitStops={hitStop.TotalTriggeredCount} finalTimeScale={Time.timeScale:F2} allocDeltaKB={allocDeltaKB:F1}");

            for (int i = 0; i < enemies.Length; i++)
            {
                if (enemies[i] != null)
                {
                    Object.Destroy(enemies[i].gameObject);
                }
            }
            yield return null;
            yield return null;

            Assert.AreEqual(1f, Time.timeScale, 1e-4f, "Time.timeScale must be restored to 1f.");
            Assert.LessOrEqual(director.PeakUsedTokenBudget, config.MaxTokenBudget, "Peak token budget exceeded MaxTokenBudget.");
            Assert.AreEqual(0, director.UsedTokenBudget, "UsedTokenBudget must be 0 after destroying enemies.");
            Assert.GreaterOrEqual(hitStop.TotalTriggeredCount, 2, "Expected at least 2 hit-stop triggers.");
        }
    }
}
