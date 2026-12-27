using System;
using System.Collections;
using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Enemies;
using LightSouls.Combat.Stats;
using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Game.Gameplay
{
    /// <summary>
    /// Applies active Cursed Pacts to PlayerStats and enforces Depth Curse effects safely.
    /// Always restores RenderSettings snapshots and removes stat sources on teardown.
    /// </summary>
    public sealed class RunPactRuntimeApplier : MonoBehaviour
    {
        public const float BloodlustSpeedMultiplier = 1.18f;
        public const float VolatileDelaySeconds = 0.45f;
        public const float VolatileRadius = 2.4f;
        public const float VolatileDamage = 14f;

        private readonly Dictionary<CursedPactId, object> _pactSources = new Dictionary<CursedPactId, object>(6);
        private readonly HashSet<EnemyBase> _registeredEnemies = new HashSet<EnemyBase>();
        private readonly Dictionary<EnemyBase, Action<IDamageable>> _deathHandlers = new Dictionary<EnemyBase, Action<IDamageable>>();
        private readonly List<Coroutine> _volatileCoroutines = new List<Coroutine>();
        private readonly object _bloodlustSpeedSource = new object();

        private PlayerController _player;
        private PlayerStats _playerStats;
        private bool _subscribed;

        private bool _hasLightingSnapshot;
        private float _savedAmbientIntensity;
        private bool _savedFog;
        private float _savedFogDensity;
        private bool _shroudApplied;

        public bool IsShroudApplied => _shroudApplied;
        public int AppliedPactCount => _pactSources.Count;
        public int RegisteredEnemyCount => _registeredEnemies.Count;

        public void Bind(PlayerController player)
        {
            RemoveAllPactSources();
            _player = player;
            _playerStats = player != null ? PlayerStats.GetOrAdd(player.gameObject) : null;
            EnsureSubscribed();
            SyncPacts();
            ApplyDepthCurseVisuals();
        }

        private void OnEnable()
        {
            EnsureSubscribed();
            SyncPacts();
            ApplyDepthCurseVisuals();
        }

        private void OnDisable()
        {
            Unsubscribe();
            StopVolatileCoroutines();
            ClearRoomEnemies();
            RemoveAllPactSources();
            RestoreLightingSnapshot();
        }

        private void OnDestroy()
        {
            Unsubscribe();
            StopVolatileCoroutines();
            ClearRoomEnemies();
            RemoveAllPactSources();
            RestoreLightingSnapshot();
        }

        private void EnsureSubscribed()
        {
            if (_subscribed)
            {
                return;
            }

            RunPactState.PactsChanged += HandlePactsChanged;
            RunPactState.DepthCurseChanged += HandleDepthCurseChanged;
            _subscribed = true;
        }

        private void Unsubscribe()
        {
            if (!_subscribed)
            {
                return;
            }

            RunPactState.PactsChanged -= HandlePactsChanged;
            RunPactState.DepthCurseChanged -= HandleDepthCurseChanged;
            _subscribed = false;
        }

        private void HandlePactsChanged()
        {
            SyncPacts();
        }

        private void HandleDepthCurseChanged(DepthCurseId _)
        {
            ApplyDepthCurseVisuals();
            RefreshEnemyCurses();
        }

        public void SyncPacts()
        {
            if (_playerStats == null)
            {
                if (_player != null)
                {
                    _playerStats = PlayerStats.GetOrAdd(_player.gameObject);
                }
                if (_playerStats == null)
                {
                    return;
                }
            }

            // Remove stale pact sources no longer active.
            if (_pactSources.Count > 0)
            {
                List<CursedPactId> toRemove = null;
                foreach (KeyValuePair<CursedPactId, object> pair in _pactSources)
                {
                    if (!RunPactState.HasPact(pair.Key))
                    {
                        if (toRemove == null) toRemove = new List<CursedPactId>();
                        toRemove.Add(pair.Key);
                    }
                }

                if (toRemove != null)
                {
                    for (int i = 0; i < toRemove.Count; i++)
                    {
                        CursedPactId id = toRemove[i];
                        _playerStats.RemoveSource(_pactSources[id]);
                        _pactSources.Remove(id);
                    }
                }
            }

            IReadOnlyList<CursedPactId> active = RunPactState.ActivePacts;
            for (int i = 0; i < active.Count; i++)
            {
                CursedPactId id = active[i];
                if (_pactSources.ContainsKey(id))
                {
                    continue;
                }

                object token = new object();
                _pactSources[id] = token;
                CursedPactDefinition def = CursedPactCatalog.Get(id);
                _playerStats.SetModifiers(token, def.Modifiers);
            }
        }

        public void RemoveAllPactSources()
        {
            if (_playerStats != null)
            {
                foreach (KeyValuePair<CursedPactId, object> pair in _pactSources)
                {
                    _playerStats.RemoveSource(pair.Value);
                }
            }
            _pactSources.Clear();
        }

        public void RegisterRoomEnemies(IEnumerable<EnemyBase> enemies)
        {
            if (enemies == null)
            {
                return;
            }

            foreach (EnemyBase enemy in enemies)
            {
                if (enemy == null || enemy.IsDead || _registeredEnemies.Contains(enemy))
                {
                    continue;
                }

                _registeredEnemies.Add(enemy);
                ApplyCurseToEnemy(enemy);
            }
        }

        public void ClearRoomEnemies()
        {
            foreach (KeyValuePair<EnemyBase, Action<IDamageable>> pair in _deathHandlers)
            {
                if (pair.Key != null)
                {
                    pair.Key.Died -= pair.Value;
                }
            }
            _deathHandlers.Clear();

            foreach (EnemyBase enemy in _registeredEnemies)
            {
                if (enemy != null)
                {
                    enemy.RemoveSpeedMultiplier(_bloodlustSpeedSource);
                }
            }
            _registeredEnemies.Clear();
        }

        private void RefreshEnemyCurses()
        {
            foreach (EnemyBase enemy in _registeredEnemies)
            {
                if (enemy == null || enemy.IsDead)
                {
                    continue;
                }

                enemy.RemoveSpeedMultiplier(_bloodlustSpeedSource);
                if (_deathHandlers.TryGetValue(enemy, out Action<IDamageable> oldHandler))
                {
                    enemy.Died -= oldHandler;
                    _deathHandlers.Remove(enemy);
                }

                ApplyCurseToEnemy(enemy);
            }
        }

        private void ApplyCurseToEnemy(EnemyBase enemy)
        {
            if (enemy == null || enemy.IsDead)
            {
                return;
            }

            DepthCurseId curse = RunPactState.ActiveDepthCurse;
            if (curse == DepthCurseId.BloodlustDungeon)
            {
                enemy.SetSpeedMultiplier(_bloodlustSpeedSource, BloodlustSpeedMultiplier);
            }
            else if (curse == DepthCurseId.VolatileFoes)
            {
                Transform enemyTransform = enemy.transform;
                Action<IDamageable> handler = _ => HandleVolatileEnemyDied(enemy, enemyTransform);
                _deathHandlers[enemy] = handler;
                enemy.Died += handler;
            }
        }

        private void HandleVolatileEnemyDied(EnemyBase enemy, Transform enemyTransform)
        {
            if (enemy != null && _deathHandlers.TryGetValue(enemy, out Action<IDamageable> handler))
            {
                enemy.Died -= handler;
                _deathHandlers.Remove(enemy);
            }

            if (!isActiveAndEnabled || enemyTransform == null)
            {
                return;
            }

            Vector3 blastPos = enemyTransform.position;
            Coroutine routine = StartCoroutine(VolatileExplosionRoutine(blastPos));
            _volatileCoroutines.Add(routine);
        }

        private IEnumerator VolatileExplosionRoutine(Vector3 center)
        {
            Color dangerColor = new Color(0.96f, 0.30f, 0.16f, 0.92f);
            ArcaneTelegraph telegraph = ArcaneTelegraph.Circle(
                "VolatileFoeTelegraph",
                center,
                VolatileRadius,
                dangerColor,
                VolatileDelaySeconds,
                CombatVfxElement.Ember,
                TelegraphStyle.Danger);

            float elapsed = 0f;
            while (elapsed < VolatileDelaySeconds)
            {
                elapsed += Time.deltaTime;
                if (telegraph != null)
                {
                    telegraph.SetProgress(elapsed / VolatileDelaySeconds);
                }
                yield return null;
            }

            if (telegraph != null)
            {
                telegraph.Remove();
            }

            VfxFactory.Explosion(center, VolatileRadius, dangerColor);

            if (_player != null && !_player.IsDead)
            {
                Vector3 delta = _player.transform.position - center;
                delta.y = 0f;
                if (delta.sqrMagnitude <= VolatileRadius * VolatileRadius)
                {
                    HealthComponent playerHealth = _player.GetComponent<HealthComponent>();
                    if (playerHealth != null)
                    {
                        playerHealth.TakeDamage(new DamageInfo(VolatileDamage, gameObject, _player.transform.position));
                    }
                }
            }
        }

        private void StopVolatileCoroutines()
        {
            for (int i = 0; i < _volatileCoroutines.Count; i++)
            {
                if (_volatileCoroutines[i] != null)
                {
                    StopCoroutine(_volatileCoroutines[i]);
                }
            }
            _volatileCoroutines.Clear();
        }

        private void ApplyDepthCurseVisuals()
        {
            if (RunPactState.ActiveDepthCurse == DepthCurseId.TorchlightShroud)
            {
                if (!_hasLightingSnapshot)
                {
                    _savedAmbientIntensity = RenderSettings.ambientIntensity;
                    _savedFog = RenderSettings.fog;
                    _savedFogDensity = RenderSettings.fogDensity;
                    _hasLightingSnapshot = true;
                }

                RenderSettings.ambientIntensity = Mathf.Min(_savedAmbientIntensity, 0.42f);
                RenderSettings.fog = true;
                RenderSettings.fogDensity = Mathf.Max(_savedFogDensity, 0.048f);
                _shroudApplied = true;
            }
            else
            {
                RestoreLightingSnapshot();
            }
        }

        private void RestoreLightingSnapshot()
        {
            if (!_hasLightingSnapshot)
            {
                return;
            }

            RenderSettings.ambientIntensity = _savedAmbientIntensity;
            RenderSettings.fog = _savedFog;
            RenderSettings.fogDensity = _savedFogDensity;
            _hasLightingSnapshot = false;
            _shroudApplied = false;
        }
    }
}
