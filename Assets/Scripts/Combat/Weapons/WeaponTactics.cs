using System.Collections.Generic;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Enemies;
using LightSouls.Combat.Stats;
using LightSouls.Common;
using UnityEngine;
using UnityEngine.AI;

namespace LightSouls.Combat.Weapons
{
    public enum WeaponCastKind { None, Blink, StoneWall, IceWall, Ward }

    public readonly struct DisplacementOutcome
    {
        public readonly bool Moved;
        public readonly bool HitWall;
        public readonly bool HitTemporaryRuneWall;
        public readonly Vector3 ImpactPoint;
        public readonly float BlockedDistance;

        public DisplacementOutcome(bool moved, bool hitWall, bool hitTemporaryRuneWall, Vector3 impactPoint, float blockedDistance)
        {
            Moved = moved;
            HitWall = hitWall;
            HitTemporaryRuneWall = hitTemporaryRuneWall;
            ImpactPoint = impactPoint;
            BlockedDistance = blockedDistance;
        }
    }

    /// <summary>Terrain and displacement are real physics/NavMesh operations, never just VFX.</summary>
    public static class WeaponTactics
    {
        private static readonly int EnvironmentMask = 1 << 8;
        private static readonly int ActorMask = (1 << 6) | (1 << 7);
        private static readonly object WardSource = new object();

        internal static Vector3 Flat(Vector3 v) { v.y=0; return v.sqrMagnitude>.0001f?v.normalized:Vector3.forward; }
        private static string Family(WeaponCastKind kind) => kind==WeaponCastKind.StoneWall||kind==WeaponCastKind.IceWall?"Wall":kind.ToString();
        private static string Key(WeaponCastKind kind) => "combat.cast."+Family(kind);
        public static float CastCooldownRemaining(WeaponDataSO weapon) => weapon==null?0f:CastCooldownRemaining(weapon.TacticalCast);
        public static float CastCooldownRemaining(WeaponCastKind kind) => kind==WeaponCastKind.None?0f:
            Mathf.Max(RunState.CooldownRemaining(Key(kind)),RunState.CooldownRemaining("combat.cast.global"));

        public static string Describe(WeaponDataSO weapon)
        {
            string action=weapon.TacticalCast switch
            {
                WeaponCastKind.Blink=>"Bước Ảnh "+weapon.TacticalDistance.ToString("0.#")+"m (không xuyên tường/cửa)",
                WeaponCastKind.StoneWall=>"Dựng vách đá trong "+weapon.TacticalDuration.ToString("0.#")+"s",
                WeaponCastKind.IceWall=>"Dựng vách băng trong "+weapon.TacticalDuration.ToString("0.#")+"s",
                WeaponCastKind.Ward=>"Lá chắn -28% sát thương trong "+weapon.TacticalDuration.ToString("0.#")+"s",
                _=>string.Empty
            };
            return action+" · Hồi "+weapon.TacticalCooldown.ToString("0.#")+"s";
        }

        public static bool TryCast(WeaponDataSO weapon, GameObject owner, Vector3 aim)
        {
            return weapon!=null&&TryCast(weapon.TacticalCast,owner,aim,weapon.TacticalDistance,weapon.TacticalDuration,weapon.TacticalCooldown,weapon.WeaponColor);
        }

        // Explicit rune abilities use the same safe terrain/ward mechanics and shared cooldown families.
        public static bool TryCast(WeaponCastKind kind,GameObject owner,Vector3 aim,float distance,float duration,float cooldown,Color color)
        {
            if(owner==null||!owner.CompareTag("Player")||kind==WeaponCastKind.None||CastCooldownRemaining(kind)>0) return false;
            var player=owner.GetComponent<PlayerController>();
            if(player==null||player.IsDead||!player.InLockedCombat||player.Movement.IsDashing)return false;
            Vector3 p=owner.transform.position,d=Flat(aim); bool success=false;
            switch(kind)
            {
                case WeaponCastKind.Blink:
                    if(TryFindTravel(p,d,Mathf.Min(4.5f,distance),.46f,true,out var destination))
                    {
                        VfxFactory.SpellImpact(p,1.1f,color,CombatVfxElement.Void);
                        player.Teleport(destination+Vector3.up*.035f);
                        VfxFactory.SpellImpact(destination,1.25f,color,CombatVfxElement.Void);success=true;
                    }
                    break;
                case WeaponCastKind.StoneWall: case WeaponCastKind.IceWall:
                    foreach(float angle in new[]{55f,-55f,0f})
                    {
                        success=TemporaryRuneWall.TryCreate(owner,p,Quaternion.Euler(0,angle,0)*d,Mathf.Clamp(distance,1.8f,3.3f),
                            Mathf.Clamp(duration,2f,6f),kind==WeaponCastKind.IceWall,color);
                        if(success)break;
                    }
                    break;
                case WeaponCastKind.Ward:
                    var stats=PlayerStats.GetOrAdd(owner);
                    stats.SetModifiers(WardSource,new[]{new StatModifier(StatType.DamageTaken,.72f)},Mathf.Clamp(duration,.5f,4f));
                    VfxFactory.TimedAura(owner.transform,"ArsenalWard",color,Mathf.Clamp(duration,.5f,4f),22f,.54f);
                    VfxFactory.Ring(p,color,1.45f,.45f);success=true;break;
            }
            if(success){RunState.StartCooldown(Key(kind),Mathf.Max(1f,cooldown));RunState.StartCooldown("combat.cast.global",1.1f);}
            return success;
        }

