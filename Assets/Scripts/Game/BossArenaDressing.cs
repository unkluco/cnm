using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Juice;
using LightSouls.Combat.Runes;
using LightSouls.Combat.UI;
using LightSouls.Common.Localization;
using LightSouls.MapGeneration.Hazards;
using UnityEngine;
using UnityEngine.Rendering;

namespace LightSouls.Game
{
    /// <summary>Subdued inlaid heraldry, perimeter crystals, destructible arena pillars, and tactical barrels
    /// for the encountered guardian. The central combat corridor remains physically clear.</summary>
    [DisallowMultipleComponent]
    public sealed class BossArenaDressing : MonoBehaviour
    {
        [SerializeField] private Material inlayMaterial;
        [SerializeField] private Renderer[] shrines;

        private Mesh sigilMesh;
        private MeshRenderer sigilRenderer;
        private readonly List<DestructibleArenaPillar> spawnedPillars = new List<DestructibleArenaPillar>(4);
        private readonly List<TacticalBarrelDisplacer> spawnedBarrels = new List<TacticalBarrelDisplacer>(4);
        private readonly List<Material> runtimeBarrelMaterials = new List<Material>(4);
        private readonly List<BossEnemy> boundBosses = new List<BossEnemy>(2);
        private PlayerController boundPlayer;

        public BossKind? ActiveTheme { get; private set; }
        public IReadOnlyList<DestructibleArenaPillar> ActivePillars => spawnedPillars;
        public IReadOnlyList<TacticalBarrelDisplacer> ActiveBarrels => spawnedBarrels;

        public void Configure(Material material, Renderer[] accents) { inlayMaterial = material; shrines = accents; }

