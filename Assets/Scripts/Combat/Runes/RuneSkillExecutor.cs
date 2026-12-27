using System.Collections.Generic;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Enemies;
using LightSouls.Combat.Stats;
using LightSouls.Combat.UI;
using LightSouls.Combat.Weapons;
using LightSouls.Common;
using LightSouls.Common.Localization;
using UnityEngine;

namespace LightSouls.Combat.Runes
{
    /// <summary>One impact budget shared by all strikes/projectiles of a cast.</summary>
    public sealed class RuneImpact
    {
        public readonly RuneSkill Skill;
        private readonly HashSet<IDamageable> affected=new HashSet<IDamageable>();
        private readonly bool bonusArmorExpose;
        private readonly float exposeMultiplier;
        private readonly float exposeDuration;
        private readonly UltimateBonus? ultimateBonus;
        private bool chained,charmed,ultChained;
        private float healed,ultHealed;
        public RuneImpact(RuneSkill skill,bool bonusArmorExpose=false,float exposeMultiplier=1.15f,float exposeDuration=3f,UltimateBonus? ultimateBonus=null)
        {
            Skill=skill;
            this.bonusArmorExpose=bonusArmorExpose;
            this.exposeMultiplier=exposeMultiplier;
            this.exposeDuration=exposeDuration;
            this.ultimateBonus=ultimateBonus;
        }

        public void OnHit(WeaponHitContext context)
        {
            if(context.DamageDealt<=0||context.Attacker==null||context.Target==null||
                !affected.Add(context.Damageable))return;
            var enemy=context.Target.GetComponent<EnemyBase>();
            var health=context.Target.GetComponent<HealthComponent>();
            Color color=context.Weapon!=null?context.Weapon.WeaponColor:DarkFantasyTheme.Gold;
            if(bonusArmorExpose&&health!=null&&context.Damageable!=null&&!context.Damageable.IsDead)
            {
                health.Expose(Mathf.Clamp(exposeMultiplier,1.08f,1.25f),Mathf.Min(exposeDuration,4f));
            }
            if(ultimateBonus.HasValue)
            {
                ApplyUltimateBonus(context,health,color,ultimateBonus.Value);
            }
            if(Skill.Effect==RuneEffect.None)return;
            float power=Skill.Power,duration=Skill.Duration;
            bool applied=false;
            if(Skill.Effect==RuneEffect.Leech)
            {
                var ownerHealth=context.Attacker.GetComponent<HealthComponent>();
                if(ownerHealth!=null&&!ownerHealth.IsDead)
                {
                    float amount=Mathf.Min(context.DamageDealt*Mathf.Clamp(power,.05f,.30f),Mathf.Max(0f,8f-healed));
                    float previous=ownerHealth.CurrentHealth;ownerHealth.Heal(amount);healed+=Mathf.Max(0,ownerHealth.CurrentHealth-previous);
                    if(amount>0)VfxFactory.TimedAura(context.Attacker.transform,"RuneLeech",new Color(.83f,.27f,.38f),.55f,16f,.45f);
                }
                return;
            }
            if(context.Damageable==null||context.Damageable.IsDead||enemy!=null&&enemy.IsCharmed)return;
            Vector3 away=context.Target.transform.position-context.Attacker.transform.position;
            switch(Skill.Effect)
            {
                case RuneEffect.Push:
                    applied=WeaponTactics.TryDisplace(enemy,away,power,out var pushOutcome);
                    if(pushOutcome.HitWall)
                    {
                        ElementalReactionResolver.TryTriggerWallSlam(context.Attacker,enemy,pushOutcome.ImpactPoint,
                            pushOutcome.HitTemporaryRuneWall,context.DamageDealt,out _);
                        applied=true;
                    }
                    break;
                case RuneEffect.Pull: applied=WeaponTactics.TryDisplace(enemy,-away,Mathf.Min(power,Mathf.Max(.6f,away.magnitude-1.3f)));break;
                case RuneEffect.Freeze:
                    var frost=StatusEffectReceiver.GetOrAdd(context.Target);
                    if(frost!=null)
                    {
                        bool wasBurning=frost.IsBurning;
                        frost.ApplyFreeze(duration);
                        applied=true;
                        if(wasBurning)
                        {
                            ElementalReactionResolver.TryTriggerThermalShatter(context.Attacker,context.Target,context.DamageDealt,out _);
                        }
                    }
                    break;
                case RuneEffect.Slow:
                    StatusEffectReceiver.GetOrAdd(context.Target).ApplySlow(Mathf.Clamp(power,.40f,.85f),Mathf.Clamp(duration,1,4));applied=true;break;
                case RuneEffect.Stun:
                    applied=StatusEffectReceiver.GetOrAdd(context.Target).TryStun(Mathf.Min(duration,1.5f));break;
                case RuneEffect.Burn:
                    var burnReceiver=StatusEffectReceiver.GetOrAdd(context.Target);
                    if(burnReceiver!=null)
                    {
                        bool wasFrozen=burnReceiver.IsFrozen;
                        burnReceiver.ApplyBurn(Mathf.Clamp(context.DamageDealt*power,.3f,11f),Mathf.Min(3.5f,duration),context.Attacker);
                        applied=true;
                        if(wasFrozen)
                        {
                            ElementalReactionResolver.TryTriggerThermalShatter(context.Attacker,context.Target,context.DamageDealt,out _);
                        }
                    }
                    break;
                case RuneEffect.Expose:
                    if(health!=null){health.Expose(Mathf.Clamp(power,1.08f,1.22f),Mathf.Min(duration,4));VfxFactory.TimedAura(context.Target.transform,"RuneArmorCrack",color,duration,14f,.5f);applied=true;}break;
                case RuneEffect.Charm:
                    if(!charmed&&enemy!=null){charmed=enemy.TryCharm(context.Attacker,Mathf.Min(8f,duration),Mathf.Clamp(power,.2f,.55f));applied=charmed;}break;
                case RuneEffect.Chain:
                    if(!chained)
                    {
                        chained=true;
                        applied=Chain(context,color,power);
                        if(ElementalReactionResolver.TryTriggerWaterChain(context.Attacker,context.Target,context.DamageDealt,out int waterArcs))
                        {
                            applied=applied||waterArcs>0;
                        }
                    }
                    break;
            }
            if(applied)VfxFactory.Ring(context.Target.transform.position,color,1.05f,.32f,20);
        }

