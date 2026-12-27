using System;
using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Runes;
using LightSouls.Combat.Weapons;
using LightSouls.Common;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LightSouls.MapGeneration.Tests
{
    public sealed class SoulGemAndUltimateTests
    {
        private readonly List<Object> _created = new List<Object>();

        [SetUp]
        public void SetUp()
        {
            SoulGemState.Reset();
            RunState.ClearCooldowns();
        }

        [TearDown]
        public void TearDown()
        {
            SoulGemState.Reset();
            RunState.ClearCooldowns();
            for (int i = _created.Count - 1; i >= 0; i--)
            {
                if (_created[i] != null)
                {
                    Object.DestroyImmediate(_created[i]);
                }
            }
            _created.Clear();

            var vfxObjects = Object.FindObjectsByType<ParticleSystem>(FindObjectsSortMode.None);
            for (int i = 0; i < vfxObjects.Length; i++)
            {
                if (vfxObjects[i] != null)
                {
                    Object.DestroyImmediate(vfxObjects[i].gameObject);
                }
            }
        }

        private GameObject Track(string name)
        {
            var go = new GameObject(name);
            _created.Add(go);
            return go;
        }

        [Test]
        public void UltimateComposer_All36CombinationsStayWithinBalanceCeilings()
        {
            int count = 0;
            foreach (UltimateForm form in Enum.GetValues(typeof(UltimateForm)))
            {
                foreach (UltimateElement elem in Enum.GetValues(typeof(UltimateElement)))
                {
                    foreach (UltimateBonus bonus in Enum.GetValues(typeof(UltimateBonus)))
                    {
                        var spec = new PersonalSigilUltimateSpec(form, elem, bonus);
                        ResolvedUltimateStats stats = PersonalSigilUltimateComposer.Compose(spec);
                        Assert.GreaterOrEqual(stats.DamageScale, PersonalSigilUltimateComposer.MinDamageScale);
                        Assert.LessOrEqual(stats.DamageScale, PersonalSigilUltimateComposer.MaxDamageScale);
                        Assert.GreaterOrEqual(stats.CooldownSeconds, PersonalSigilUltimateComposer.MinCooldownSeconds);
                        Assert.LessOrEqual(stats.CooldownSeconds, PersonalSigilUltimateComposer.MaxCooldownSeconds);
                        Assert.GreaterOrEqual(stats.Radius, PersonalSigilUltimateComposer.MinRadius);
                        Assert.LessOrEqual(stats.Radius, PersonalSigilUltimateComposer.MaxRadius);

                        RuneSkill skill = PersonalSigilUltimateComposer.ToRuneSkill(spec, "Test Ult");
                        Assert.AreEqual(stats.DamageScale, skill.DamageScale, 1e-4f);
                        Assert.AreEqual(stats.CooldownSeconds, skill.Cooldown, 1e-4f);
                        count++;
                    }
                }
            }

            Assert.AreEqual(36, count);
        }

        [Test]
        public void SoulGemState_EnforcesMax2Sockets_NoDuplicates_RefundsOnUnsocket_AndResetsCleanly()
        {
            const string weaponId = "weapon.iron_sword";
            SoulGemState.GrantGem(SoulGemId.Scatter, 1);
            SoulGemState.GrantGem(SoulGemId.Aftershock, 1);
            SoulGemState.GrantGem(SoulGemId.QuickSigil, 1);

            Assert.IsTrue(SoulGemState.TrySocket(weaponId, SoulGemId.Scatter));
            Assert.AreEqual(0, SoulGemState.GetOwnedCount(SoulGemId.Scatter));

            // Duplicate on same weapon must fail.
            SoulGemState.GrantGem(SoulGemId.Scatter, 1);
            Assert.IsFalse(SoulGemState.TrySocket(weaponId, SoulGemId.Scatter));

            Assert.IsTrue(SoulGemState.TrySocket(weaponId, SoulGemId.Aftershock));
            Assert.AreEqual(2, SoulGemState.GetSocketedGems(weaponId).Count);

            // Third gem must fail due to max 2 socket cap.
            Assert.IsFalse(SoulGemState.TrySocket(weaponId, SoulGemId.QuickSigil));

            // Unsocket refunds owned gem count.
            Assert.IsTrue(SoulGemState.TryUnsocket(weaponId, SoulGemId.Scatter, refundOwned: true));
            Assert.AreEqual(2, SoulGemState.GetOwnedCount(SoulGemId.Scatter));
            Assert.AreEqual(1, SoulGemState.GetSocketedGems(weaponId).Count);

            SoulGemState.Reset();
            Assert.AreEqual(0, SoulGemState.GetSocketedGems(weaponId).Count);
            Assert.AreEqual(0, SoulGemState.GetOwnedCount(SoulGemId.Scatter));
        }

        [Test]
        public void SoulGemMutator_EquipAndUnsocketHasZeroStatDrift_AndNeverMutatesBaseSkill()
        {
            var baseSkill = new RuneSkill(
                RuneGlyph.Cleave, "Base Cleave", RuneForm.Weapon, cooldown: 5.0f, damage: 1.2f,
                range: 1.0f, area: 1.5f, arc: 90f, extra: 0, spread: 10f, pierce: 0);

            SoulGemMutationPlan before = SoulGemMutator.ApplyMutations(baseSkill, Array.Empty<SoulGemId>());
            Assert.AreSame(baseSkill, before.MutatedSkill);

            var equipped = new[] { SoulGemId.Scatter, SoulGemId.QuickSigil };
            SoulGemMutationPlan during = SoulGemMutator.ApplyMutations(baseSkill, equipped);
            Assert.AreNotSame(baseSkill, during.MutatedSkill);

            // Base skill must remain untouched.
            Assert.AreEqual(5.0f, baseSkill.Cooldown, 1e-5f);
            Assert.AreEqual(1.2f, baseSkill.DamageScale, 1e-5f);
            Assert.AreEqual(0, baseSkill.ExtraHits);
            Assert.AreEqual(10f, baseSkill.Spread, 1e-5f);

            // After unsocketing everything, re-evaluation yields exact base stats with zero drift.
            SoulGemMutationPlan after = SoulGemMutator.ApplyMutations(baseSkill, Array.Empty<SoulGemId>());
            Assert.AreEqual(5.0f, after.MutatedSkill.Cooldown, 1e-5f);
            Assert.AreEqual(1.2f, after.MutatedSkill.DamageScale, 1e-5f);
            Assert.AreEqual(0, after.MutatedSkill.ExtraHits);
            Assert.AreEqual(10f, after.MutatedSkill.Spread, 1e-5f);
        }

        [Test]
        public void SoulGemMutator_AllSixGemsApplyExpectedParameterAndBehaviorMutations()
        {
            var baseSkill = new RuneSkill(
                RuneGlyph.Thrust, "Test Bolt", RuneForm.Weapon, cooldown: 5.0f, damage: 1.0f, spread: 12f, pierce: 0);

            var scatter = SoulGemMutator.ApplyMutations(baseSkill, new[] { SoulGemId.Scatter });
            Assert.AreEqual(2, scatter.MutatedSkill.ExtraHits);
            Assert.AreEqual(30f, scatter.MutatedSkill.Spread, 1e-4f);
            Assert.AreEqual(0.86f, scatter.MutatedSkill.DamageScale, 1e-4f);

            var aftershock = SoulGemMutator.ApplyMutations(baseSkill, new[] { SoulGemId.Aftershock });
            Assert.IsTrue(aftershock.TriggerAftershock);
            Assert.AreEqual(0.6f, aftershock.AftershockDelay, 1e-4f);

            var pull = SoulGemMutator.ApplyMutations(baseSkill, new[] { SoulGemId.VortexPull });
            Assert.IsTrue(pull.TriggerVortexPull);
            Assert.Greater(pull.PullRadius, 0f);

            var pierce = SoulGemMutator.ApplyMutations(baseSkill, new[] { SoulGemId.ArmorPierce });
            Assert.AreEqual(2, pierce.MutatedSkill.PierceBonus);
            Assert.IsTrue(pierce.TriggerArmorExpose);

            var ember = SoulGemMutator.ApplyMutations(baseSkill, new[] { SoulGemId.LingeringEmber });
            Assert.IsTrue(ember.TriggerLingeringEmber);
            Assert.AreEqual(3.0f, ember.EmberDuration, 1e-4f);

            var quick = SoulGemMutator.ApplyMutations(baseSkill, new[] { SoulGemId.QuickSigil });
            Assert.AreEqual(0.80f, quick.CooldownMultiplier, 1e-4f);
            Assert.AreEqual(4.0f, quick.MutatedSkill.Cooldown, 1e-4f);
        }

        [Test]
        public void SoulGemState_BossAndCursedDropRollIsDeterministicAndCoversAllSixGems()
        {
            var seen = new HashSet<SoulGemId>();
            for (int seed = 0; seed < 200; seed++)
            {
                SoulGemId a = SoulGemState.RollBossOrCursedDrop(seed, true);
                SoulGemId b = SoulGemState.RollBossOrCursedDrop(seed, true);
                Assert.AreEqual(a, b, "Drop roll must be deterministic.");
                seen.Add(a);
                seen.Add(SoulGemState.RollBossOrCursedDrop(seed, false));
            }
            Assert.AreEqual(SoulGemState.GemCount, seen.Count, "Expected drop table to cover all 6 Soul Gems.");
        }

        [Test]
        public void ExecutePersonalSigilUltimate_DealsBoundedDamageAndAppliesSecondaryBonus()
        {
            GameObject owner = Track("SigilOwner");
            owner.tag = "Player";
            var ownerHealth = owner.AddComponent<HealthComponent>();
            ownerHealth.TakeDamage(new DamageInfo(50f, null, Vector3.zero));
            float hpBefore = ownerHealth.CurrentHealth;

            var weaponData = ScriptableObject.CreateInstance<WeaponDataSO>();
            _created.Add(weaponData);
            var weapon = owner.AddComponent<MeleeWeapon>();
            weapon.SetData(weaponData);

            GameObject enemy = Track("SigilEnemy");
            enemy.layer = 7;
            enemy.transform.position = new Vector3(1.5f, 0f, 0f);
            var col = enemy.AddComponent<BoxCollider>();
            col.size = Vector3.one;
            var enemyHealth = enemy.AddComponent<HealthComponent>();
            float enemyHpBefore = enemyHealth.CurrentHealth;

            var spec = new PersonalSigilUltimateSpec(UltimateForm.Nova, UltimateElement.Ember, UltimateBonus.Leech);
            bool ok = RuneSkillExecutor.ExecutePersonalSigilUltimate(
                weapon, owner.transform, Vector3.right, enemy.transform, 1 << 7, owner, spec, out string feedback);

            Assert.IsTrue(ok);
            Assert.IsNotEmpty(feedback);
            Assert.Less(enemyHealth.CurrentHealth, enemyHpBefore, "Expected enemy to take damage from Personal Sigil ultimate.");
            Assert.Greater(ownerHealth.CurrentHealth, hpBefore, "Expected Leech bonus to heal attacker.");
            Assert.LessOrEqual(ownerHealth.CurrentHealth - hpBefore, PersonalSigilUltimateComposer.MaxBonusHeal + 0.01f);
        }
    }
}
