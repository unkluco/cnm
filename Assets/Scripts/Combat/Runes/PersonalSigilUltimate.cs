using LightSouls.Combat.Effects;
using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Combat.Runes
{
    public enum UltimateForm
    {
        Nova = 0,
        Meteor = 1,
        Vortex = 2
    }

    public enum UltimateElement
    {
        Ember = 0,
        Frost = 1,
        Storm = 2,
        Void = 3
    }

    public enum UltimateBonus
    {
        Leech = 0,
        Expose = 1,
        Chain = 2
    }

    public readonly struct PersonalSigilUltimateSpec
    {
        public readonly UltimateForm Form;
        public readonly UltimateElement Element;
        public readonly UltimateBonus Bonus;

        public PersonalSigilUltimateSpec(UltimateForm form, UltimateElement element, UltimateBonus bonus)
        {
            Form = form;
            Element = element;
            Bonus = bonus;
        }

        public static PersonalSigilUltimateSpec FromIndices(int formIndex, int elementIndex, int bonusIndex)
        {
            return new PersonalSigilUltimateSpec(
                (UltimateForm)Mathf.Clamp(formIndex, 0, 2),
                (UltimateElement)Mathf.Clamp(elementIndex, 0, 3),
                (UltimateBonus)Mathf.Clamp(bonusIndex, 0, 2));
        }
    }

    public readonly struct ResolvedUltimateStats
    {
        public readonly float DamageScale;
        public readonly float CooldownSeconds;
        public readonly float Radius;
        public readonly float Range;
        public readonly RuneForm Form;
        public readonly RuneEffect PrimaryEffect;
        public readonly UltimateBonus SecondaryBonus;
        public readonly CombatVfxElement VfxElement;
        public readonly Color AccentColor;

        public ResolvedUltimateStats(
            float damageScale,
            float cooldownSeconds,
            float radius,
            float range,
            RuneForm form,
            RuneEffect primaryEffect,
            UltimateBonus secondaryBonus,
            CombatVfxElement vfxElement,
            Color accentColor)
        {
            DamageScale = damageScale;
            CooldownSeconds = cooldownSeconds;
            Radius = radius;
            Range = range;
            Form = form;
            PrimaryEffect = primaryEffect;
            SecondaryBonus = secondaryBonus;
            VfxElement = vfxElement;
            AccentColor = accentColor;
        }
    }

    /// <summary>Composes 1 Form + 1 Element + 1 Bonus into a balanced, hard-capped Personal Sigil ultimate.</summary>
    public static class PersonalSigilUltimateComposer
    {
        public const float BaseCooldownSeconds = 14f;
        public const float MinCooldownSeconds = 12f;
        public const float MaxCooldownSeconds = 20f;
        public const float MinDamageScale = 1.20f;
        public const float MaxDamageScale = 2.60f;
        public const float MinRadius = 2.4f;
        public const float MaxRadius = 4.6f;
        public const float MaxBonusHeal = 14f;

        public static ResolvedUltimateStats Compose(PersonalSigilUltimateSpec spec)
        {
            float dmg = 1.75f;
            float cd = BaseCooldownSeconds;
            float radius = 3.2f;
            float range = 0f;
            RuneForm runeForm = RuneForm.Nova;

            switch (spec.Form)
            {
                case UltimateForm.Nova:
                    runeForm = RuneForm.Nova;
                    dmg = 1.70f;
                    radius = 3.6f;
                    range = 0f;
                    cd = 14f;
                    break;
                case UltimateForm.Meteor:
                    runeForm = RuneForm.TargetBurst;
                    dmg = 2.25f;
                    radius = 3.0f;
                    range = 7.5f;
                    cd = 16f;
                    break;
                case UltimateForm.Vortex:
                    runeForm = RuneForm.Nova;
                    dmg = 1.55f;
                    radius = 4.2f;
                    range = 6.0f;
                    cd = 15f;
                    break;
            }

            RuneEffect effect;
            CombatVfxElement vfxElement;
            Color accent;
            switch (spec.Element)
            {
                case UltimateElement.Ember:
                    effect = RuneEffect.Burn;
                    dmg += 0.20f;
                    vfxElement = CombatVfxElement.Ember;
                    accent = new Color32(255, 118, 42, 255);
                    break;
                case UltimateElement.Frost:
                    effect = RuneEffect.Freeze;
                    cd += 1.0f;
                    vfxElement = CombatVfxElement.Frost;
                    accent = new Color32(126, 214, 255, 255);
                    break;
                case UltimateElement.Storm:
                    effect = RuneEffect.Stun;
                    dmg += 0.15f;
                    vfxElement = CombatVfxElement.Storm;
                    accent = new Color32(250, 232, 110, 255);
                    break;
                default:
                    effect = RuneEffect.Pull;
                    radius += 0.35f;
                    vfxElement = CombatVfxElement.Void;
                    accent = new Color32(174, 118, 255, 255);
                    break;
            }

            switch (spec.Bonus)
            {
                case UltimateBonus.Leech:
                    dmg -= 0.10f;
                    cd += 0.5f;
                    break;
                case UltimateBonus.Expose:
                    cd += 0.5f;
                    break;
                case UltimateBonus.Chain:
                    dmg += 0.10f;
                    cd += 1.0f;
                    break;
            }

            return new ResolvedUltimateStats(
                Mathf.Clamp(dmg, MinDamageScale, MaxDamageScale),
                Mathf.Clamp(cd, MinCooldownSeconds, MaxCooldownSeconds),
                Mathf.Clamp(radius, MinRadius, MaxRadius),
                range,
                runeForm,
                effect,
                spec.Bonus,
                vfxElement,
                accent);
        }

        public static RuneSkill ToRuneSkill(PersonalSigilUltimateSpec spec, string customName = "Personal Sigil")
        {
            ResolvedUltimateStats stats = Compose(spec);
            float power = stats.PrimaryEffect switch
            {
                RuneEffect.Burn => 0.25f,
                RuneEffect.Pull => 2.5f,
                _ => 1.0f
            };
            float duration = stats.PrimaryEffect switch
            {
                RuneEffect.Burn => 3.5f,
                RuneEffect.Freeze => 1.8f,
                RuneEffect.Stun => 1.1f,
                _ => 0f
            };

            return new RuneSkill(
                RuneGlyph.Ring,
                string.IsNullOrWhiteSpace(customName) ? "Personal Sigil" : customName,
                stats.Form,
                stats.CooldownSeconds,
                stats.DamageScale,
                range: 1f,
                area: stats.Radius,
                effect: stats.PrimaryEffect,
                power: power,
                duration: duration);
        }
    }
}