        private void ApplyUltimateBonus(WeaponHitContext context,HealthComponent health,Color color,UltimateBonus bonus)
        {
            switch(bonus)
            {
                case UltimateBonus.Leech:
                    var ownerHealth=context.Attacker.GetComponent<HealthComponent>();
                    if(ownerHealth!=null&&!ownerHealth.IsDead)
                    {
                        float amount=Mathf.Min(context.DamageDealt*0.18f,Mathf.Max(0f,PersonalSigilUltimateComposer.MaxBonusHeal-ultHealed));
                        if(amount>0f)
                        {
                            float previous=ownerHealth.CurrentHealth;
                            ownerHealth.Heal(amount);
                            ultHealed+=Mathf.Max(0f,ownerHealth.CurrentHealth-previous);
                        }
                    }
                    break;
                case UltimateBonus.Expose:
                    if(health!=null&&context.Damageable!=null&&!context.Damageable.IsDead)
                    {
                        health.Expose(1.18f,3.5f);
                    }
                    break;
                case UltimateBonus.Chain:
                    if(!ultChained&&context.Damageable!=null&&!context.Damageable.IsDead)
                    {
                        ultChained=true;
                        Chain(context,color,0.45f);
                    }
                    break;
            }
        }

        private static bool Chain(WeaponHitContext context,Color color,float power)
        {
            Vector3 origin=context.Target.transform.position;
            var seen=new HashSet<EnemyBase>();int count=0;
            var original=context.Target.GetComponent<EnemyBase>();if(original!=null)seen.Add(original);
            foreach(var col in Physics.OverlapSphere(origin,4.2f,1<<7,QueryTriggerInteraction.Ignore))
            {
                var enemy=col.GetComponentInParent<EnemyBase>();
                if(enemy==null||enemy.IsDead||enemy.IsCharmed||!seen.Add(enemy))continue;
                Vector3 target=enemy.transform.position;
                if(Physics.Linecast(origin+Vector3.up*.8f,target+Vector3.up*.8f,1<<8,QueryTriggerInteraction.Ignore))continue;
                WeaponHitResolver.Apply(null,Mathf.Clamp(context.DamageDealt*power,1f,32f),context.Attacker,enemy,target+Vector3.up*.8f,false,
                    target-origin,CombatVfxElement.Storm,color);
                ArcaneTelegraph.Lane("Rune_Chain",origin,target,.12f,color,.24f,CombatVfxElement.Storm,null,TelegraphStyle.Impact);
                if(++count>=2)break;
            }
            return count>0;
        }
    }

