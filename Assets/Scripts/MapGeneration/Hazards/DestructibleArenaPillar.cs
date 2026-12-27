using System;
using System.Collections.Generic;
using LightSouls.Common;
using UnityEngine;
using UnityEngine.AI;

namespace LightSouls.MapGeneration.Hazards
{
    /// <summary>Lightweight collectible soul crystal dropped when a boss charges through an arena pillar.</summary>
    public sealed class ArenaSoulCrystalPickup : MonoBehaviour
    {
        private DestructibleArenaPillar _owner;
        private bool _collected;
        private Vector3 _baseLocalPos;
        private float _phase;

        public bool IsCollected => _collected;

        public void Initialize(DestructibleArenaPillar owner)
        {
            _owner = owner;
            _baseLocalPos = transform.position;
            _phase = UnityEngine.Random.Range(0f, Mathf.PI * 2f);
        }

        private void Update()
        {
            if (_collected) return;
            float bob = Mathf.Sin(Time.time * 3.6f + _phase) * 0.14f;
            transform.position = _baseLocalPos + Vector3.up * bob;
            transform.Rotate(0f, 85f * Time.deltaTime, 0f, Space.World);
        }

        private void OnTriggerEnter(Collider other)
        {
            if (_collected || other == null) return;
            if (!other.CompareTag("Player")) return;
            Collect(other.gameObject);
        }

        public bool Collect(GameObject collector)
        {
            if (_collected) return false;
            _collected = true;

            if (_owner != null)
            {
                _owner.NotifyCrystalCollected(collector);
            }

            if (Application.isPlaying)
            {
                Destroy(gameObject);
            }
            else
            {
                gameObject.SetActive(false);
            }
            return true;
        }
    }

    /// <summary>Lightweight procedural stone shard animated on pillar shatter with no physics colliders.</summary>
    internal sealed class PillarDebrisShard : MonoBehaviour
    {
        private Vector3 _velocity;
        private Vector3 _spin;
        private float _age;
        private float _lifetime;
        private Vector3 _initialScale;
        private Material _material;

        public void Launch(Vector3 velocity, float lifetime = 1.0f, Material ownedMaterial = null)
        {
            _material = ownedMaterial;
            _velocity = velocity;
            _spin = new Vector3(
                UnityEngine.Random.Range(-280f, 280f),
                UnityEngine.Random.Range(-280f, 280f),
                UnityEngine.Random.Range(-280f, 280f));
            _lifetime = Mathf.Max(0.25f, lifetime);
            _initialScale = transform.localScale;
        }

        private void Update()
        {
            _age += Time.deltaTime;
            if (_age >= _lifetime)
            {
                Destroy(gameObject);
                return;
            }

            _velocity.y -= 18f * Time.deltaTime;
            Vector3 nextPos = transform.position + _velocity * Time.deltaTime;
            if (nextPos.y < 0.12f)
            {
                nextPos.y = 0.12f;
                _velocity.y = Mathf.Abs(_velocity.y) * 0.25f;
                _velocity.x *= 0.6f;
                _velocity.z *= 0.6f;
            }
            transform.position = nextPos;
            transform.Rotate(_spin * Time.deltaTime, Space.Self);

            float t = Mathf.Clamp01((_age - _lifetime * 0.5f) / (_lifetime * 0.5f));
            transform.localScale = Vector3.Lerp(_initialScale, Vector3.zero, t);
        }

        private void OnDestroy()
        {
            if (_material != null)
            {
                if (Application.isPlaying) Destroy(_material);
                else DestroyImmediate(_material);
                _material = null;
            }
        }
    }