        public void Apply(BossDefinition definition)
        {
            if (definition == null || inlayMaterial == null) return;
            ActiveTheme = definition.Kind;
            if (sigilRenderer == null)
            {
                var go = new GameObject("Art_GuardianSigil", typeof(MeshFilter), typeof(MeshRenderer));
                go.transform.SetParent(transform, false);
                go.transform.localPosition = Vector3.up * .055f;
                sigilRenderer = go.GetComponent<MeshRenderer>();
                sigilRenderer.sharedMaterial = inlayMaterial;
                sigilRenderer.shadowCastingMode = ShadowCastingMode.Off;
                sigilMesh = new Mesh { name = "Guardian heraldry" };
                go.GetComponent<MeshFilter>().sharedMesh = sigilMesh;
            }
            var property = new MaterialPropertyBlock();
            var patina = Color.Lerp(new Color(.17f, .19f, .23f), definition.Accent, .59f);
            patina.a = 1;
            property.SetColor("_BaseColor", patina);
            sigilRenderer.SetPropertyBlock(property);
            if (shrines != null)
            {
                foreach (var shrine in shrines)
                {
                    if (shrine == null) continue;
                    shrine.GetPropertyBlock(property);
                    property.SetColor("_BaseColor", definition.Accent);
                    property.SetColor("_EmissionColor", definition.Accent * .6f);
                    shrine.SetPropertyBlock(property);
                }
            }
            var vertices = new List<Vector3>();
            var indices = new List<int>();
            void Line(Vector2 a, Vector2 b, float width = .12f)
            {
                Vector2 d = b - a;
                if (d.sqrMagnitude < .0001f) return;
                Vector2 n = new Vector2(-d.y, d.x).normalized * width * .5f;
                int i = vertices.Count;
                foreach (var p in new[] { a - n, a + n, b + n, b - n }) vertices.Add(new Vector3(p.x, 0, p.y));
                indices.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
            }
            void Ring(float radius, int sides, float rotation = 0)
            {
                for (int i = 0; i < sides; i++)
                {
                    float a = (i * 360f / sides + rotation) * Mathf.Deg2Rad;
                    float b = ((i + 1) * 360f / sides + rotation) * Mathf.Deg2Rad;
                    Line(new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius, new Vector2(Mathf.Cos(b), Mathf.Sin(b)) * radius);
                }
            }
            void Path(params Vector2[] points) { for (int i = 1; i < points.Length; i++) Line(points[i - 1], points[i], .18f); }
            Ring(7.1f, 48);
            Ring(6.65f, 48);
            for (int i = 0; i < 12; i++)
            {
                float a = i * Mathf.PI / 6;
                var unit = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                Line(unit * 6.65f, unit * 7.1f, .15f);
            }
            switch (definition.Kind)
            {
                case BossKind.Varkhan:
                    Path(new(-3.7f, -2.8f), new(-4.6f, 0), new(-2.4f, 2.5f), new(-1.4f, .8f), new(0, 4.7f), new(2.8f, 1.6f), new(4.5f, -.6f), new(2.8f, -3.1f), new(0, -4f), new(-3.7f, -2.8f));
                    Path(new(-1.1f, -2.4f), new(0, 1.1f), new(1.9f, -1.7f), new(0, -3), new(-1.1f, -2.4f));
                    break;
                case BossKind.Nhalis:
                    for (int i = 0; i < 6; i++)
                    {
                        float a = i * Mathf.PI / 3;
                        var axis = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                        var side = new Vector2(-axis.y, axis.x);
                        Line(Vector2.zero, axis * 4.9f, .17f);
                        Line(axis * 2.9f, axis * 4f + side * 1.1f);
                        Line(axis * 2.9f, axis * 4f - side * 1.1f);
                    }
                    Ring(1.35f, 6);
                    break;
                case BossKind.Orgrim:
                    Ring(4.9f, 4, 45);
                    Ring(3.6f, 4, 0);
                    Ring(2.0f, 4, 45);
                    Line(new(-3, 0), new(3, 0));
                    Line(new(0, -3), new(0, 3));
                    break;
                case BossKind.Noctyr:
                    Ring(4.8f, 48);
                    Ring(3.25f, 40);
                    for (int i = 0; i < 3; i++)
                    {
                        float a = i * Mathf.PI * 2 / 3;
                        var d = new Vector2(Mathf.Cos(a), Mathf.Sin(a));
                        Line(d * 3.25f, d * 4.8f, .22f);
                    }
                    Ring(.95f, 16);
                    break;
                case BossKind.Aurex:
                    Path(new(1.8f, 4.8f), new(-2.8f, .9f), new(.2f, .9f), new(-2.0f, -4.7f), new(3.1f, -.2f), new(.1f, -.2f), new(1.8f, 4.8f));
                    break;
            }
            sigilMesh.Clear();
            sigilMesh.SetVertices(vertices);
            sigilMesh.SetTriangles(indices, 0);
            sigilMesh.RecalculateNormals();
            sigilMesh.RecalculateBounds();
        }

        public void PrepareDestructibleProps(
            Bounds roomBounds,
            float floorY,
            BossEnemy boss,
            PlayerController player,
            int pillarCount = 4,
            int barrelCount = 2)
        {
            ClearDestructibleProps();

            Vector3 center = new Vector3(roomBounds.center.x, floorY, roomBounds.center.z);
            Vector3 bossSpawn = boss != null ? boss.transform.position : center;
            Vector3 playerSpawn = player != null ? player.transform.position : center + Vector3.back * 5f;

            List<Vector3> pillarPositions = DestructibleArenaPillar.ComputeSafePillarPositions(
                roomBounds, floorY, bossSpawn, playerSpawn, Mathf.Clamp(pillarCount, 2, 4));

            for (int i = 0; i < pillarPositions.Count; i++)
            {
                DestructibleArenaPillar pillar = DestructibleArenaPillar.CreateProcedural(pillarPositions[i], transform);
                pillar.ShatteredByCharge += HandlePillarShatteredByCharge;
                pillar.SoulCrystalCollected += HandleCrystalCollected;
                spawnedPillars.Add(pillar);
            }

            Vector3[] barrelOffsets =
            {
                new Vector3(-4.8f, 0f, -1.2f),
                new Vector3(4.8f, 0f, 1.2f),
                new Vector3(-4.8f, 0f, 1.2f),
                new Vector3(4.8f, 0f, -1.2f)
            };

            int clampedBarrels = Mathf.Clamp(barrelCount, 0, 4);
            for (int i = 0; i < barrelOffsets.Length && spawnedBarrels.Count < clampedBarrels; i++)
            {
                Vector3 candidate = center + barrelOffsets[i];
                candidate.x = Mathf.Clamp(candidate.x, roomBounds.min.x + 1.8f, roomBounds.max.x - 1.8f);
                candidate.z = Mathf.Clamp(candidate.z, roomBounds.min.z + 1.8f, roomBounds.max.z - 1.8f);
                candidate.y = floorY;

                if (FlatSqrDist(candidate, bossSpawn) < 3.0f * 3.0f) continue;
                if (FlatSqrDist(candidate, playerSpawn) < 2.2f * 2.2f) continue;

                bool overlapsPillar = false;
                for (int p = 0; p < spawnedPillars.Count; p++)
                {
                    if (FlatSqrDist(candidate, spawnedPillars[p].transform.position) < 2.1f * 2.1f)
                    {
                        overlapsPillar = true;
                        break;
                    }
                }
                if (overlapsPillar) continue;

                TacticalBarrelDisplacer barrel = SpawnProceduralBarrel(candidate, roomBounds);
                spawnedBarrels.Add(barrel);
            }

            BindBoss(boss);
            BindPlayer(player);
        }