    public static class RuneSkillExecutor
    {
        private const int EnvironmentMask=1<<8,MaximumAreaTargets=6;
        private static readonly object FocusSource=new object();
        private static readonly List<SoulGemId> ActiveGemBuffer=new List<SoulGemId>(SoulGemState.MaxSocketsPerWeapon);
        private static readonly Collider[] PullOverlapBuffer=new Collider[24];

        public static WeaponCastKind TacticalKind(RuneForm form)=>form switch
        {
            RuneForm.Blink=>WeaponCastKind.Blink,RuneForm.StoneWall=>WeaponCastKind.StoneWall,
            RuneForm.IceWall=>WeaponCastKind.IceWall,RuneForm.Ward=>WeaponCastKind.Ward,_=>WeaponCastKind.None
        };
        public static string FamilyKey(RuneSkill skill)=>skill.Form==RuneForm.Focus?"combat.rune.family.Focus":skill.Effect switch
        {
            RuneEffect.Freeze or RuneEffect.Stun=>"combat.rune.family.HardControl",
            RuneEffect.Push or RuneEffect.Pull=>"combat.rune.family.Displace",
            RuneEffect.Charm=>"combat.rune.family.Charm",
            RuneEffect.Leech=>"combat.rune.family.Leech",
            RuneEffect.Chain=>"combat.rune.family.Chain",
            RuneEffect.Expose=>"combat.rune.family.Expose",_=>null
        };
        public static float FamilyDelay(RuneSkill skill)=>skill.Form==RuneForm.Focus?8f:skill.Effect switch
        {
            RuneEffect.Freeze or RuneEffect.Stun=>4.2f,RuneEffect.Push or RuneEffect.Pull=>3.2f,
            RuneEffect.Charm=>9f,RuneEffect.Leech=>5.5f,RuneEffect.Chain=>3.8f,RuneEffect.Expose=>3f,_=>0f
        };

        private static RuneSkill ApplyResonance(GameObject owner, RuneSkill skill)
        {
            if (RuneResonanceTracker.EvaluateAndRecord(owner, skill, Time.time, out var resonance))
            {
                if (Application.isPlaying)
                {
                    VfxFactory.Ring(owner.transform.position, DarkFantasyTheme.Gold, 1.8f, 0.45f, 24);
                    CombatToast.Show(LocalizationService.Get(resonance.LocalizationKey, resonance.FallbackLabel));
                }

                return new RuneSkill(skill.Glyph, skill.Name, skill.Form, skill.Cooldown,
                    skill.DamageScale * resonance.DamageMultiplier, skill.RangeScale, skill.Area, skill.Arc,
                    skill.ExtraHits, skill.Spread, skill.PierceBonus, skill.Effect, skill.Power, skill.Duration, skill.Basic);
            }

            return skill;
        }

