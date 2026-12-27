using System;
using System.Collections.Generic;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Juice;
using LightSouls.Common;
using LightSouls.Common.Localization;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LightSouls.Combat.Runes
{
    /// <summary>Tracks active giant bosses and resolves counter-rune clashes without LINQ or scene-wide scans.</summary>
    public static class RuneClashController
    {
        public const float DefaultStaggerSeconds = 3f;
        public const float DefaultExposeMultiplier = 1.25f;

        private static readonly List<BossEnemy> ActiveBosses = new List<BossEnemy>(4);
        private static SafeHitStopController _cachedHitStop;
        private static TraumaCameraShaker _cachedShaker;
        private static bool _sceneHooked;

        public static event Action<BossEnemy, RuneGlyph> ClashResolved;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            ActiveBosses.Clear();
            _cachedHitStop = null;
            _cachedShaker = null;
            ClashResolved = null;
            if (_sceneHooked)
            {
                SceneManager.sceneUnloaded -= HandleSceneUnloaded;
                _sceneHooked = false;
            }
            SceneManager.sceneUnloaded += HandleSceneUnloaded;
            _sceneHooked = true;
        }

        private static void EnsureSceneHook()
        {
            if (_sceneHooked)
            {
                return;
            }

            SceneManager.sceneUnloaded += HandleSceneUnloaded;
            _sceneHooked = true;
        }

        private static void HandleSceneUnloaded(Scene scene)
        {
            PruneInvalidBosses();
            _cachedHitStop = null;
            _cachedShaker = null;
        }

        public static void RegisterBoss(BossEnemy boss)
        {
            if (boss == null)
            {
                return;
            }

            EnsureSceneHook();
            PruneInvalidBosses();
            if (!ActiveBosses.Contains(boss))
            {
                ActiveBosses.Add(boss);
            }
        }

        public static void UnregisterBoss(BossEnemy boss)
        {
            if (boss == null)
            {
                PruneInvalidBosses();
                return;
            }

            ActiveBosses.Remove(boss);
        }

        public static bool HasActiveClashWindow(out BossEnemy boss, out RuneGlyph glyph, out float remaining)
        {
            boss = null;
            glyph = default;
            remaining = 0f;

            for (int i = ActiveBosses.Count - 1; i >= 0; i--)
            {
                BossEnemy candidate = ActiveBosses[i];
                if (candidate == null)
                {
                    ActiveBosses.RemoveAt(i);
                    continue;
                }

                if (candidate.IsDead || !candidate.IsClashWindowActive)
                {
                    continue;
                }

                boss = candidate;
                glyph = candidate.ActiveClashGlyph;
                remaining = candidate.ClashTimeRemaining;
                return true;
            }

            return false;
        }

        public static bool FindCastingBossThreat(Vector3 origin, float maxRadius, out Vector3 threatPosition)
        {
            threatPosition = Vector3.zero;
            float bestDistSq = maxRadius * maxRadius;
            bool found = false;

            for (int i = ActiveBosses.Count - 1; i >= 0; i--)
            {
                BossEnemy candidate = ActiveBosses[i];
                if (candidate == null)
                {
                    ActiveBosses.RemoveAt(i);
                    continue;
                }

                if (candidate.IsDead || !candidate.IsCasting)
                {
                    continue;
                }

                Vector3 delta = candidate.transform.position - origin;
                delta.y = 0f;
                float distSq = delta.sqrMagnitude;
                if (distSq <= bestDistSq)
                {
                    bestDistSq = distSq;
                    threatPosition = candidate.transform.position;
                    found = true;
                }
            }

            return found;
        }

        public static bool TryResolveClash(RuneGlyph glyph, GameObject attacker, out BossEnemy clashedBoss, out string feedback)
        {
            clashedBoss = null;
            feedback = string.Empty;

            for (int i = ActiveBosses.Count - 1; i >= 0; i--)
            {
                BossEnemy candidate = ActiveBosses[i];
                if (candidate == null)
                {
                    ActiveBosses.RemoveAt(i);
                    continue;
                }

                if (candidate.IsDead || !candidate.IsClashWindowActive || candidate.ActiveClashGlyph != glyph)
                {
                    continue;
                }

                if (!candidate.TryInterruptByClash(glyph, attacker, DefaultStaggerSeconds, DefaultExposeMultiplier))
                {
                    continue;
                }

                clashedBoss = candidate;

                if (_cachedHitStop == null)
                {
                    _cachedHitStop = UnityEngine.Object.FindAnyObjectByType<SafeHitStopController>();
                }
                if (_cachedHitStop != null)
                {
                    _cachedHitStop.TriggerHitStop(0.075f);
                }

                if (_cachedShaker == null)
                {
                    _cachedShaker = UnityEngine.Object.FindAnyObjectByType<TraumaCameraShaker>();
                }
                if (_cachedShaker != null)
                {
                    _cachedShaker.AddTrauma(0.85f);
                }

                Vector3 bossPos = candidate.transform.position;
                CombatImpactFeedback.Emit(bossPos, 1f);
                VfxFactory.SpellImpact(bossPos, candidate.Definition.Radius * 2.2f, DarkFantasyTheme.Gold, CombatVfxElement.Storm);
                SoulLightController.AddSoulLightFor(attacker, SoulLightController.RuneClashGain);

                ClashResolved?.Invoke(candidate, glyph);
                feedback = LocalizationService.Get("combat.clash.success", "PHÁ ẤN! Boss vỡ giáp!");
                return true;
            }

            return false;
        }

        private static void PruneInvalidBosses()
        {
            for (int i = ActiveBosses.Count - 1; i >= 0; i--)
            {
                if (ActiveBosses[i] == null)
                {
                    ActiveBosses.RemoveAt(i);
                }
            }
        }
    }
}
