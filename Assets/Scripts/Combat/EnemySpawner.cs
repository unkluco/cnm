using System;
using System.Collections.Generic;
using System.Linq;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Enemies;
using UnityEngine;
using UnityEngine.AI;
using LightSouls.Common;

namespace LightSouls.Combat
{
    /// <summary>
    /// Thành phần sinh quái vật trong phòng chiến đấu (Enemy Spawner).
    /// Nhận danh sách điểm sinh từ RoomModule / GameBootstrap, tự động sinh quái
    /// và phát sự kiện AllEnemiesDefeated khi toàn bộ quái trong đợt đã chết.
    /// </summary>
    public class EnemySpawner : MonoBehaviour
    {
        [Header("Kho Prefab Quái vật")]
        [Tooltip("Danh sách prefab quái có thể sinh (Zombie, Goblin, Cultist...)")]
        [SerializeField] private GameObject[] enemyPrefabs;
        [Tooltip("Các quái có chiêu riêng, được luân phiên để mỗi phòng có thử thách khác nhau.")]
        [SerializeField] private GameObject[] specialEnemyPrefabs;
        [SerializeField, Range(0f, 1f)] private float extraSpecialChance = 0.35f;

        [Header("Tùy chọn thử nghiệm")]
        [SerializeField] private bool autoSpawnOnStart = false;
        [SerializeField] private Transform[] testSpawnPoints;

        private readonly List<IDamageable> _aliveEnemies = new List<IDamageable>();
        private readonly List<GameObject> _spawnedEnemyObjects = new List<GameObject>();
        private readonly List<GameObject> _specialBag = new List<GameObject>();
        private GameObject _lastSpecial;
        private GameObject[] _bossPrefabs;
        private float healthScale=1f,damageScale=1f,recoveryScale=1f;

        public void ConfigureChallenge(string dungeon,int depth,int entered,int cleared)
        {
            var challenge=DungeonChallenge.For(dungeon);float progress=challenge.Progression(entered,depth,cleared);
            healthScale=challenge.EnemyHealth*progress;damageScale=challenge.EnemyDamage*(1+(progress-1)*.45f);
            recoveryScale=challenge.EnemyRecovery;extraSpecialChance=challenge.SpecialChance;
        }

        public IReadOnlyList<GameObject> SpecialEnemyPrefabs => specialEnemyPrefabs ?? Array.Empty<GameObject>();
        public IReadOnlyList<GameObject> RegularEnemyPrefabs => enemyPrefabs ?? Array.Empty<GameObject>();

        public IReadOnlyList<GameObject> BossPrefabs
        {
            get
            {
                if(_bossPrefabs==null)_bossPrefabs=Resources.LoadAll<GameObject>("Combat/Bosses")
                    .Where(p=>p!=null&&p.GetComponent<BossEnemy>()!=null).OrderBy(p=>p.GetComponent<BossEnemy>().Kind).ToArray();
                return _bossPrefabs;
            }
        }

        public BossEnemy ActiveBoss { get; private set; }

        /// <summary>The exit encounter is exactly one giant boss, never a regular wave.</summary>
        public bool SpawnBoss(Bounds roomBounds,float floorY,PlayerController player)
        {
            var pool=BossPrefabs;
            if(pool.Count==0)return false;
            ClearEnemies();
            var prefab=pool[RunState.TakeNextBossIndex(pool.Count)];
            var definition=prefab.GetComponent<BossEnemy>().Definition;
            var arena=new BossArena(roomBounds,floorY);
            Vector3 position=arena.Center;
            // Prefer the open arena centre; try neighbouring points if a generated layout contains cover.
            Vector3[] offsets={Vector3.zero,Vector3.forward*3.5f,Vector3.right*3.5f,Vector3.back*3.5f,Vector3.left*3.5f};
            bool found=false;
            foreach(var offset in offsets)
            {
                if(!NavMesh.SamplePosition(arena.Clamp(arena.Center+offset,3.6f),out var nav,2.5f,NavMesh.AllAreas))continue;
                Vector3 p=nav.position;
                float r=definition.Radius;
                if(Physics.CheckCapsule(p+Vector3.up*(r+.12f),p+Vector3.up*(definition.Height-r+.12f),r,1<<8,QueryTriggerInteraction.Ignore))continue;
                if(player!=null && Vector3.Distance(p,player.transform.position)<r+.65f)continue;
                position=p;found=true;break;
            }
            if(!found && NavMesh.SamplePosition(position,out var fallback,5f,NavMesh.AllAreas))position=fallback.position;
            Quaternion rotation=player!=null?Quaternion.LookRotation(BossZone.FlatDirection(player.transform.position-position)):Quaternion.identity;
            var obj=Instantiate(prefab,position,rotation);
            ActiveBoss=obj.GetComponent<BossEnemy>();
            ActiveBoss.ConfigureEncounter(roomBounds,floorY,player);
            ActiveBoss.ApplyChallenge(healthScale*1.12f,damageScale,recoveryScale);
            var health=obj.GetComponent<HealthComponent>();
            _spawnedEnemyObjects.Add(obj);_aliveEnemies.Add(health);health.Died+=HandleEnemyDied;
            return true;
        }