        public static bool Execute(WeaponBase weapon,Transform attackOrigin,Vector3 direction,Transform target,LayerMask enemyLayer,
            GameObject owner,RuneSkill skill,float cooldown,out string feedback)
        {
            feedback=string.Empty;
            if(weapon==null||weapon.Data==null||owner==null||skill==null||skill.Form==RuneForm.Dash)return false;
            direction=WeaponTactics.Flat(direction);
            var data=weapon.Data;
            var kind=TacticalKind(skill.Form);
            if(kind!=WeaponCastKind.None)
            {
                var player=owner.GetComponent<PlayerController>();
                if(player==null||!player.InLockedCombat){feedback="Chỉ dùng trong phòng giao tranh";return false;}
                if(!WeaponTactics.TryCast(kind,owner,direction,skill.Area,skill.Duration,cooldown,data.WeaponColor))
                {feedback="Không có vị trí hoặc chưa hồi kỹ năng";return false;}
                skill=ApplyResonance(owner,skill);
                var tacticalImpact=new RuneImpact(skill);
                weapon.PlayRuneVisual(attackOrigin,direction,skill);
                if(skill.Form==RuneForm.Blink&&skill.DamageScale>0)
                    AttackArea(data,owner,owner.transform.position,owner.transform.position,direction,1.7f,360f,0,
                        RuneForm.Nova,enemyLayer,skill,tacticalImpact);
                return true;
            }
            if(skill.Form==RuneForm.Focus)
            {
                var player=owner.GetComponent<PlayerController>();
                if(player==null||!player.InLockedCombat){feedback="Chỉ dùng trong phòng giao tranh";return false;}
                skill=ApplyResonance(owner,skill);
                PlayerStats.GetOrAdd(owner).SetModifiers(FocusSource,
                    new[]{new StatModifier(StatType.DamageDealt,1.15f),new StatModifier(StatType.AttackCooldown,.88f)},Mathf.Min(skill.Duration,4.5f));
                VfxFactory.TimedAura(owner.transform,"RuneFocus",data.WeaponColor,Mathf.Min(skill.Duration,4.5f),20f,.52f);
                VfxFactory.Ring(owner.transform.position,data.WeaponColor,1.35f,.5f);weapon.PlayRuneVisual(attackOrigin,direction,skill);
                return true;
            }
            skill=ApplyResonance(owner,skill);
            SoulGemState.GetSocketedGems(data.ItemId,ActiveGemBuffer);
            SoulGemMutationPlan gemPlan=SoulGemMutator.ApplyMutations(skill,ActiveGemBuffer);
            skill=gemPlan.MutatedSkill;
            var impact=new RuneImpact(skill,gemPlan.TriggerArmorExpose,gemPlan.ExposeMultiplier,gemPlan.ExposeDuration);
            if(skill.Form==RuneForm.Weapon)
            {
                bool castOk=weapon.ExecuteRuneAttack(attackOrigin,direction,enemyLayer,owner,skill,impact);
                if(castOk)
                {
                    Vector3 weaponFocus=owner.transform.position+direction*2.5f;
                    ApplySoulGemZoneEffects(owner,data,weaponFocus,enemyLayer,gemPlan);
                }
                return castOk;
            }
            weapon.PlayRuneVisual(attackOrigin,direction,skill);
            Vector3 origin=owner.transform.position,center=origin;
            float range=Mathf.Clamp(skill.Reach(data),.7f,14f);
            float radius=skill.Form==RuneForm.Sector?range:Mathf.Max(.65f,skill.Area);
            float width=Mathf.Max(.25f,skill.Area);
            if(skill.Form==RuneForm.Lane)
            {
                range=ClipTravel(origin,direction,range);
                radius=range;
                ArcaneTelegraph.Lane("Rune_Lane",origin,origin+direction*range,width,data.WeaponColor,.45f,data.Vfx.element,null,TelegraphStyle.Impact);
                VfxFactory.Ring(origin,data.WeaponColor,.85f,.24f,18);
            }
            else if(skill.Form==RuneForm.TargetBurst)
            {
                float distance=target!=null?Mathf.Min(range,Vector3.Distance(origin,target.position)):Mathf.Min(range,5.5f);
                center=origin+direction*ClipTravel(origin,direction,distance);
                if(target!=null&&!Physics.Linecast(origin+Vector3.up*.85f,target.position+Vector3.up*.85f,EnvironmentMask,QueryTriggerInteraction.Ignore))
                    center=new Vector3(target.position.x,origin.y,target.position.z);
                VfxFactory.SpellImpact(center,radius,data.WeaponColor,data.Vfx.element);
                ArcaneTelegraph.Circle("Rune_TargetBurst",center,radius,data.WeaponColor,.42f,data.Vfx.element,TelegraphStyle.Impact);
            }
            else if(skill.Form==RuneForm.Sector)
            {
                ArcaneTelegraph.Sector("Rune_Sweep",origin,direction,radius,skill.Arc,data.WeaponColor,.4f,data.Vfx.element,null,TelegraphStyle.Impact);
            }
            else
            {
                VfxFactory.SpellImpact(center,radius,data.WeaponColor,data.Vfx.element);
                ArcaneTelegraph.Circle("Rune_Nova",center,radius,data.WeaponColor,.42f,data.Vfx.element,TelegraphStyle.Impact);
            }
            ApplySoulGemZoneEffects(owner,data,center,enemyLayer,gemPlan);
            AttackArea(data,owner,origin,center,direction,radius,skill.Arc,width,skill.Form,enemyLayer,skill,impact);
            return true;
        }

