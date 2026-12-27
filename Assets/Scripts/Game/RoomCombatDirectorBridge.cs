using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Director;
using LightSouls.Combat.Enemies;
using LightSouls.MapGeneration;
using UnityEngine;

namespace LightSouls.Game
{
    /// <summary>
    /// Connects a RoomLifecycleController to a room-scoped CombatDirector without coupling
    /// LightSouls.MapGeneration to LightSouls.Combat.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class RoomCombatDirectorBridge : MonoBehaviour
    {
        [SerializeField] private RoomLifecycleController roomLifecycle;
        [SerializeField] private CombatDirector director;
        [SerializeField] private CombatDirectorConfig directorConfig;
        [SerializeField] private Transform explicitTarget;

        private readonly List<DirectedEnemyAdapter> _attachedAdapters = new List<DirectedEnemyAdapter>(16);
        private bool _isSubscribed;

        public RoomLifecycleController BoundRoom => roomLifecycle;
        public CombatDirector Director => director;
        public int AttachedEnemyCount => _attachedAdapters.Count;

        private void Awake()
        {
            if (roomLifecycle == null)
            {
                roomLifecycle = GetComponent<RoomLifecycleController>();
            }
        }

        private void OnEnable()
        {
            if (roomLifecycle == null)
            {
                roomLifecycle = GetComponent<RoomLifecycleController>();
            }

            SubscribeToRoom();
        }

        private void OnDisable()
        {
            UnsubscribeFromRoom();
            DeactivateAndRevoke();
        }

        private void OnDestroy()
        {
            UnsubscribeFromRoom();
            DeactivateAndRevoke();
        }

        public void Bind(RoomLifecycleController room, CombatDirectorConfig config = null, Transform target = null)
        {
            if (roomLifecycle != room)
            {
                UnsubscribeFromRoom();
                roomLifecycle = room;
            }

            directorConfig = config;
            explicitTarget = target;

            if (director != null)
            {
                if (directorConfig != null)
                {
                    director.SetConfig(directorConfig);
                }

                if (explicitTarget != null)
                {
                    director.SetTarget(explicitTarget);
                }
            }

            if (isActiveAndEnabled)
            {
                SubscribeToRoom();
            }
        }

        public int AttachToRoomEnemies(IReadOnlyList<EnemyBase> enemies)
        {
            if (enemies == null || enemies.Count == 0)
            {
                return 0;
            }

            CombatDirector activeDirector = EnsureDirector();
            ResolveTarget(activeDirector);

            int attachedCount = 0;
            for (int i = 0; i < enemies.Count; i++)
            {
                EnemyBase enemy = enemies[i];
                if (enemy == null || enemy.IsDead)
                {
                    continue;
                }

                DirectedEnemyAdapter adapter = enemy.GetComponent<DirectedEnemyAdapter>();
                if (adapter == null)
                {
                    adapter = enemy.gameObject.AddComponent<DirectedEnemyAdapter>();
                }

                adapter.SetDirector(activeDirector);
                if (!_attachedAdapters.Contains(adapter))
                {
                    _attachedAdapters.Add(adapter);
                }

                attachedCount++;
            }

            return attachedCount;
        }

        private void HandleRoomEnteredCombat(RoomModule room)
        {
            CombatDirector activeDirector = EnsureDirector();
            if (directorConfig != null)
            {
                activeDirector.SetConfig(directorConfig);
            }

            ResolveTarget(activeDirector);
            activeDirector.enabled = true;

            if (room != null)
            {
                Bounds bounds = room.GetCurrentWorldBounds();
                bounds.Expand(new Vector3(0.5f, 1.0f, 0.5f));
                AttachEnemiesInsideBounds(bounds);
            }
        }

        private void HandleRoomCleared(RoomModule room)
        {
            DeactivateAndRevoke();
        }

        private void AttachEnemiesInsideBounds(Bounds worldBounds)
        {
            EnemyBase[] allEnemies = FindObjectsByType<EnemyBase>(FindObjectsSortMode.None);
            if (allEnemies == null || allEnemies.Length == 0)
            {
                return;
            }

            var inRoom = new List<EnemyBase>(allEnemies.Length);
            for (int i = 0; i < allEnemies.Length; i++)
            {
                EnemyBase enemy = allEnemies[i];
                if (enemy != null && !enemy.IsDead && worldBounds.Contains(enemy.transform.position))
                {
                    inRoom.Add(enemy);
                }
            }

            if (inRoom.Count > 0)
            {
                AttachToRoomEnemies(inRoom);
            }
        }

        private void DeactivateAndRevoke()
        {
            for (int i = _attachedAdapters.Count - 1; i >= 0; i--)
            {
                DirectedEnemyAdapter adapter = _attachedAdapters[i];
                if (adapter != null)
                {
                    if (director != null)
                    {
                        director.ForceRevokeAgent(adapter.AgentId, false);
                    }

                    adapter.SetDirector(null);
                }
            }
            _attachedAdapters.Clear();

            if (director != null)
            {
                IReadOnlyList<DirectedEnemyAdapter> remaining = director.RegisteredAdapters;
                for (int i = remaining.Count - 1; i >= 0; i--)
                {
                    DirectedEnemyAdapter adapter = remaining[i];
                    if (adapter != null)
                    {
                        director.ForceRevokeAgent(adapter.AgentId, false);
                        adapter.SetDirector(null);
                    }
                }

                director.TokenPool.Clear();
                director.enabled = false;
            }
        }

        private CombatDirector EnsureDirector()
        {
            if (director == null)
            {
                director = GetComponent<CombatDirector>();
            }

            if (director == null)
            {
                director = gameObject.AddComponent<CombatDirector>();
                if (directorConfig != null)
                {
                    director.SetConfig(directorConfig);
                }
            }

            return director;
        }

        private void ResolveTarget(CombatDirector activeDirector)
        {
            if (explicitTarget != null)
            {
                activeDirector.SetTarget(explicitTarget);
                return;
            }

            PlayerController player = FindAnyObjectByType<PlayerController>();
            if (player != null)
            {
                activeDirector.SetTarget(player.transform);
            }
        }

        private void SubscribeToRoom()
        {
            if (_isSubscribed || roomLifecycle == null)
            {
                return;
            }

            roomLifecycle.OnRoomEnteredCombat += HandleRoomEnteredCombat;
            roomLifecycle.OnRoomCleared += HandleRoomCleared;
            _isSubscribed = true;
        }

        private void UnsubscribeFromRoom()
        {
            if (!_isSubscribed || roomLifecycle == null)
            {
                _isSubscribed = false;
                return;
            }

            roomLifecycle.OnRoomEnteredCombat -= HandleRoomEnteredCombat;
            roomLifecycle.OnRoomCleared -= HandleRoomCleared;
            _isSubscribed = false;
        }
    }
}
