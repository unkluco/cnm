using UnityEngine;
using UnityEngine.SceneManagement;

namespace LightSouls.Combat.Juice
{
    /// <summary>
    /// Time-scale hit-stop controller capped at 80ms that yields ownership whenever Pause is active
    /// and unconditionally restores baseline Time.timeScale on completion, cancel, unload, or teardown.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class SafeHitStopController : MonoBehaviour
    {
        public const float MaxDurationSeconds = 0.08f;

        [SerializeField, Range(0f, 0.5f)] private float slowTimeScale = 0.02f;

        private float _savedTimeScale = 1f;
        private bool _sceneHooked;

        public bool IsExternallyPaused { get; private set; }
        public bool IsHitStopActive { get; private set; }
        public float RemainingSeconds { get; private set; }
        public float SlowTimeScale => Mathf.Max(0f, slowTimeScale);
        public int TotalTriggeredCount { get; private set; }
        public int TotalRestoredCount { get; private set; }

        private void OnEnable()
        {
            HookSceneUnload();
        }

        private void OnDisable()
        {
            UnhookSceneUnload();
            CancelHitStop();
        }

        private void OnDestroy()
        {
            UnhookSceneUnload();
            CancelHitStop();
        }

        private void Update()
        {
            Tick(Time.unscaledDeltaTime);
        }

        public void SetExternallyPaused(bool paused)
        {
            IsExternallyPaused = paused;
            if (paused && IsHitStopActive)
            {
                // Pause owns Time.timeScale; drop hit-stop state without touching timeScale.
                IsHitStopActive = false;
                RemainingSeconds = 0f;
            }
        }

        public bool TriggerHitStop(float durationSeconds)
        {
            if (!CombatJuiceSettings.HitStopEnabled)
            {
                return false;
            }

            if (IsExternallyPaused || (!IsHitStopActive && Time.timeScale <= 0f))
            {
                return false;
            }

            if (durationSeconds <= 0f || float.IsNaN(durationSeconds))
            {
                return false;
            }

            float cappedDuration = Mathf.Min(durationSeconds, MaxDurationSeconds);

            if (!IsHitStopActive)
            {
                _savedTimeScale = Time.timeScale;
                IsHitStopActive = true;
                RemainingSeconds = cappedDuration;
                Time.timeScale = Mathf.Max(0f, slowTimeScale);
            }
            else
            {
                // Preserve original baseline _savedTimeScale during overlapping hit-stops.
                RemainingSeconds = Mathf.Min(Mathf.Max(RemainingSeconds, cappedDuration), MaxDurationSeconds);
            }

            TotalTriggeredCount++;
            return true;
        }

        public void CancelHitStop()
        {
            if (!IsHitStopActive)
            {
                return;
            }

            IsHitStopActive = false;
            RemainingSeconds = 0f;

            if (!IsExternallyPaused)
            {
                Time.timeScale = _savedTimeScale;
                TotalRestoredCount++;
            }
        }

        public void Tick(float unscaledDeltaTime)
        {
            if (!IsHitStopActive)
            {
                return;
            }

            if (IsExternallyPaused)
            {
                IsHitStopActive = false;
                RemainingSeconds = 0f;
                return;
            }

            if (unscaledDeltaTime <= 0f || float.IsNaN(unscaledDeltaTime))
            {
                return;
            }

            RemainingSeconds -= unscaledDeltaTime;
            if (RemainingSeconds <= 0f)
            {
                CancelHitStop();
            }
        }

        private void HandleSceneUnloaded(Scene scene)
        {
            if (!IsExternallyPaused)
            {
                CancelHitStop();
            }
        }

        private void HookSceneUnload()
        {
            if (_sceneHooked)
            {
                return;
            }

            SceneManager.sceneUnloaded += HandleSceneUnloaded;
            _sceneHooked = true;
        }

        private void UnhookSceneUnload()
        {
            if (!_sceneHooked)
            {
                return;
            }

            SceneManager.sceneUnloaded -= HandleSceneUnloaded;
            _sceneHooked = false;
        }
    }
}