        public static bool ExecutePersonalSigilUltimate(
            WeaponBase weapon,
            Transform attackOrigin,
            Vector3 direction,
            Transform target,
            LayerMask enemyLayer,
            GameObject owner,
            PersonalSigilUltimateSpec spec,
            out string feedback)
        {
            feedback=string.Empty;
            if(weapon==null||weapon.Data==null||owner==null)return false;
            direction=WeaponTactics.Flat(direction);
            ResolvedUltimateStats stats=PersonalSigilUltimateComposer.Compose(spec);
            RuneSkill ultSkill=PersonalSigilUltimateComposer.ToRuneSkill(spec);
            Vector3 origin=attackOrigin!=null?attackOrigin.position:owner.transform.position;
            origin.y=owner.transform.position.y;
            Vector3 center=origin;
            if(spec.Form!=UltimateForm.Nova&&stats.Range>0f)
            {
                float distance=target!=null?Mathf.Min(stats.Range,Vector3.Distance(origin,target.position)):Mathf.Min(stats.Range,5.0f);
                center=origin+direction*ClipTravel(origin,direction,distance);
                if(target!=null&&!Physics.Linecast(origin+Vector3.up*.85f,target.position+Vector3.up*.85f,EnvironmentMask,QueryTriggerInteraction.Ignore))
                    center=new Vector3(target.position.x,origin.y,target.position.z);
            }

            if(spec.Form==UltimateForm.Vortex)
            {
                PullEnemiesToward(center,stats.Radius+1f,2.6f,enemyLayer);
            }

            if(Application.isPlaying)
            {
                VfxFactory.SpellImpact(center,stats.Radius,stats.AccentColor,stats.VfxElement);
                ArcaneTelegraph.Circle("PersonalSigil_Ult",center,stats.Radius,stats.AccentColor,.55f,stats.VfxElement,TelegraphStyle.Impact);
            }

            var impact=new RuneImpact(ultSkill,ultimateBonus:spec.Bonus);
            AttackArea(weapon.Data,owner,origin,center,direction,stats.Radius,360f,0f,ultSkill.Form,enemyLayer,ultSkill,impact);
            CombatImpactFeedback.Emit(center,0.85f);
            feedback=LocalizationService.Get("sigil.cast.triggered","Personal Sigil Unleashed!");
            return true;
        }

        private static void ApplySoulGemZoneEffects(GameObject owner,WeaponDataSO data,Vector3 center,LayerMask enemyLayer,SoulGemMutationPlan plan)
        {
            if(plan.ActiveGemCount<=0)return;
            if(plan.TriggerVortexPull)
            {
                PullEnemiesToward(center,plan.PullRadius,plan.PullForce,enemyLayer);
            }
            if(plan.TriggerAftershock&&Application.isPlaying)
            {
                SoulGemDelayedEffectRunner.ScheduleAftershock(owner,data,center,enemyLayer,plan.AftershockDelay,plan.AftershockRadius,
                    data.Damage*plan.AftershockDamageScale,data.WeaponColor);
            }
            if(plan.TriggerLingeringEmber&&Application.isPlaying)
            {
                SoulGemDelayedEffectRunner.ScheduleLingeringEmber(owner,center,enemyLayer,plan.EmberDuration,plan.EmberRadius,
                    Mathf.Clamp(data.Damage*plan.EmberDpsScale,2f,14f),StatusEffectReceiver.BurnColor);
            }
        }

