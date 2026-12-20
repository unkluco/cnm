using UnityEngine;

namespace LightSouls.Combat.Juice
{
    /// <summary>
    /// Trauma-driven Perlin camera shaker meant for a child camera pivot transform.
    /// Disables itself when idle and restores exact cached local pose to guarantee zero drift.
    /// </summary>
    public sealed class TraumaCameraShaker : MonoBehaviour
    {
        private const float NoiseFrequency = 22f;
        private const float SeedPosX = 11.3f;
        private const float SeedPosY = 23.7f;
        private const float SeedPosZ = 37.1f;
        private const float SeedRotX = 53.9f;
        private const float SeedRotY = 67.3f;
        private const float SeedRotZ = 83.5f;

        [SerializeField, Min(0f)] private float maxPositionOffset = 0.25f;
        [SerializeField, Min(0f)] private float maxAngleDegrees = 4.0f;
        [SerializeField, Min(0.1f)] private float decayRate = 2.4f;

        private Vector3 _baseLocalPosition;
        private Quaternion _baseLocalRotation;
        private bool _hasCachedBasePose;
        private float _trauma;
        private Vector3 _currentPositionOffset;
        private Vector3 _currentEulerOffset;

        public float CurrentTrauma => _trauma;
        public Vector3 CurrentPositionOffset => _currentPositionOffset;
        public Vector3 CurrentEulerOffset => _currentEulerOffset;

        public static void EvaluateSample(
            float trauma,
            float unscaledTime,
            float maxPosOffset,
            float maxAngleDeg,
            float intensity,
            out Vector3 posOffset,
            out Vector3 eulerOffset)
        {
            float clampedTrauma = float.IsNaN(trauma) ? 0f : Mathf.Clamp01(trauma);
            float clampedIntensity = float.IsNaN(intensity) ? 0f : Mathf.Clamp01(intensity);
            float shake = clampedTrauma * clampedTrauma * clampedIntensity;

            if (shake <= 0f)
            {
                posOffset = Vector3.zero;
                eulerOffset = Vector3.zero;
                return;
            }

            float freqTime = unscaledTime * NoiseFrequency;
            float px = (Mathf.PerlinNoise(SeedPosX, freqTime) * 2f - 1f) * maxPosOffset * shake;
            float py = (Mathf.PerlinNoise(SeedPosY, freqTime) * 2f - 1f) * maxPosOffset * shake;
            float pz = (Mathf.PerlinNoise(SeedPosZ, freqTime) * 2f - 1f) * maxPosOffset * shake;

            float rx = (Mathf.PerlinNoise(SeedRotX, freqTime) * 2f - 1f) * maxAngleDeg * shake;
            float ry = (Mathf.PerlinNoise(SeedRotY, freqTime) * 2f - 1f) * maxAngleDeg * shake;
            float rz = (Mathf.PerlinNoise(SeedRotZ, freqTime) * 2f - 1f) * maxAngleDeg * shake;

            posOffset = new Vector3(px, py, pz);
            eulerOffset = new Vector3(rx, ry, rz);
        }

        private void Awake()
        {
            EnsureBasePoseCached();
            if (_trauma <= 0f)
            {
                enabled = false;
            }
        }

        private void OnEnable()
        {
            EnsureBasePoseCached();
        }

        private void OnDisable()
        {
            if (_hasCachedBasePose)
            {
                RestoreBasePose();
            }
        }

        private void LateUpdate()
        {
            Tick(Time.unscaledDeltaTime, Time.unscaledTime);
        }

        public void AddTrauma(float amount)
        {
            EnsureBasePoseCached();

            if (CombatJuiceSettings.ReduceScreenShake)
            {
                ClearTrauma();
                return;
            }

            if (amount <= 0f || float.IsNaN(amount))
            {
                return;
            }

            _trauma = Mathf.Clamp01(_trauma + amount);
            enabled = true;
        }

        public void ClearTrauma()
        {
            EnsureBasePoseCached();
            _trauma = 0f;
            RestoreBasePose();
            enabled = false;
        }

        public void Tick(float unscaledDeltaTime, float unscaledTime)
        {
            EnsureBasePoseCached();

            if (CombatJuiceSettings.ReduceScreenShake || _trauma <= 0f)
            {
                ClearTrauma();
                return;
            }

            if (unscaledDeltaTime > 0f && !float.IsNaN(unscaledDeltaTime))
            {
                _trauma = Mathf.Clamp01(_trauma - decayRate * unscaledDeltaTime);
            }

            if (_trauma <= 0f)
            {
                ClearTrauma();
                return;
            }

            EvaluateSample(
                _trauma,
                unscaledTime,
                maxPositionOffset,
                maxAngleDegrees,
                CombatJuiceSettings.ShakeIntensity,
                out _currentPositionOffset,
                out _currentEulerOffset);

            transform.localPosition = _baseLocalPosition + _currentPositionOffset;
            transform.localRotation = _baseLocalRotation * Quaternion.Euler(_currentEulerOffset);
        }

        private void EnsureBasePoseCached()
        {
            if (_hasCachedBasePose)
            {
                return;
            }

            _baseLocalPosition = transform.localPosition;
            _baseLocalRotation = transform.localRotation;
            _hasCachedBasePose = true;
        }

        private void RestoreBasePose()
        {
            _currentPositionOffset = Vector3.zero;
            _currentEulerOffset = Vector3.zero;
            transform.localPosition = _baseLocalPosition;
            transform.localRotation = _baseLocalRotation;
        }
    }
}
