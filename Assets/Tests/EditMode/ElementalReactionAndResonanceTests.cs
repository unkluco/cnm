using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Enemies;
using LightSouls.Combat.Runes;
using LightSouls.Combat.Weapons;
using LightSouls.Common;
using LightSouls.MapGeneration.Hazards;
using NUnit.Framework;
using UnityEngine;

namespace LightSouls.MapGeneration.Tests
{
    public class ElementalReactionAndResonanceTests
    {
        private sealed class DummyEnemy : EnemyBase
        {
            protected override void HandleBehavior(float distanceToPlayer) { }
            protected override void ExecuteAttack() { }
        }

        private readonly List<GameObject> _created = new List<GameObject>();

        [SetUp]
        public void SetUp()
        {
            TerrainReactionRegistry.Clear();
            ElementalReactionResolver.ResetState();
            RuneResonanceTracker.ResetState();
        }

        [TearDown]
        public void TearDown()
        {
            TerrainReactionRegistry.Clear();
            ElementalReactionResolver.ResetState();
            RuneResonanceTracker.ResetState();

            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null)
                {
                    Object.DestroyImmediate(_created[i]);
                }
            }
            _created.Clear();

            // Clean up any VFX particle GameObjects spawned by WeaponHitResolver/VfxFactory during EditMode tests.
            var allObjects = Object.FindObjectsByType<Transform>(FindObjectsSortMode.None);
            for (int i = 0; i < allObjects.Length; i++)
            {
                Transform t = allObjects[i];
                if (t == null || t.parent != null) continue;
                string name = t.gameObject.name;
                if (name.StartsWith("VFX_") || name == "ArcaneGroundPulse" || name == "WaterChain")
                {
                    Object.DestroyImmediate(t.gameObject);
                }
            }
        }

        private GameObject Track(GameObject go)
        {
            _created.Add(go);
            return go;
        }

        private static void InvokeLifecycle(Component target, string methodName)
        {
            var type = target.GetType();
            while (type != null)
            {
                var method = type.GetMethod(methodName,
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.DeclaredOnly);
                if (method != null)
                {
                    method.Invoke(target, null);
                    return;
                }
                type = type.BaseType;
            }
        }

        private DummyEnemy CreateEnemy(string name, Vector3 position, float maxHealth = 200f)
        {
            var go = Track(new GameObject(name));
            go.layer = 7;
            go.transform.position = position;

            var capsule = go.AddComponent<CapsuleCollider>();
            capsule.center = Vector3.up * 0.9f;
            capsule.height = 1.8f;
            capsule.radius = 0.45f;

            var health = go.AddComponent<HealthComponent>();
            var enemy = go.AddComponent<DummyEnemy>();
            InvokeLifecycle(enemy, "Awake");
            if (!Mathf.Approximately(health.MaxHealth, maxHealth))
            {
                health.ScaleMaximum(maxHealth / Mathf.Max(1f, health.MaxHealth));
            }
            Physics.SyncTransforms();
            return enemy;
        }

        private GameObject CreateWaterZone(string name, Vector3 center, Vector3 size)
        {
            var go = Track(new GameObject(name));
            go.layer = HazardZoneBase.HazardLayer;
            go.transform.position = center;
            var box = go.AddComponent<BoxCollider>();
            box.isTrigger = true;
            box.size = size;
            var zone = go.AddComponent<WaterHazardZone>();
            InvokeLifecycle(zone, "OnEnable");
            Physics.SyncTransforms();
            return go;
        }

        [Test]
        public void TerrainReactionRegistry_SupportsRegisterUpdateQueryUnregisterClear()
        {
            var initialBounds = new Bounds(new Vector3(0f, 0f, 0f), new Vector3(4f, 0.5f, 4f));
            TerrainReactionRegistry.Register(42, TerrainReactionKind.None, initialBounds);
            Assert.AreEqual(0, TerrainReactionRegistry.Count);

            TerrainReactionRegistry.Register(101, TerrainReactionKind.Water, initialBounds);
            Assert.AreEqual(1, TerrainReactionRegistry.Count);
            Assert.IsTrue(TerrainReactionRegistry.IsPointIn(new Vector3(1f, 0.5f, -1f), TerrainReactionKind.Water));
            Assert.IsTrue(TerrainReactionRegistry.IsPointIn(new Vector3(1f, 2.0f, -1f), TerrainReactionKind.Water, 2f));
            Assert.IsFalse(TerrainReactionRegistry.IsPointIn(new Vector3(1f, 3.5f, -1f), TerrainReactionKind.Water, 2f));
            Assert.IsFalse(TerrainReactionRegistry.IsPointIn(new Vector3(5f, 0f, 0f), TerrainReactionKind.Water));
            Assert.IsFalse(TerrainReactionRegistry.IsPointIn(Vector3.zero, TerrainReactionKind.Lava));

            var movedBounds = new Bounds(new Vector3(10f, 0f, 10f), new Vector3(4f, 0.5f, 4f));
            TerrainReactionRegistry.Register(101, TerrainReactionKind.Lava, movedBounds);
            Assert.AreEqual(1, TerrainReactionRegistry.Count);
            Assert.IsFalse(TerrainReactionRegistry.IsPointIn(Vector3.zero, TerrainReactionKind.Water));
            Assert.IsTrue(TerrainReactionRegistry.TryGetZoneAt(new Vector3(10f, 0f, 10f), TerrainReactionKind.Lava, out Bounds found));
            Assert.AreEqual(movedBounds.center, found.center);

            TerrainReactionRegistry.Unregister(101);
            Assert.AreEqual(0, TerrainReactionRegistry.Count);

            TerrainReactionRegistry.Register(1, TerrainReactionKind.Water, initialBounds);
            TerrainReactionRegistry.Register(2, TerrainReactionKind.Spike, movedBounds);
            Assert.AreEqual(2, TerrainReactionRegistry.Count);
            TerrainReactionRegistry.Clear();
            Assert.AreEqual(0, TerrainReactionRegistry.Count);
        }

        [Test]
        public void WaterHazardZone_RegistersOnEnableAndUnregistersOnDisable()
        {
            GameObject waterGo = CreateWaterZone("TestWaterZone", new Vector3(20f, 0f, 20f), new Vector3(6f, 1f, 6f));
            WaterHazardZone zone = waterGo.GetComponent<WaterHazardZone>();
            Assert.AreEqual(1, TerrainReactionRegistry.Count);
            Assert.IsTrue(TerrainReactionRegistry.IsPointIn(new Vector3(20f, 0f, 20f), TerrainReactionKind.Water));

            InvokeLifecycle(zone, "OnDisable");
            waterGo.SetActive(false);
            Assert.AreEqual(0, TerrainReactionRegistry.Count);
            Assert.IsFalse(TerrainReactionRegistry.IsPointIn(new Vector3(20f, 0f, 20f), TerrainReactionKind.Water));

            waterGo.SetActive(true);
            InvokeLifecycle(zone, "OnEnable");
            Assert.AreEqual(1, TerrainReactionRegistry.Count);
            Assert.IsTrue(TerrainReactionRegistry.IsPointIn(new Vector3(22f, 0.2f, 21f), TerrainReactionKind.Water));
        }

        [Test]
        public void WallSlam_DetectsStaticAndTemporaryWalls_AndEnforcesCapStunExposeCooldownNonRecursive()
        {
            // Static wall on layer 8.
            var staticWall = Track(new GameObject("TestStaticWall"));
            staticWall.layer = 8;
            staticWall.transform.position = new Vector3(2f, 1f, 0f);
            var wallCol = staticWall.AddComponent<BoxCollider>();
            wallCol.size = new Vector3(0.5f, 3f, 6f);
            Physics.SyncTransforms();

            bool hitStatic = WeaponTactics.DetectWallImpact(Vector3.zero, Vector3.right, 3f, 0.4f, out Vector3 staticPoint, out bool hitStaticTemp);
            Assert.IsTrue(hitStatic);
            Assert.IsFalse(hitStaticTemp);
            Assert.Greater(staticPoint.x, 1f);

            // Temporary rune wall on layer 8.
            var tempWall = Track(new GameObject("TestTempWall"));
            tempWall.layer = 8;
            tempWall.transform.position = new Vector3(-2f, 1f, 0f);
            var tempCol = tempWall.AddComponent<BoxCollider>();
            tempCol.size = new Vector3(0.5f, 3f, 6f);
            tempWall.AddComponent<TemporaryRuneWall>();
            Physics.SyncTransforms();

            bool hitTemp = WeaponTactics.DetectWallImpact(Vector3.zero, Vector3.left, 3f, 0.4f, out Vector3 tempPoint, out bool isTempWall);
            Assert.IsTrue(hitTemp);
            Assert.IsTrue(isTempWall);
            Assert.Less(tempPoint.x, -1f);

            // Damage cap math check.
            Assert.AreEqual(24f, ElementalReactionResolver.ComputeWallSlamDamage(500f, false));
            Assert.AreEqual(24f, ElementalReactionResolver.ComputeWallSlamDamage(500f, true));
            Assert.AreEqual(6f, ElementalReactionResolver.ComputeWallSlamDamage(-10f, false));
            Assert.Greater(ElementalReactionResolver.ComputeWallSlamDamage(20f, true),
                ElementalReactionResolver.ComputeWallSlamDamage(20f, false));

            // Trigger wall slam + non-recursive guard + cooldown + stun + expose.
            DummyEnemy enemy = CreateEnemy("SlamTarget", new Vector3(1.2f, 0f, 0f), 300f);
            DummyEnemy nestedEnemy = CreateEnemy("NestedTarget", new Vector3(10f, 0f, 10f), 300f);
            var health = enemy.GetComponent<HealthComponent>();

            bool recursiveResult = true;
            int eventCount = 0;
            ElementalReactionEvent lastEvent = default;
            System.Action<ElementalReactionEvent> handler = evt =>
            {
                eventCount++;
                lastEvent = evt;
                recursiveResult = ElementalReactionResolver.TryTriggerWallSlam(null, nestedEnemy, nestedEnemy.transform.position, false, 30f, out _);
            };

            ElementalReactionResolver.ReactionTriggered += handler;
            try
            {
                bool triggered = ElementalReactionResolver.TryTriggerWallSlam(null, enemy, staticPoint, false, 200f, out float bonusDamage);
                Assert.IsTrue(triggered);
                Assert.AreEqual(ElementalReactionResolver.WallSlamMaxBonusDamage, bonusDamage);
                Assert.AreEqual(1, eventCount);
                Assert.AreEqual(ElementalReactionKind.WallSlam, lastEvent.Kind);
                Assert.IsFalse(recursiveResult, "Reaction resolver must block recursive reaction calls.");
                Assert.IsTrue(enemy.IsStunned, "Wall slam must stun the enemy.");
                Assert.AreEqual(300f - 24f, health.CurrentHealth, 0.01f);

                // Verify 1.18x expose multiplier is active.
                float beforeExposeHit = health.CurrentHealth;
                health.TakeDamage(new DamageInfo(100f, null, enemy.transform.position));
                Assert.AreEqual(118f, beforeExposeHit - health.CurrentHealth, 0.01f);

                // Immediate retry on same target must obey cooldown.
                bool secondTrigger = ElementalReactionResolver.TryTriggerWallSlam(null, enemy, staticPoint, true, 50f, out _);
                Assert.IsFalse(secondTrigger, "Wall slam must obey per-target cooldown.");
            }
            finally
            {
                ElementalReactionResolver.ReactionTriggered -= handler;
            }
        }

        [Test]
        public void WaterChain_ArcsUpToFourTargetsInWater_SkipsOutside_CapsDamageAndCooldown()
        {
            CreateWaterZone("WaterPool", new Vector3(0f, 0f, 0f), new Vector3(10f, 1f, 10f));

            DummyEnemy primary = CreateEnemy("Primary", new Vector3(0f, 0f, 0f), 200f);
            var inWater = new List<DummyEnemy>();
            for (int i = 0; i < 6; i++)
            {
                inWater.Add(CreateEnemy("InWater_" + i, new Vector3(1f + i * 0.6f, 0f, 0.5f * (i % 2)), 200f));
            }
            DummyEnemy outside = CreateEnemy("Outside", new Vector3(12f, 0f, 0f), 200f);
            Physics.SyncTransforms();

            bool triggered = ElementalReactionResolver.TryTriggerWaterChain(null, primary.gameObject, 200f, out int arcedCount);
            Assert.IsTrue(triggered);
            Assert.AreEqual(ElementalReactionResolver.WaterChainMaxTargets, arcedCount);

            int damagedInWater = 0;
            foreach (DummyEnemy e in inWater)
            {
                float dmg = 200f - e.GetComponent<HealthComponent>().CurrentHealth;
                if (dmg > 0f)
                {
                    damagedInWater++;
                    Assert.LessOrEqual(dmg, ElementalReactionResolver.WaterChainMaxDamage + 0.01f);
                }
            }
            Assert.AreEqual(4, damagedInWater);
            Assert.AreEqual(200f, primary.GetComponent<HealthComponent>().CurrentHealth, 0.01f, "Primary target must not be self-arced.");
            Assert.AreEqual(200f, outside.GetComponent<HealthComponent>().CurrentHealth, 0.01f, "Enemy outside water must be skipped.");

            // Global cooldown check.
            bool second = ElementalReactionResolver.TryTriggerWaterChain(null, primary.gameObject, 50f, out int secondArcs);
            Assert.IsFalse(second);
            Assert.AreEqual(0, secondArcs);
        }

        [Test]
        public void ThermalShatter_ConsumesFreeze_HitsMaxSixWithinRadius_CapsDamage()
        {
            DummyEnemy primary = CreateEnemy("FrozenPrimary", Vector3.zero, 200f);
            var nearby = new List<DummyEnemy> { primary };
            for (int i = 0; i < 7; i++)
            {
                float angle = i * Mathf.PI * 2f / 7f;
                nearby.Add(CreateEnemy("Near_" + i, new Vector3(Mathf.Cos(angle) * 2.0f, 0f, Mathf.Sin(angle) * 2.0f), 200f));
            }
            DummyEnemy far = CreateEnemy("Far", new Vector3(5.0f, 0f, 0f), 200f);
            Physics.SyncTransforms();

            var status = StatusEffectReceiver.GetOrAdd(primary.gameObject);
            Assert.IsFalse(status.IsFrozen);
            Assert.IsFalse(ElementalReactionResolver.TryTriggerThermalShatter(null, primary.gameObject, 50f, out _));

            // Case 1: Freeze -> Burn (Freeze consumed).
            status.ApplyFreeze(3f);
            Assert.IsTrue(status.IsFrozen);
            bool triggered = ElementalReactionResolver.TryTriggerThermalShatter(null, primary.gameObject, 200f, out int hitCount);
            Assert.IsTrue(triggered);
            Assert.IsFalse(status.IsFrozen, "Thermal Shatter must consume Freeze.");
            Assert.AreEqual(ElementalReactionResolver.ThermalShatterMaxTargets, hitCount);

            int damagedCount = 0;
            foreach (DummyEnemy e in nearby)
            {
                float dmg = 200f - e.GetComponent<HealthComponent>().CurrentHealth;
                if (dmg > 0f)
                {
                    damagedCount++;
                    Assert.LessOrEqual(dmg, ElementalReactionResolver.ThermalShatterMaxDamage + 0.01f);
                }
            }
            Assert.AreEqual(6, damagedCount);
            Assert.AreEqual(200f, far.GetComponent<HealthComponent>().CurrentHealth, 0.01f, "Enemy beyond 3.2m must not be hit.");

            // Case 2: Burn -> Freeze on another enemy also triggers Thermal Shatter cleanly.
            DummyEnemy secondTarget = CreateEnemy("BurnThenFreeze", new Vector3(15f, 0f, 0f), 200f);
            Physics.SyncTransforms();
            var secondStatus = StatusEffectReceiver.GetOrAdd(secondTarget.gameObject);
            secondStatus.ApplyBurn(5f, 3f, null);
            Assert.IsTrue(secondStatus.IsBurning);
            secondStatus.ApplyFreeze(2.5f);
            Assert.IsTrue(secondStatus.IsFrozen);
            bool secondTriggered = ElementalReactionResolver.TryTriggerThermalShatter(null, secondTarget.gameObject, 20f, out int secondHits);
            Assert.IsTrue(secondTriggered);
            Assert.IsFalse(secondStatus.IsFrozen);
            Assert.AreEqual(1, secondHits);
            Assert.AreEqual(200f - 21f, secondTarget.GetComponent<HealthComponent>().CurrentHealth, 0.01f);
        }

        [Test]
        public void RuneResonanceTracker_TriggersAllFourPairs_ConsumesState_RespectsWindowAndMismatch()
        {
            var owner = Track(new GameObject("Caster"));
            int eventCount = 0;
            System.Action<GameObject, RuneResonanceResult> handler = (_, __) => eventCount++;
            RuneResonanceTracker.ResonanceTriggered += handler;

            try
            {
                // 1) VortexCremation: Pull -> Burn
                var pull = new RuneSkill(RuneGlyph.Vortex, "Pull", RuneForm.Nova, 3f, 1f, effect: RuneEffect.Pull);
                var burn = new RuneSkill(RuneGlyph.Flame, "Burn", RuneForm.Weapon, 3f, 1f, effect: RuneEffect.Burn);
                Assert.IsFalse(RuneResonanceTracker.EvaluateAndRecord(owner, pull, 10.0f, out _));
                Assert.IsTrue(RuneResonanceTracker.EvaluateAndRecord(owner, burn, 12.0f, out RuneResonanceResult r1));
                Assert.AreEqual(RuneResonanceKind.VortexCremation, r1.Kind);
                Assert.AreEqual(1.22f, r1.DamageMultiplier, 0.001f);

                // Prior state must be consumed so immediately chaining another Burn does not re-trigger.
                Assert.IsFalse(RuneResonanceTracker.EvaluateAndRecord(owner, burn, 12.5f, out _));

                // 2) FrostShock: Freeze -> Chain
                var freeze = new RuneSkill(RuneGlyph.Ring, "Freeze", RuneForm.Weapon, 3f, 1f, effect: RuneEffect.Freeze);
                var chain = new RuneSkill(RuneGlyph.Lightning, "Chain", RuneForm.Lane, 3f, 1f, effect: RuneEffect.Chain);
                Assert.IsFalse(RuneResonanceTracker.EvaluateAndRecord(owner, freeze, 20.0f, out _));
                Assert.IsTrue(RuneResonanceTracker.EvaluateAndRecord(owner, chain, 22.5f, out RuneResonanceResult r2));
                Assert.AreEqual(RuneResonanceKind.FrostShock, r2.Kind);
                Assert.AreEqual(1.25f, r2.DamageMultiplier, 0.001f);

                // 3) BastionCrush: Push -> StoneWall
                var push = new RuneSkill(RuneGlyph.Wave, "Push", RuneForm.Weapon, 3f, 1f, effect: RuneEffect.Push);
                var wall = new RuneSkill(RuneGlyph.Wall, "Wall", RuneForm.StoneWall, 5f, 0f);
                Assert.IsFalse(RuneResonanceTracker.EvaluateAndRecord(owner, push, 30.0f, out _));
                Assert.IsTrue(RuneResonanceTracker.EvaluateAndRecord(owner, wall, 31.0f, out RuneResonanceResult r3));
                Assert.AreEqual(RuneResonanceKind.BastionCrush, r3.Kind);
                Assert.AreEqual(1.20f, r3.DamageMultiplier, 0.001f);

                // 4) ShatterExpose: Expose -> Sector
                var expose = new RuneSkill(RuneGlyph.Thrust, "Expose", RuneForm.Weapon, 3f, 1f, effect: RuneEffect.Expose);
                var sector = new RuneSkill(RuneGlyph.Cleave, "Sector", RuneForm.Sector, 3f, 1f);
                Assert.IsFalse(RuneResonanceTracker.EvaluateAndRecord(owner, expose, 40.0f, out _));
                Assert.IsTrue(RuneResonanceTracker.EvaluateAndRecord(owner, sector, 42.0f, out RuneResonanceResult r4));
                Assert.AreEqual(RuneResonanceKind.ShatterExpose, r4.Kind);
                Assert.AreEqual(1.20f, r4.DamageMultiplier, 0.001f);

                Assert.AreEqual(4, eventCount);

                // Window expiry (> 2.5s).
                Assert.IsFalse(RuneResonanceTracker.EvaluateAndRecord(owner, pull, 50.0f, out _));
                Assert.IsFalse(RuneResonanceTracker.EvaluateAndRecord(owner, burn, 52.6f, out _));

                // Non-matching pair does not trigger.
                var leech = new RuneSkill(RuneGlyph.Crescent, "Leech", RuneForm.Weapon, 3f, 1f, effect: RuneEffect.Leech);
                Assert.IsFalse(RuneResonanceTracker.EvaluateAndRecord(owner, leech, 60.0f, out _));
                Assert.IsFalse(RuneResonanceTracker.EvaluateAndRecord(owner, push, 61.0f, out _));
                Assert.AreEqual(4, eventCount);

                // Dash is ignored and must not overwrite pending Pull cast.
                Assert.IsFalse(RuneResonanceTracker.EvaluateAndRecord(owner, pull, 70.0f, out _));
                Assert.IsFalse(RuneResonanceTracker.EvaluateAndRecord(owner, RuneSkillCatalog.DashSkill, 70.5f, out _));
                Assert.IsTrue(RuneResonanceTracker.EvaluateAndRecord(owner, burn, 71.0f, out RuneResonanceResult afterDash));
                Assert.AreEqual(RuneResonanceKind.VortexCremation, afterDash.Kind);
            }
            finally
            {
                RuneResonanceTracker.ResonanceTriggered -= handler;
                RuneResonanceTracker.ResetState();
            }
        }
    }
}