        private static void PullEnemiesToward(Vector3 center,float radius,float pullForce,LayerMask enemyLayer)
        {
            int overlap=Physics.OverlapSphereNonAlloc(center+Vector3.up*.5f,radius,PullOverlapBuffer,enemyLayer,QueryTriggerInteraction.Ignore);
            var pulled=new HashSet<EnemyBase>();
            int count=0;
            for(int i=0;i<overlap&&count<MaximumAreaTargets;i++)
            {
                Collider col=PullOverlapBuffer[i];
                if(col==null)continue;
                EnemyBase enemy=col.GetComponentInParent<EnemyBase>();
                if(enemy==null||enemy.IsDead||enemy.IsCharmed||!pulled.Add(enemy))continue;
                Vector3 toCenter=center-enemy.transform.position;
                toCenter.y=0f;
                if(toCenter.magnitude<0.65f)continue;
                WeaponTactics.TryDisplace(enemy,toCenter,Mathf.Min(pullForce,toCenter.magnitude-0.5f));
                count++;
            }
        }

        private static float ClipTravel(Vector3 origin,Vector3 direction,float distance)
        {
            if(Physics.Raycast(origin+Vector3.up*.85f,direction,out var hit,distance,EnvironmentMask,QueryTriggerInteraction.Ignore))
                return Mathf.Max(.15f,hit.distance-.15f);
            return distance;
        }

        private static void AttackArea(WeaponDataSO data,GameObject owner,Vector3 origin,Vector3 center,Vector3 direction,
            float radius,float arc,float width,RuneForm form,LayerMask enemyLayer,RuneSkill skill,RuneImpact impact)
        {
            if(skill.DamageScale<=0)return;
            var colliders=Physics.OverlapCapsule(center+Vector3.up*.2f,center+Vector3.up*2f,
                form==RuneForm.Lane?radius+width:radius,enemyLayer,QueryTriggerInteraction.Ignore);
            // Closest targets first so the explicit mobile/damage budget is deterministic.
            System.Array.Sort(colliders,(a,b)=>((a.bounds.center-center).sqrMagnitude).CompareTo((b.bounds.center-center).sqrMagnitude));
            var hit=new HashSet<IDamageable>();int count=0;
            foreach(var collider in colliders)
            {
                var target=WeaponHitResolver.FindDamageable(collider);
                if(target==null||target.IsDead||WeaponHitResolver.IsFriendly(owner,target)||hit.Contains(target))continue;
                var component=target as Component;
                if(component==null||component.transform.root==owner.transform.root)continue;
                Vector3 point=collider.bounds.center,offset=point-center;offset.y=0;
                if(form==RuneForm.Lane)
                {
                    float along=Vector3.Dot(offset,direction);
                    if(along<0||along>radius|| (offset-direction*along).magnitude>width+.18f)continue;
                }
                else if(offset.magnitude>radius+.12f||(form==RuneForm.Sector&&Vector3.Angle(direction,offset)>arc*.5f))continue;
                if(Physics.Linecast(origin+Vector3.up*.8f,point,EnvironmentMask,QueryTriggerInteraction.Ignore)||
                    (form==RuneForm.TargetBurst&&Physics.Linecast(center+Vector3.up*.65f,point,EnvironmentMask,QueryTriggerInteraction.Ignore)))continue;
                hit.Add(target);
                float damage=data.Damage*skill.DamageScale;
                // Area damage isn't allowed to inherit every old passive proc.
                WeaponHitResolver.Apply(data,damage,owner,target,collider.ClosestPoint(center+Vector3.up*.8f),runeImpact:impact);
                if(++count>=MaximumAreaTargets)break;
            }
        }
    }
}