        public void BindBoss(BossEnemy boss)
        {
            if (boss == null || boundBosses.Contains(boss)) return;
            boundBosses.Add(boss);
            boss.ChargeProgressed += HandleBossChargeProgressed;
        }

        private void BindPlayer(PlayerController player)
        {
            if (boundPlayer != null && boundPlayer.Combat != null)
            {
                boundPlayer.Combat.OnRuneCast -= HandlePlayerRuneCast;
            }
            boundPlayer = player;
            if (boundPlayer != null && boundPlayer.Combat != null)
            {
                boundPlayer.Combat.OnRuneCast += HandlePlayerRuneCast;
            }
        }

        private void HandleBossChargeProgressed(BossEnemy boss, Vector3 position, float chargeRadius)
        {
            if (boss == null || boss.IsDead) return;
            for (int i = 0; i < spawnedPillars.Count; i++)
            {
                DestructibleArenaPillar pillar = spawnedPillars[i];
                if (pillar == null || pillar.IsShattered) continue;

                float hitRange = chargeRadius + pillar.PillarRadius;
                if (FlatSqrDist(position, pillar.transform.position) <= hitRange * hitRange)
                {
                    Vector3 impactDir = pillar.transform.position - position;
                    pillar.TryShatterByCharge(boss.gameObject, impactDir);
                }
            }
        }

        private void HandlePillarShatteredByCharge(DestructibleArenaPillar pillar, GameObject charger)
        {
            if (charger == null) return;
            BossEnemy boss = charger.GetComponent<BossEnemy>();
            if (boss == null) boss = charger.GetComponentInParent<BossEnemy>();
            if (boss != null && !boss.IsDead)
            {
                float stagger = pillar != null ? pillar.StaggerDurationOnCharge : 2.0f;
                boss.ApplyArenaStagger(stagger, 1.35f);
            }

            if (Application.isPlaying)
            {
                SafeHitStopController hitStop = FindAnyObjectByType<SafeHitStopController>();
                if (hitStop != null) hitStop.TriggerHitStop(0.06f);
                TraumaCameraShaker shaker = FindAnyObjectByType<TraumaCameraShaker>();
                if (shaker != null) shaker.AddTrauma(0.75f);
                CombatToast.Show(LocalizationService.Get("arena.pillar.stagger_toast", "Cột cổ đổ sập! Boss choáng 2s!"));
            }
        }

        private void HandleCrystalCollected(DestructibleArenaPillar pillar, GameObject collector)
        {
            if (collector == null) return;
            SoulLightController.AddSoulLightFor(collector, SoulLightController.MaxSoulLight);
            if (Application.isPlaying)
            {
                CombatToast.Show(LocalizationService.Get("arena.crystal.collected_toast", "Tinh Thạch Hồn Quang: Nạp đầy năng lượng!"));
            }
        }