        public void SetSpecialEnemyPrefabs(GameObject[] prefabs)
        {
            specialEnemyPrefabs = prefabs;
            _specialBag.Clear();
            _lastSpecial = null;
        }

        /// <summary>
        /// Phát sự kiện khi toàn bộ quái vật sinh ra trong đợt đã chết.
        /// GameBootstrap lắng nghe sự kiện này để gọi ClearRoom() mở cửa phòng.
        /// </summary>
        public event Action AllEnemiesDefeated;

        /// <summary>
        /// Số lượng quái vật hiện còn sống trong phòng.
        /// </summary>
        public int AliveEnemyCount => _aliveEnemies.Count;

        /// <summary>
        /// True nếu đang có quái vật chiến đấu trong phòng.
        /// </summary>
        public bool HasActiveWave => _aliveEnemies.Count > 0;

        private void Start()
        {
            if (autoSpawnOnStart && testSpawnPoints != null && testSpawnPoints.Length > 0)
            {
                SpawnWave(testSpawnPoints);
            }
        }

        /// <summary>
        /// Cấu hình danh sách prefab quái vật từ code (nếu cần).
        /// </summary>
        public void SetEnemyPrefabs(GameObject[] prefabs)
        {
            enemyPrefabs = prefabs;
        }

        /// <summary>
        /// Hàm sinh quái vật theo danh sách điểm sinh được cung cấp bởi RoomModule.
        /// </summary>
        /// <param name="spawnPoints">Danh sách Transform các điểm sinh trong phòng</param>
        public void SpawnWave(IReadOnlyList<Transform> spawnPoints)
        {
            if (spawnPoints == null || spawnPoints.Count == 0)
            {
                Debug.LogWarning("[EnemySpawner] Danh sách điểm sinh rỗng, kích hoạt hoàn thành ngay.");
                AllEnemiesDefeated?.Invoke();
                return;
            }

            bool hasSpecials = specialEnemyPrefabs != null && Array.Exists(specialEnemyPrefabs, prefab => prefab != null);
            bool hasNormal = enemyPrefabs != null && Array.Exists(enemyPrefabs, prefab => prefab != null);
            if (!hasNormal && !hasSpecials)
            {
                Debug.LogError("[EnemySpawner] Chưa cấu hình enemyPrefabs! Không thể sinh quái.");
                AllEnemiesDefeated?.Invoke();
                return;
            }

            // Dọn dẹp quái cũ nếu còn sót lại
            ClearEnemies();

            Debug.Log($"[EnemySpawner] Bắt đầu sinh đợt quái tại {spawnPoints.Count} điểm sinh.");

            bool spawnedSpecial = false;
            for (int i = 0; i < spawnPoints.Count; i++)
            {
                Transform sp = spawnPoints[i];
                if (sp == null) continue;

                // Mỗi đợt có ít nhất một quái đặc biệt nếu đã cấu hình; các ô còn lại trộn cả quái thường.
                bool useSpecial = hasSpecials && (!spawnedSpecial || !hasNormal || UnityEngine.Random.value < extraSpecialChance);
                GameObject prefab = useSpecial ? TakeSpecialPrefab() : PickNormalPrefab(i);
                if (prefab == null) continue;

                spawnedSpecial |= useSpecial;

                GameObject enemyObj = Instantiate(prefab, sp.position, sp.rotation);
                enemyObj.GetComponent<EnemyBase>()?.ApplyChallenge(healthScale,damageScale,recoveryScale);
                _spawnedEnemyObjects.Add(enemyObj);

                IDamageable damageable = enemyObj.GetComponent<HealthComponent>();
                if(damageable==null)damageable=enemyObj.GetComponent<IDamageable>();
                if (damageable == null)
                {
                    damageable = enemyObj.GetComponentInChildren<IDamageable>();
                }

                if (damageable != null)
                {
                    _aliveEnemies.Add(damageable);
                    damageable.Died += HandleEnemyDied;
                }
                else
                {
                    Debug.LogWarning($"[EnemySpawner] Quái {enemyObj.name} không có component cài đặt IDamageable!");
                }
            }

            if (_aliveEnemies.Count == 0)
            {
                Debug.LogWarning("[EnemySpawner] Không sinh được quái hợp lệ, kích hoạt hoàn thành.");
                AllEnemiesDefeated?.Invoke();
            }
        }

