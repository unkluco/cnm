using UnityEngine;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Juice;

namespace LightSouls.Game
{
    /// <summary>
    /// Camera của Scene Game: nhìn chéo từ trên cao xuống và bám theo người chơi.
    /// Góc quay cố định (không xoay theo người chơi) để cần điều khiển "lên" luôn là hướng lên màn hình.
    /// </summary>
    public class GameCameraFollow : MonoBehaviour
    {
        [SerializeField] private Transform target;

        [Tooltip("Góc nghiêng xuống, độ. 90 là nhìn thẳng từ trên xuống.")]
        [SerializeField, Range(30f, 90f)] private float pitch = 58f;

        [Tooltip("Khoảng cách từ camera tới điểm nhìn trên người chơi.")]
        [SerializeField] private float distance = 17f;

        [Tooltip("Điểm nhìn cao hơn chân người chơi bao nhiêu mét.")]
        [SerializeField] private float lookAtHeight = 1f;

        [Tooltip("Thời gian bám theo, giây. Càng nhỏ càng bám sát.")]
        [SerializeField] private float smoothTime = 0.12f;

        [Header("Trauma Camera Shake")]
        [SerializeField] private bool enableTraumaShaker = true;
        [SerializeField] private TraumaCameraShaker traumaShaker;

        private Vector3 velocity;
        private Vector3 followPosition;
        private float impulse, impulseTime;
        private BossEnemy bossFocus;

        public TraumaCameraShaker TraumaShaker => traumaShaker;
        public bool IsTraumaShakerEnabled => enableTraumaShaker && traumaShaker != null;
        public Vector3 FollowPosition => followPosition;

        public void SetTraumaShakerEnabled(bool enabled)
        {
            enableTraumaShaker = enabled;
            if (enabled)
            {
                EnsureTraumaPivot();
            }
            else if (traumaShaker != null)
            {
                traumaShaker.ClearTrauma();
            }
        }

        private void EnsureTraumaPivot()
        {
            if (traumaShaker != null)
            {
                return;
            }

            traumaShaker = GetComponentInChildren<TraumaCameraShaker>(true);
            if (traumaShaker != null)
            {
                return;
            }

            var pivot = new GameObject("CameraShakePivot");
            pivot.transform.SetParent(transform, false);
            pivot.transform.localPosition = Vector3.zero;
            pivot.transform.localRotation = Quaternion.identity;
            pivot.transform.localScale = Vector3.one;
            traumaShaker = pivot.AddComponent<TraumaCameraShaker>();
        }

        private void Awake()
        {
            transform.rotation = Quaternion.Euler(pitch, 0f, 0f);
            followPosition = transform.position;
            if (enableTraumaShaker)
            {
                EnsureTraumaPivot();
            }
        }

        private void OnEnable() => CombatImpactFeedback.Impact += OnImpact;
        private void OnDisable() => CombatImpactFeedback.Impact -= OnImpact;

        private void OnImpact(Vector3 point, float strength)
        {
            if (target == null) return;
            float distanceToImpact = Vector3.Distance(target.position, point);
            float attenuation = 1f - Mathf.Clamp01(distanceToImpact / 10f);
            if (enableTraumaShaker)
            {
                EnsureTraumaPivot();
                if (traumaShaker != null)
                {
                    traumaShaker.AddTrauma(Mathf.Clamp01(strength * attenuation * 0.65f));
                }
                return;
            }

            impulse = Mathf.Max(impulse, .15f * strength * attenuation);
            impulseTime = Mathf.Max(impulseTime, .15f);
        }

        /// <summary>Đổi đối tượng bám theo. snap = true thì nhảy ngay tới vị trí mới, không trượt.</summary>
        public void SetTarget(Transform newTarget, bool snap = true)
        {
            target = newTarget;
            if (snap && target != null)
            {
                velocity = Vector3.zero;
                followPosition = DesiredPosition();
                impulse = impulseTime = 0f;
                if (traumaShaker != null)
                {
                    traumaShaker.ClearTrauma();
                }
                transform.position = followPosition;
            }
        }

        public void SetBossFocus(BossEnemy boss) => bossFocus=boss;

        private void LateUpdate()
        {
            if (target == null)
            {
                return;
            }

            Quaternion baseRotation = Quaternion.Euler(pitch, 0f, 0f);
            followPosition = Vector3.SmoothDamp(followPosition, DesiredPosition(), ref velocity, smoothTime);
            if (enableTraumaShaker && traumaShaker != null)
            {
                if (Time.timeScale <= 0f)
                {
                    transform.position = followPosition;
                    transform.rotation = baseRotation;
                    return;
                }

                Vector3 posOffset = traumaShaker.CurrentPositionOffset;
                Vector3 eulerOffset = traumaShaker.CurrentEulerOffset;
                transform.position = followPosition + baseRotation * posOffset;
                transform.rotation = baseRotation * Quaternion.Euler(eulerOffset);
                return;
            }

            transform.rotation = baseRotation;
            Vector3 shake = Vector3.zero;
            if (impulseTime > 0f)
            {
                impulseTime = Mathf.Max(0f, impulseTime - Time.deltaTime);
                float weight = impulseTime / .15f;
                shake = (transform.right * Mathf.Sin(Time.time * 64f) + transform.up * Mathf.Cos(Time.time * 51f) * .6f) * (impulse * weight * weight);
                if (impulseTime <= 0f) impulse = 0f;
            }
            transform.position = followPosition + shake;
        }

        private Vector3 DesiredPosition()
        {
            var lookAt = target.position + Vector3.up * lookAtHeight;
            float framingDistance=distance;
            if(bossFocus!=null && !bossFocus.IsDead)
            {
                Vector3 toBoss=bossFocus.transform.position-target.position;toBoss.y=0;
                // Keep both fighter and giant readable, and reveal enough floor to dodge the large seals.
                lookAt+=Vector3.ClampMagnitude(toBoss*.52f,4.3f)+Vector3.up*.72f;
                framingDistance+=3.7f+Mathf.Clamp(toBoss.magnitude*.12f,0,1.4f);
            }
            return lookAt - Quaternion.Euler(pitch, 0f, 0f) * Vector3.forward * framingDistance;
        }
    }
}