        private void HandlePlayerRuneCast(RuneSkill skill)
        {
            if (skill == null || boundPlayer == null) return;
            if (skill.Effect != RuneEffect.Push && skill.Effect != RuneEffect.Pull) return;

            Vector3 origin = boundPlayer.transform.position;
            const float maxRangeSq = 6.5f * 6.5f;
            for (int i = 0; i < spawnedBarrels.Count; i++)
            {
                TacticalBarrelDisplacer barrel = spawnedBarrels[i];
                if (barrel == null) continue;
                if (FlatSqrDist(origin, barrel.transform.position) > maxRangeSq) continue;

                if (skill.Effect == RuneEffect.Push)
                {
                    barrel.PushFrom(origin, 5.5f, 15f, boundPlayer.gameObject);
                }
                else
                {
                    barrel.PullToward(origin, 4.5f, 15f, boundPlayer.gameObject);
                }
            }
        }

        private TacticalBarrelDisplacer SpawnProceduralBarrel(Vector3 position, Bounds roomBounds)
        {
            var barrelGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            barrelGo.name = "ArenaExplosiveBarrel";
            barrelGo.transform.SetParent(transform, false);
            barrelGo.transform.position = position + Vector3.up * 0.55f;
            barrelGo.transform.localScale = new Vector3(0.85f, 0.55f, 0.85f);

            var rend = barrelGo.GetComponent<Renderer>();
            if (rend != null)
            {
                Shader shader = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
                if (shader != null)
                {
                    var mat = new Material(shader);
                    mat.color = new Color(0.75f, 0.25f, 0.15f, 1f);
                    rend.sharedMaterial = mat;
                    runtimeBarrelMaterials.Add(mat);
                }
            }

            var hazard = barrelGo.AddComponent<ExplosiveBarrelHazard>();
            var displacer = hazard.GetOrAddDisplacer();
            displacer.SetArenaBounds(roomBounds);
            return displacer;
        }

        public void ClearDestructibleProps()
        {
            for (int i = 0; i < boundBosses.Count; i++)
            {
                if (boundBosses[i] != null)
                {
                    boundBosses[i].ChargeProgressed -= HandleBossChargeProgressed;
                }
            }
            boundBosses.Clear();

            if (boundPlayer != null && boundPlayer.Combat != null)
            {
                boundPlayer.Combat.OnRuneCast -= HandlePlayerRuneCast;
            }
            boundPlayer = null;

            for (int i = spawnedPillars.Count - 1; i >= 0; i--)
            {
                DestructibleArenaPillar pillar = spawnedPillars[i];
                if (pillar != null)
                {
                    pillar.ShatteredByCharge -= HandlePillarShatteredByCharge;
                    pillar.SoulCrystalCollected -= HandleCrystalCollected;
                    if (pillar.SpawnedCrystal != null)
                    {
                        DestroyProp(pillar.SpawnedCrystal);
                    }
                    DestroyProp(pillar.gameObject);
                }
            }
            spawnedPillars.Clear();

            for (int i = spawnedBarrels.Count - 1; i >= 0; i--)
            {
                TacticalBarrelDisplacer barrel = spawnedBarrels[i];
                if (barrel != null)
                {
                    DestroyProp(barrel.gameObject);
                }
            }
            spawnedBarrels.Clear();

            for (int i = runtimeBarrelMaterials.Count - 1; i >= 0; i--)
            {
                Material mat = runtimeBarrelMaterials[i];
                if (mat != null)
                {
                    DestroyUnityObject(mat);
                }
            }
            runtimeBarrelMaterials.Clear();
        }

        private static void DestroyProp(GameObject go)
        {
            DestroyUnityObject(go);
        }

        private static void DestroyUnityObject(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        private static float FlatSqrDist(Vector3 a, Vector3 b)
        {
            float dx = a.x - b.x;
            float dz = a.z - b.z;
            return dx * dx + dz * dz;
        }

        private void OnDestroy()
        {
            ClearDestructibleProps();
            if (sigilMesh != null)
            {
                DestroyUnityObject(sigilMesh);
                sigilMesh = null;
            }
        }
    }
}