        private GameObject PickNormalPrefab(int index)
        {
            if (enemyPrefabs == null) return null;
            for (int offset = 0; offset < enemyPrefabs.Length; offset++)
            {
                var prefab = enemyPrefabs[(index + offset) % enemyPrefabs.Length];
                if (prefab != null) return prefab;
            }
            return null;
        }

        private GameObject TakeSpecialPrefab()
        {
            if (_specialBag.Count == 0)
            {
                foreach (var prefab in specialEnemyPrefabs)
                    if (prefab != null && !_specialBag.Contains(prefab)) _specialBag.Add(prefab);
                for (int i = _specialBag.Count - 1; i > 0; i--)
                {
                    int other = UnityEngine.Random.Range(0, i + 1);
                    (_specialBag[i], _specialBag[other]) = (_specialBag[other], _specialBag[i]);
                }
                // Không lặp ngay khi chuyển sang một chu kỳ quái mới.
                int last = _specialBag.Count - 1;
                if (last > 0 && _specialBag[last] == _lastSpecial)
                    (_specialBag[0], _specialBag[last]) = (_specialBag[last], _specialBag[0]);
            }

            if (_specialBag.Count == 0) return null;
            int index = _specialBag.Count - 1;
            var result = _specialBag[index];
            _specialBag.RemoveAt(index);
            _lastSpecial = result;
            return result;
        }

        private void HandleEnemyDied(IDamageable deadEnemy)
        {
            if (deadEnemy != null)
            {
                deadEnemy.Died -= HandleEnemyDied;
                _aliveEnemies.Remove(deadEnemy);
            }
            if(ActiveBoss!=null && ActiveBoss.IsDead)ActiveBoss=null;

            // If the charmed ally is the only survivor, it departs with the cleared room.
            // It must neither trap the player behind locked doors nor be counted twice.
            if(_aliveEnemies.Count>0 && _aliveEnemies.All(d=>(d as Component)?.GetComponent<EnemyBase>()?.IsCharmed==true))
            {
                var remaining=_aliveEnemies.ToArray();_aliveEnemies.Clear();
                foreach(var d in remaining)
                {
                    d.Died-=HandleEnemyDied;
                    var component=d as Component;
                    if(component!=null){component.GetComponent<EnemyBase>()?.EndCharm();component.gameObject.SetActive(false);Destroy(component.gameObject);}
                }
            }

            Debug.Log($"[EnemySpawner] Quái bị tiêu diệt! Còn lại: {_aliveEnemies.Count}");

            if (_aliveEnemies.Count == 0)
            {
                Debug.Log("[EnemySpawner] TOÀN BỘ QUÁI ĐÃ BỊ TIÊU DIỆT! Phát sự kiện AllEnemiesDefeated.");
                AllEnemiesDefeated?.Invoke();
            }
        }

        /// <summary>
        /// Tiêu diệt ngay lập tức toàn bộ quái đang sống trong đợt hiện tại (Sandbox Admin).
        /// </summary>
        public int KillAllAliveEnemies(GameObject attacker)
        {
            if (_aliveEnemies.Count == 0) return 0;

            var snapshot = _aliveEnemies.ToArray();
            int killed = 0;
            foreach (var d in snapshot)
            {
                if (d == null || d.IsDead) continue;
                var comp = d as Component;
                Vector3 hitPos = comp != null ? comp.transform.position : transform.position;
                float maxHp = d is HealthComponent hc ? hc.MaxHealth : 0f;
                float lethal = Mathf.Max(999999f, maxHp * 100f);
                d.TakeDamage(new DamageInfo(lethal, attacker, hitPos));
                killed++;
            }

            return killed;
        }

        /// <summary>
        /// Dọn dẹp toàn bộ quái vật đang tồn tại (khi reset scene hoặc rời phòng).
        /// </summary>
        public void ClearEnemies()
        {
            ActiveBoss=null;
            foreach (var d in _aliveEnemies)
            {
                if (d != null)
                {
                    d.Died -= HandleEnemyDied;
                }
            }
            _aliveEnemies.Clear();

            foreach (var obj in _spawnedEnemyObjects)
            {
                if (obj != null)
                {
                    Destroy(obj);
                }
            }
            _spawnedEnemyObjects.Clear();
        }

        private void OnDestroy()
        {
            ClearEnemies();
        }
    }
}