        public static bool TryFindTravel(Vector3 origin,Vector3 direction,float distance,float radius,bool avoidHazards,out Vector3 destination)
        {
            destination=origin;direction=Flat(direction);
            if(!NavMesh.SamplePosition(origin,out var start,.9f,NavMesh.AllAreas))return false;
            // The live physics line sees locked gates and new temporary terrain even before carving updates.
            if(Physics.SphereCast(origin+Vector3.up*.86f,radius,direction,out var hit,distance,EnvironmentMask,QueryTriggerInteraction.Ignore))
                distance=Mathf.Max(0,hit.distance-.22f);
            for(int i=0;i<7 && distance>.65f;i++,distance-=.5f)
            {
                Vector3 candidate=start.position+direction*distance;
                if(!NavMesh.SamplePosition(candidate,out var sample,.65f,NavMesh.AllAreas))continue;
                if(NavMesh.Raycast(start.position,sample.position,out _,NavMesh.AllAreas))continue;
                Vector3 offset=sample.position-origin;offset.y=0;if(offset.sqrMagnitude<.42f||Vector3.Dot(offset,direction)<.55f)continue;
                if(Physics.CheckCapsule(sample.position+Vector3.up*(radius+.10f),sample.position+Vector3.up*1.3f,radius,EnvironmentMask|ActorMask,QueryTriggerInteraction.Ignore))continue;
                if(avoidHazards&&Physics.CheckSphere(sample.position+Vector3.up*.36f,radius,1<<11,QueryTriggerInteraction.Collide))continue;
                destination=sample.position;return true;
            }
            return false;
        }

        public static bool DetectWallImpact(Vector3 origin, Vector3 direction, float distance, float radius, out Vector3 impactPoint, out bool hitTemporaryWall)
        {
            impactPoint = origin;
            hitTemporaryWall = false;
            Vector3 flatDir = Flat(direction);
            float castDist = Mathf.Max(0.1f, distance);
            if (Physics.SphereCast(origin + Vector3.up * 0.86f, Mathf.Max(0.15f, radius), flatDir, out RaycastHit hit, castDist, EnvironmentMask, QueryTriggerInteraction.Ignore))
            {
                impactPoint = hit.point;
                hitTemporaryWall = hit.collider != null && hit.collider.GetComponentInParent<TemporaryRuneWall>() != null;
                return true;
            }
            return false;
        }

        public static bool TryDisplace(EnemyBase enemy, Vector3 direction, float distance)
        {
            return TryDisplace(enemy, direction, distance, out _);
        }

        public static bool TryDisplace(EnemyBase enemy, Vector3 direction, float distance, out DisplacementOutcome outcome)
        {
            outcome = default;
            if (enemy == null || enemy.IsDead || enemy.IsCharmed || enemy is BossEnemy) return false;
            var agent = enemy.GetComponent<NavMeshAgent>();
            if (agent == null || !agent.isOnNavMesh) return false;
            Vector3 origin = enemy.transform.position;
            float clampedDistance = Mathf.Clamp(distance, 0.6f, 3.8f);
            bool hitWall = DetectWallImpact(origin, direction, clampedDistance, agent.radius, out Vector3 impactPoint, out bool hitTempWall);
            float blockedDistance = 0f;
            if (hitWall)
            {
                Vector3 delta = impactPoint - origin;
                delta.y = 0f;
                blockedDistance = Mathf.Max(0f, clampedDistance - delta.magnitude);
            }

            bool moved = false;
            if (TryFindTravel(origin, direction, clampedDistance, agent.radius, false, out var p))
            {
                // Warp to the constrained endpoint and explicitly interrupt a pending windup.
                if (agent.Warp(p))
                {
                    agent.ResetPath();
                    enemy.TryStun(0.22f, out _);
                    moved = true;
                }
            }

            outcome = new DisplacementOutcome(moved, hitWall, hitTempWall, impactPoint, blockedDistance);
            return moved;
        }
    }
}