    /// <summary>
    /// Destructible stone pillar placed safely around boss arenas.
    /// Carves the NavMesh and blocks projectiles on Layer 8 (Environment) while intact.
    /// Immediately disables its Collider and carving NavMeshObstacle upon shattering.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class DestructibleArenaPillar : MonoBehaviour, IDamageable
    {
        public const int EnvironmentLayer = 8;

        [SerializeField, Min(10f)] private float maxHealth = 120f;
        [SerializeField, Min(0.3f)] private float pillarRadius = 0.85f;
        [SerializeField, Min(1.5f)] private float pillarHeight = 3.6f;
        [SerializeField, Min(0.5f)] private float staggerDurationOnCharge = 2.0f;
        [SerializeField] private NavMeshObstacle navObstacle;
        [SerializeField] private Collider pillarCollider;
        [SerializeField] private GameObject intactVisualRoot;

        private float _currentHealth;
        private bool _shattered;
        private bool _shatteredByCharge;
        private GameObject _spawnedCrystal;
        private readonly List<Material> _ownedMaterials = new List<Material>(6);

        public float CurrentHealth => _currentHealth;
        public float MaxHealth => maxHealth;
        public bool IsDead => _shattered;
        public bool IsShattered => _shattered;
        public bool ShatteredByBossCharge => _shatteredByCharge;
        public float PillarRadius => pillarRadius;
        public float PillarHeight => pillarHeight;
        public float StaggerDurationOnCharge => staggerDurationOnCharge;
        public NavMeshObstacle Obstacle => navObstacle;
        public Collider PillarCollider => pillarCollider;
        public GameObject SpawnedCrystal => _spawnedCrystal;

        public event Action<IDamageable> Died;
        public event Action<DestructibleArenaPillar, GameObject> ShatteredByCharge;
        public event Action<DestructibleArenaPillar, GameObject> SoulCrystalCollected;

        public static DestructibleArenaPillar CreateProcedural(
            Vector3 position,
            Transform parent = null,
            float radius = 0.85f,
            float height = 3.6f)
        {
            var root = new GameObject("DestructibleArenaPillar");
            root.layer = EnvironmentLayer;
            if (parent != null)
            {
                root.transform.SetParent(parent, false);
            }
            root.transform.position = position;

            var col = root.AddComponent<CapsuleCollider>();
            col.radius = Mathf.Max(0.3f, radius);
            col.height = Mathf.Max(1.5f, height);
            col.center = new Vector3(0f, col.height * 0.5f, 0f);

            var obstacle = root.AddComponent<NavMeshObstacle>();
            obstacle.shape = NavMeshObstacleShape.Capsule;
            obstacle.radius = col.radius + 0.05f;
            obstacle.height = col.height;
            obstacle.center = col.center;
            obstacle.carving = true;
            obstacle.carveOnlyStationary = false;

            var visualRoot = new GameObject("IntactVisual");
            visualRoot.transform.SetParent(root.transform, false);

            var pillar = root.AddComponent<DestructibleArenaPillar>();

            var shaft = CreateVisualPart("Shaft", PrimitiveType.Cylinder, visualRoot.transform,
                new Vector3(0f, col.height * 0.5f, 0f),
                new Vector3(col.radius * 1.65f, col.height * 0.45f, col.radius * 1.65f),
                new Color(0.42f, 0.40f, 0.37f, 1f), pillar._ownedMaterials);
            shaft.layer = EnvironmentLayer;

            CreateVisualPart("Plinth", PrimitiveType.Cube, visualRoot.transform,
                new Vector3(0f, 0.24f, 0f),
                new Vector3(col.radius * 2.15f, 0.48f, col.radius * 2.15f),
                new Color(0.30f, 0.28f, 0.26f, 1f), pillar._ownedMaterials);

            CreateVisualPart("Cap", PrimitiveType.Cube, visualRoot.transform,
                new Vector3(0f, col.height - 0.18f, 0f),
                new Vector3(col.radius * 2.05f, 0.36f, col.radius * 2.05f),
                new Color(0.54f, 0.50f, 0.44f, 1f), pillar._ownedMaterials);

            CreateVisualPart("RuneBand", PrimitiveType.Cylinder, visualRoot.transform,
                new Vector3(0f, col.height * 0.58f, 0f),
                new Vector3(col.radius * 1.72f, 0.10f, col.radius * 1.72f),
                new Color(0.32f, 0.80f, 0.94f, 1f), pillar._ownedMaterials);

            pillar.pillarRadius = col.radius;
            pillar.pillarHeight = col.height;
            pillar.pillarCollider = col;
            pillar.navObstacle = obstacle;
            pillar.intactVisualRoot = visualRoot;
            pillar._currentHealth = pillar.maxHealth;
            return pillar;
        }

        public static List<Vector3> ComputeSafePillarPositions(
            Bounds roomBounds,
            float floorY,
            Vector3 bossSpawn,
            Vector3 playerSpawn,
            int desiredCount = 4,
            float pillarRadius = 0.85f)
        {
            var results = new List<Vector3>(4);
            int clampedCount = Mathf.Clamp(desiredCount, 2, 4);
            Vector3 center = new Vector3(roomBounds.center.x, floorY, roomBounds.center.z);
            float wallInset = Mathf.Max(2.2f, pillarRadius + 1.35f);
            float maxX = Mathf.Max(0f, roomBounds.extents.x - wallInset);
            float maxZ = Mathf.Max(0f, roomBounds.extents.z - wallInset);
            if (maxX < 3.0f || maxZ < 3.0f)
            {
                return results;
            }

            float radialDist = Mathf.Clamp(Mathf.Min(roomBounds.extents.x, roomBounds.extents.z) * 0.60f, 5.6f, 8.2f);
            float[] bearingsDeg = { 42f, 138f, 222f, 318f };
            const float minBossDistSq = 4.8f * 4.8f;
            const float minPlayerDistSq = 3.2f * 3.2f;
            const float minPairDistSq = 3.4f * 3.4f;
            const float minCenterCorridorHalfWidth = 2.6f;

            for (int i = 0; i < bearingsDeg.Length && results.Count < clampedCount; i++)
            {
                float rad = bearingsDeg[i] * Mathf.Deg2Rad;
                Vector3 candidate = new Vector3(
                    Mathf.Clamp(center.x + Mathf.Cos(rad) * radialDist, roomBounds.min.x + wallInset, roomBounds.max.x - wallInset),
                    floorY,
                    Mathf.Clamp(center.z + Mathf.Sin(rad) * radialDist, roomBounds.min.z + wallInset, roomBounds.max.z - wallInset));

                if (Mathf.Abs(candidate.x - center.x) < minCenterCorridorHalfWidth) continue;
                if (FlatSqrDistance(candidate, bossSpawn) < minBossDistSq) continue;
                if (FlatSqrDistance(candidate, playerSpawn) < minPlayerDistSq) continue;

                bool overlapsExisting = false;
                for (int j = 0; j < results.Count; j++)
                {
                    if (FlatSqrDistance(candidate, results[j]) < minPairDistSq)
                    {
                        overlapsExisting = true;
                        break;
                    }
                }
                if (!overlapsExisting)
                {
                    results.Add(candidate);
                }
            }

            return results;
        }

        private void Awake()
        {
            _currentHealth = maxHealth;
            if (pillarCollider == null) pillarCollider = GetComponent<Collider>();
            if (navObstacle == null) navObstacle = GetComponent<NavMeshObstacle>();
        }

        private void OnDestroy()
        {
            for (int i = 0; i < _ownedMaterials.Count; i++)
            {
                Material mat = _ownedMaterials[i];
                if (mat == null) continue;
                if (Application.isPlaying) Destroy(mat);
                else DestroyImmediate(mat);
            }
            _ownedMaterials.Clear();
        }

        public void TakeDamage(DamageInfo info)
        {
            if (_shattered) return;
            _currentHealth = Mathf.Max(0f, _currentHealth - Mathf.Max(0f, info.Amount));
            if (_currentHealth <= 0f)
            {
                Vector3 dir = info.Source != null
                    ? (transform.position - info.Source.transform.position)
                    : Vector3.forward;
                Shatter(byBossCharge: false, info.Source, dir);
            }
        }

        public bool TryShatterByCharge(GameObject charger, Vector3 impactDirection)
        {
            if (_shattered) return false;
            Shatter(byBossCharge: true, charger, impactDirection);
            return true;
        }

        private void Shatter(bool byBossCharge, GameObject source, Vector3 impactDirection)
        {
            if (_shattered) return;
            _shattered = true;
            _shatteredByCharge = byBossCharge;
            _currentHealth = 0f;

            // Immediately remove physical and navigation blockers so no ghost colliders or NavMesh holes remain.
            if (pillarCollider != null)
            {
                pillarCollider.enabled = false;
            }
            if (navObstacle != null)
            {
                navObstacle.carving = false;
                navObstacle.enabled = false;
            }
            if (intactVisualRoot != null)
            {
                intactVisualRoot.SetActive(false);
            }

            if (Application.isPlaying)
            {
                SpawnDebrisShards(impactDirection);
            }

            if (byBossCharge)
            {
                SpawnSoulCrystal();
                ShatteredByCharge?.Invoke(this, source);
            }

            Died?.Invoke(this);
        }

        private void SpawnDebrisShards(Vector3 impactDirection)
        {
            Vector3 flatDir = impactDirection;
            flatDir.y = 0f;
            if (flatDir.sqrMagnitude < 0.001f) flatDir = Vector3.forward;
            else flatDir.Normalize();

            const int shardCount = 5;
            for (int i = 0; i < shardCount; i++)
            {
                var shard = GameObject.CreatePrimitive(PrimitiveType.Cube);
                shard.name = "PillarShard_" + i;
                Collider col = shard.GetComponent<Collider>();
                if (col != null)
                {
                    col.enabled = false;
                    Destroy(col);
                }

                float angle = (i / (float)shardCount) * Mathf.PI * 2f;
                Vector3 scatter = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                shard.transform.position = transform.position + Vector3.up * (0.6f + i * 0.35f) + scatter * 0.25f;
                float size = UnityEngine.Random.Range(0.28f, 0.52f);
                shard.transform.localScale = new Vector3(size, size * 0.8f, size * 1.1f);

                var rend = shard.GetComponent<Renderer>();
                Material shardMat = null;
                if (rend != null)
                {
                    shardMat = rend.material;
                    shardMat.color = new Color(0.45f, 0.42f, 0.38f, 1f);
                }

                var mover = shard.AddComponent<PillarDebrisShard>();
                Vector3 vel = scatter * UnityEngine.Random.Range(3.0f, 5.5f) + flatDir * 3.0f + Vector3.up * UnityEngine.Random.Range(3.5f, 6.2f);
                mover.Launch(vel, 1.0f, shardMat);
            }
        }

        private void SpawnSoulCrystal()
        {
            var crystal = GameObject.CreatePrimitive(PrimitiveType.Cube);
            crystal.name = "ArenaSoulCrystal";
            crystal.transform.position = transform.position + Vector3.up * 0.75f;
            crystal.transform.localRotation = Quaternion.Euler(35f, 45f, 35f);
            crystal.transform.localScale = new Vector3(0.48f, 0.48f, 0.48f);

            Collider primitiveCol = crystal.GetComponent<Collider>();
            if (primitiveCol != null)
            {
                primitiveCol.enabled = false;
                if (Application.isPlaying) Destroy(primitiveCol);
                else DestroyImmediate(primitiveCol);
            }

            var trigger = crystal.AddComponent<SphereCollider>();
            trigger.isTrigger = true;
            trigger.radius = 1.45f;

            var rend = crystal.GetComponent<Renderer>();
            if (rend != null)
            {
                Color glow = new Color(0.35f, 0.92f, 1f, 1f);
                var crystalMat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
                crystalMat.color = glow;
                rend.sharedMaterial = crystalMat;
                _ownedMaterials.Add(crystalMat);
            }

            var pickup = crystal.AddComponent<ArenaSoulCrystalPickup>();
            pickup.Initialize(this);
            _spawnedCrystal = crystal;
        }

        internal void NotifyCrystalCollected(GameObject collector)
        {
            _spawnedCrystal = null;
            SoulCrystalCollected?.Invoke(this, collector);
        }

        private static GameObject CreateVisualPart(
            string name,
            PrimitiveType primitive,
            Transform parent,
            Vector3 localPos,
            Vector3 localScale,
            Color color,
            List<Material> ownedMaterials)
        {
            var part = GameObject.CreatePrimitive(primitive);
            part.name = name;
            Collider col = part.GetComponent<Collider>();
            if (col != null)
            {
                col.enabled = false;
                if (Application.isPlaying) Destroy(col);
                else DestroyImmediate(col);
            }
            part.transform.SetParent(parent, false);
            part.transform.localPosition = localPos;
            part.transform.localScale = localScale;
            var rend = part.GetComponent<Renderer>();
            if (rend != null)
            {
                var mat = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
                mat.color = color;
                rend.sharedMaterial = mat;
                ownedMaterials.Add(mat);
            }
            return part;
        }

        private static float FlatSqrDistance(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return dx * dx + dz * dz;
        }
    }
}
