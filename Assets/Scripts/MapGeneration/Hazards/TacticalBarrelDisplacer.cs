using LightSouls.Common;
using UnityEngine;

namespace LightSouls.MapGeneration.Hazards
{
    /// <summary>
    /// Moves an ExplosiveBarrelHazard safely across an arena floor using swept SphereCasts
    /// so it never tunnels through Environment walls and detonates with amplified impact on enemy collision.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(ExplosiveBarrelHazard))]
    public sealed class TacticalBarrelDisplacer : MonoBehaviour
    {
        [SerializeField, Min(0.2f)] private float barrelRadius = 0.55f;
        [SerializeField, Min(0.05f)] private float wallStopMargin = 0.12f;
        [SerializeField] private int environmentLayerMask = 1 << 8;
        [SerializeField] private int enemyLayerMask = 1 << 7;
        [SerializeField, Min(1f)] private float impactDamageMultiplier = 1.45f;
        [SerializeField, Min(1f)] private float impactRadiusMultiplier = 1.25f;

        private ExplosiveBarrelHazard _barrel;
        private Vector3 _slideDir;
        private float _slideSpeed;
        private float _remainingDistance;
        private bool _isSliding;
        private GameObject _instigator;
        private bool _hasArenaBounds;
        private Bounds _arenaBounds;
        private readonly RaycastHit[] _castBuffer = new RaycastHit[16];

        public bool IsSliding => _isSliding;
        public Vector3 SlideDirection => _slideDir;
        public float RemainingDistance => _remainingDistance;
        public bool TriggeredEnemyImpact { get; private set; }
        public bool StoppedByWall { get; private set; }

        private void Awake()
        {
            _barrel = GetComponent<ExplosiveBarrelHazard>();
        }

        public void SetArenaBounds(Bounds bounds)
        {
            _arenaBounds = bounds;
            _hasArenaBounds = true;
        }

        public bool PushFrom(Vector3 origin, float distance = 5.5f, float speed = 15f, GameObject instigator = null)
        {
            Vector3 away = transform.position - origin;
            away.y = 0f;
            if (away.sqrMagnitude < 0.0001f)
            {
                away = instigator != null ? instigator.transform.forward : Vector3.forward;
                away.y = 0f;
            }
            return TryBeginSlide(away, distance, speed, instigator);
        }

        public bool PullToward(Vector3 origin, float distance = 4.5f, float speed = 15f, GameObject instigator = null)
        {
            Vector3 toward = origin - transform.position;
            toward.y = 0f;
            float maxPull = Mathf.Max(0f, toward.magnitude - (barrelRadius + 0.7f));
            if (maxPull < 0.1f) return false;
            return TryBeginSlide(toward, Mathf.Min(distance, maxPull), speed, instigator);
        }

        public bool TryBeginSlide(Vector3 flatDirection, float distance, float speed = 15f, GameObject instigator = null)
        {
            if (_barrel == null) _barrel = GetComponent<ExplosiveBarrelHazard>();
            if (_barrel == null || _barrel.IsDead || distance <= 0.05f || speed <= 0.05f)
            {
                return false;
            }

            flatDirection.y = 0f;
            if (flatDirection.sqrMagnitude < 0.0001f) return false;

            _slideDir = flatDirection.normalized;
            _slideSpeed = speed;
            _remainingDistance = distance;
            _instigator = instigator;
            _isSliding = true;
            TriggeredEnemyImpact = false;
            StoppedByWall = false;
            return true;
        }

        private void FixedUpdate()
        {
            if (_isSliding)
            {
                StepSlide(Time.fixedDeltaTime);
            }
        }

        public bool StepSlide(float dt)
        {
            if (!_isSliding || dt <= 0f) return false;
            if (_barrel == null) _barrel = GetComponent<ExplosiveBarrelHazard>();
            if (_barrel == null || _barrel.IsDead)
            {
                StopSlide();
                return false;
            }

            float step = Mathf.Min(_remainingDistance, _slideSpeed * dt);
            Vector3 center = transform.position + Vector3.up * (barrelRadius + 0.1f);

            // 1. Check swept collision against living enemies/bosses first.
            if (TryFindNearestEnemyHit(center, step + 0.12f, out RaycastHit enemyHit))
            {
                float moveDist = Mathf.Max(0f, enemyHit.distance - 0.05f);
                AdvancePosition(moveDist);
                StopSlide();
                TriggeredEnemyImpact = true;
                _barrel.DetonateFromTacticalImpact(_instigator, impactDamageMultiplier, impactRadiusMultiplier);
                return false;
            }

            // 2. Sweep against Environment walls/pillars to prevent tunneling.
            if (TryFindNearestWallHit(center, step + wallStopMargin, out RaycastHit wallHit))
            {
                float safeMove = Mathf.Max(0f, wallHit.distance - wallStopMargin);
                AdvancePosition(safeMove);
                StopSlide();
                StoppedByWall = true;
                return false;
            }

            AdvancePosition(step);
            _remainingDistance -= step;
            if (_remainingDistance <= 0.001f)
            {
                StopSlide();
                return false;
            }

            return true;
        }

        private bool TryFindNearestEnemyHit(Vector3 center, float castDistance, out RaycastHit bestHit)
        {
            bestHit = default;
            if (enemyLayerMask == 0) return false;

            int hitCount = Physics.SphereCastNonAlloc(
                center, barrelRadius, _slideDir, _castBuffer, castDistance, enemyLayerMask, QueryTriggerInteraction.Ignore);

            float bestDist = float.MaxValue;
            bool found = false;
            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit hit = _castBuffer[i];
                if (hit.collider == null) continue;
                GameObject go = hit.collider.gameObject;
                if (go == gameObject || hit.collider.transform.IsChildOf(transform)) continue;
                if (_instigator != null && (go == _instigator || hit.collider.transform.IsChildOf(_instigator.transform))) continue;

                IDamageable target = hit.collider.GetComponent<IDamageable>();
                if (target == null) target = hit.collider.GetComponentInParent<IDamageable>();
                if (target == null || target.IsDead) continue;

                if (hit.distance < bestDist)
                {
                    bestDist = hit.distance;
                    bestHit = hit;
                    found = true;
                }
            }
            return found;
        }

        private bool TryFindNearestWallHit(Vector3 center, float castDistance, out RaycastHit bestHit)
        {
            bestHit = default;
            if (environmentLayerMask == 0) return false;

            int hitCount = Physics.SphereCastNonAlloc(
                center, barrelRadius, _slideDir, _castBuffer, castDistance, environmentLayerMask, QueryTriggerInteraction.Ignore);

            float bestDist = float.MaxValue;
            bool found = false;
            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit hit = _castBuffer[i];
                if (hit.collider == null) continue;
                if (hit.collider.gameObject == gameObject || hit.collider.transform.IsChildOf(transform)) continue;

                if (hit.distance < bestDist)
                {
                    bestDist = hit.distance;
                    bestHit = hit;
                    found = true;
                }
            }
            return found;
        }

        private void AdvancePosition(float distance)
        {
            Vector3 next = transform.position + _slideDir * distance;
            if (_hasArenaBounds)
            {
                float inset = barrelRadius + wallStopMargin;
                next.x = Mathf.Clamp(next.x, _arenaBounds.min.x + inset, _arenaBounds.max.x - inset);
                next.z = Mathf.Clamp(next.z, _arenaBounds.min.z + inset, _arenaBounds.max.z - inset);
            }
            transform.position = next;
            Physics.SyncTransforms();
        }

        private void StopSlide()
        {
            _isSliding = false;
            _remainingDistance = 0f;
        }
    }
}
