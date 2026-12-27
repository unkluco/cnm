using System;
using LightSouls.Combat.Weapons;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LightSouls.Combat.Juice
{
    /// <summary>Manages player Soul Light charge and safe bullet-time slowdown while drawing runes in combat.</summary>
    [DisallowMultipleComponent]
    public sealed class SoulLightController : MonoBehaviour
    {
        public const float MaxSoulLight = 100f;
        public const float MinActivationCost = 10f;
        public const float BulletTimeScale = 0.35f;
        public const float MaxBulletTimeDuration = 1.5f;
        public const float DrainPerSecond = 28f;
        public const float PerfectInkGain = 18f;
        public const float PerfectDashGain = 25f;
        public const float RuneClashGain = 35f;

        [SerializeField] private float initialSoulLight = 40f;

        private PlayerController _player;
        private SafeHitStopController _hitStop;
        private float _baseFixedDeltaTime = 0.02f;
        private bool _restoreAfterPause;
        private bool _initialized;
        private bool _playerEventsHooked;
        private bool _sceneHooked;

        public float CurrentSoulLight { get; private set; }
        public float NormalizedSoulLight => MaxSoulLight > 0f ? Mathf.Clamp01(CurrentSoulLight / MaxSoulLight) : 0f;
        public bool IsBulletTimeActive { get; private set; }
        public float BulletTimeElapsed { get; private set; }
        public bool RequireCombatLock { get; set; } = true;

        public event Action<float, float> SoulLightChanged;
        public event Action<bool> BulletTimeChanged;

        public static SoulLightController GetOrAdd(GameObject owner)
        {
            if (owner == null)
            {
                return null;
            }

            SoulLightController controller = owner.GetComponent<SoulLightController>();
            if (controller == null)
            {
                controller = owner.AddComponent<SoulLightController>();
            }
            controller.EnsureInitialized();
            return controller;
        }

        public static void AddSoulLightFor(GameObject owner, float amount)
        {
            if (owner == null || amount <= 0f || float.IsNaN(amount) || float.IsInfinity(amount))
            {
                return;
            }

            SoulLightController controller = GetOrAdd(owner);
            if (controller != null)
            {
                controller.AddSoulLight(amount);
            }
        }

        private void Awake()
        {
            EnsureInitialized();
        }

        private void OnEnable()
        {
            EnsureInitialized();
            HookEvents();
        }

        private void OnDisable()
        {
            UnhookEvents();
            EndBulletTime();
            RestoreFixedDeltaTime();
        }

        private void OnDestroy()
        {
            UnhookEvents();
            EndBulletTime();
            RestoreFixedDeltaTime();
        }

        private void Update()
        {
            if (IsBulletTimeActive || _restoreAfterPause)
            {
                Tick(Time.unscaledDeltaTime);
            }
        }

        public void AddSoulLight(float amount)
        {
            EnsureInitialized();
            if (amount <= 0f || float.IsNaN(amount) || float.IsInfinity(amount))
            {
                return;
            }

            float next = Mathf.Clamp(CurrentSoulLight + amount, 0f, MaxSoulLight);
            if (Mathf.Approximately(next, CurrentSoulLight))
            {
                return;
            }

            CurrentSoulLight = next;
            SoulLightChanged?.Invoke(CurrentSoulLight, MaxSoulLight);
        }

        public bool TryBeginBulletTime()
        {
            return TryBeginBulletTime(false);
        }

        public bool TryBeginBulletTime(bool ignoreCombatLock)
        {
            EnsureInitialized();
            if (IsBulletTimeActive || CurrentSoulLight < MinActivationCost || !isActiveAndEnabled)
            {
                return false;
            }

            if (_player == null)
            {
                _player = GetComponent<PlayerController>();
            }

            if (!ignoreCombatLock && RequireCombatLock && (_player == null || !_player.InLockedCombat))
            {
                return false;
            }

            if (_player != null && _player.IsDead)
            {
                return false;
            }

            if (Time.timeScale <= 0f || Time.timeScale > 1.5f)
            {
                return false;
            }

            SafeHitStopController hitStop = GetHitStopController();
            if (hitStop != null && (hitStop.IsHitStopActive || hitStop.IsExternallyPaused))
            {
                return false;
            }

            _baseFixedDeltaTime = Time.fixedDeltaTime > 0f ? Time.fixedDeltaTime : 0.02f;
            _restoreAfterPause = false;
            IsBulletTimeActive = true;
            BulletTimeElapsed = 0f;
            Time.timeScale = BulletTimeScale;
            Time.fixedDeltaTime = Mathf.Max(0.002f, _baseFixedDeltaTime * BulletTimeScale);
            BulletTimeChanged?.Invoke(true);
            return true;
        }

        public void Tick(float unscaledDeltaTime)
        {
            if (Time.timeScale <= 0f)
            {
                // External pause owns Time.timeScale; release bullet-time flag without overwriting 0.
                if (IsBulletTimeActive)
                {
                    IsBulletTimeActive = false;
                    BulletTimeElapsed = 0f;
                    _restoreAfterPause = true;
                    BulletTimeChanged?.Invoke(false);
                }
                return;
            }

            if (_restoreAfterPause)
            {
                SafeHitStopController hitStop = GetHitStopController();
                if (hitStop != null && (hitStop.IsHitStopActive || hitStop.IsExternallyPaused))
                {
                    return;
                }

                if (Time.timeScale <= 1.5f && Time.timeScale < 0.99f)
                {
                    RestoreNormalTime();
                }
                _restoreAfterPause = false;
            }

            if (!IsBulletTimeActive || unscaledDeltaTime <= 0f || float.IsNaN(unscaledDeltaTime) || float.IsInfinity(unscaledDeltaTime))
            {
                return;
            }

            CurrentSoulLight = Mathf.Max(0f, CurrentSoulLight - DrainPerSecond * unscaledDeltaTime);
            BulletTimeElapsed += unscaledDeltaTime;
            SoulLightChanged?.Invoke(CurrentSoulLight, MaxSoulLight);

            if (CurrentSoulLight <= 0f || BulletTimeElapsed >= MaxBulletTimeDuration)
            {
                EndBulletTime();
            }
        }

        public void EndBulletTime()
        {
            if (!IsBulletTimeActive && !_restoreAfterPause)
            {
                return;
            }

            bool wasActive = IsBulletTimeActive;
            IsBulletTimeActive = false;
            BulletTimeElapsed = 0f;
            RestoreFixedDeltaTime();

            if (Time.timeScale <= 0f)
            {
                // Leave pause alone and clear our slowed scale once resumed.
                if (wasActive)
                {
                    _restoreAfterPause = true;
                    BulletTimeChanged?.Invoke(false);
                }
                return;
            }

            if (Time.timeScale <= 1.5f)
            {
                SafeHitStopController hitStop = GetHitStopController();
                if (hitStop != null && (hitStop.IsHitStopActive || hitStop.IsExternallyPaused))
                {
                    _restoreAfterPause = true;
                }
                else
                {
                    RestoreNormalTime();
                    _restoreAfterPause = false;
                }
            }
            else
            {
                _restoreAfterPause = false;
            }

            if (wasActive)
            {
                BulletTimeChanged?.Invoke(false);
            }
        }

        private void RestoreFixedDeltaTime()
        {
            Time.fixedDeltaTime = _baseFixedDeltaTime > 0f ? _baseFixedDeltaTime : 0.02f;
        }

        private void RestoreNormalTime()
        {
            Time.timeScale = 1f;
            RestoreFixedDeltaTime();
        }

        private void EnsureInitialized()
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;
            _player = GetComponent<PlayerController>();
            _baseFixedDeltaTime = Time.fixedDeltaTime > 0f ? Time.fixedDeltaTime : 0.02f;
            CurrentSoulLight = Mathf.Clamp(initialSoulLight, 0f, MaxSoulLight);
        }

        private SafeHitStopController GetHitStopController()
        {
            if (_hitStop == null)
            {
                _hitStop = FindAnyObjectByType<SafeHitStopController>();
            }
            return _hitStop;
        }

        private void HookEvents()
        {
            if (!_sceneHooked)
            {
                SceneManager.sceneUnloaded += HandleSceneUnloaded;
                _sceneHooked = true;
            }

            if (!_playerEventsHooked && _player != null)
            {
                _player.OnDied += HandlePlayerDied;
                _player.OnWeaponChanged += HandleWeaponChanged;
                _playerEventsHooked = true;
            }
        }

        private void UnhookEvents()
        {
            if (_sceneHooked)
            {
                SceneManager.sceneUnloaded -= HandleSceneUnloaded;
                _sceneHooked = false;
            }

            if (_playerEventsHooked && _player != null)
            {
                _player.OnDied -= HandlePlayerDied;
                _player.OnWeaponChanged -= HandleWeaponChanged;
                _playerEventsHooked = false;
            }
        }

        private void HandleSceneUnloaded(Scene scene)
        {
            EndBulletTime();
        }

        private void HandlePlayerDied(LightSouls.Common.IDamageable damageable)
        {
            EndBulletTime();
        }

        private void HandleWeaponChanged(WeaponDataSO weapon)
        {
            EndBulletTime();
        }
    }
}
