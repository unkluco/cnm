using System;
using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using LightSouls.Common;
using LightSouls.Common.Localization;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Juice;
using LightSouls.Combat.Runes;
using LightSouls.Combat.UI;

namespace LightSouls.Combat
{
    /// <summary>
    /// Điều khiển di chuyển nhân vật góc nhìn Top-Down.
    /// Hỗ trợ cả bàn phím (WASD), cần Analog ảo, kỹ năng Lướt (Dash),
    /// và diễn hoạt mượt mà các chi (chân, tay, thân người nghiêng nhấp nhô về trước-sau khi chạy).
    /// </summary>
    [RequireComponent(typeof(CharacterController))]
    public class PlayerMovement : MonoBehaviour, ISpeedModifiable
    {
        [Header("Thông số di chuyển")]
        [SerializeField] private float moveSpeed = 5.5f;
        [SerializeField] private float rotationSpeed = 14f;
        [SerializeField] private float gravity = 20f;

        private readonly System.Collections.Generic.Dictionary<object, float> _speedMultipliers = new System.Collections.Generic.Dictionary<object, float>();

        public void SetSpeedMultiplier(object source, float multiplier)
        {
            if (source == null) return;
            _speedMultipliers[source] = Mathf.Max(0f, multiplier);
        }

        public void RemoveSpeedMultiplier(object source)
        {
            if (source == null) return;
            _speedMultipliers.Remove(source);
        }

        public float CurrentSpeedMultiplier
        {
            get
            {
                float total = 1f;
                foreach (var kvp in _speedMultipliers)
                {
                    total *= kvp.Value;
                }
                return Mathf.Max(0f, total);
            }
        }

        public float EffectiveMoveSpeed => moveSpeed * CurrentSpeedMultiplier * (AdminSandboxState.DoubleSpeed ? 2f : 1f);

        [Header("Kỹ năng Lướt (Dash Skill)")]
        [SerializeField] private float dashSpeed = 18f;
        [SerializeField] private float dashDuration = 0.22f;
        [SerializeField] private float dashCooldown = 1.0f;
        [SerializeField] private DashTrailEffect dashTrailEffect;

        [Header("Input System")]
        [Tooltip("Action Move từ Input Asset (Map Player).")]
        [SerializeField] private InputActionReference moveAction;
        [Tooltip("Action Dash từ Input Asset (Map Player).")]
        [SerializeField] private InputActionReference dashAction;

        [Header("Khớp chi mô hình người (Procedural Animation)")]
        [SerializeField] private Transform torso;
        [SerializeField] private Transform leftArm;
        [SerializeField] private Transform rightArm;
        [SerializeField] private Transform leftLeg;
        [SerializeField] private Transform rightLeg;

        private CharacterController _controller;
        private Camera _mainCamera;
        private Vector2 _inputVector;
        private Vector3 _velocity;
        private bool _isInputActive = true;
        private bool _runeDashMode;

        /// <summary>Khi bật (chế độ AR), hướng di chuyển và lướt bám theo góc nhìn của Camera.main.</summary>
        public bool CameraRelativeMovement { get; set; }

        private bool _isDashing = false;
        private float _lastDashTime = -999f;
        private Vector3 _dashDirection;
        private const float PerfectDashCooldown = 0.65f;
        private const float PerfectDashScanRadius = 3.2f;
        private const float PerfectDashBossScanRadius = 6f;
        private readonly Collider[] _threatBuffer = new Collider[16];
        private float _nextPerfectDashReadyAt = -999f;

        // Góc gốc của cánh tay phải khi giương vũ khí (Combat Stance)
        private Quaternion _rightArmDefaultRotation = Quaternion.Euler(-35f, -8f, 12f);
        private Quaternion _torsoDefaultRotation = Quaternion.identity;
        private Quaternion _leftArmDefaultRotation=Quaternion.identity,_leftLegDefaultRotation=Quaternion.identity,_rightLegDefaultRotation=Quaternion.identity;

        public Vector2 InputVector => _inputVector;
        public bool IsMoving => _inputVector.sqrMagnitude > 0.01f;
        public bool IsDashing => _isDashing;
        public bool RuneDashMode => _runeDashMode;
        public Vector3 FacingDirection => transform.forward;
        public float DashCooldownRemaining => AdminSandboxState.NoCooldown ? 0f : Mathf.Max(0f, (_lastDashTime + EffectiveDashCooldown) - Time.time);
        public float DashCooldownRatio => Mathf.Clamp01(DashCooldownRemaining / Mathf.Max(0.01f, EffectiveDashCooldown));

        /// <summary>Thời gian hồi lướt sau hệ số trang bị (Áo Choàng Bóng Đêm...).</summary>
        public float EffectiveDashCooldown => dashCooldown * StatOr1(LightSouls.Combat.Stats.StatType.DashCooldown);

        /// <summary>Tốc độ lướt sau hệ số trang bị (Giày Lò Xo lướt xa hơn trong cùng thời gian).</summary>
        public float EffectiveDashSpeed => dashSpeed * StatOr1(LightSouls.Combat.Stats.StatType.DashDistance);

        private LightSouls.Combat.Stats.PlayerStats _stats;

        private float StatOr1(LightSouls.Combat.Stats.StatType stat)
        {
            if (_stats == null) _stats = GetComponent<LightSouls.Combat.Stats.PlayerStats>();
            return _stats != null ? _stats.Get(stat) : 1f;
        }

        public event Action OnDashExecuted;
        public event Action<Vector3> OnPerfectDash;
        public int PerfectDashCount { get; private set; }

        private void Awake()
        {
            _controller = GetComponent<CharacterController>();

            // Cấu hình kích thước CharacterController đúng chuẩn Humanoid
            _controller.height = 1.8f;
            _controller.radius = 0.45f;
            _controller.center = new Vector3(0f, 0.9f, 0f);

            if (rightArm != null)
            {
                _rightArmDefaultRotation = rightArm.localRotation;
            }
            if (torso != null)
            {
                _torsoDefaultRotation = torso.localRotation;
            }
            if(leftArm!=null)_leftArmDefaultRotation=leftArm.localRotation;
            if(leftLeg!=null)_leftLegDefaultRotation=leftLeg.localRotation;
            if(rightLeg!=null)_rightLegDefaultRotation=rightLeg.localRotation;

            if (dashTrailEffect == null)
            {
                dashTrailEffect = GetComponent<DashTrailEffect>();
            }
        }

        private void OnEnable()
        {
            if (moveAction != null && moveAction.action != null)
            {
                moveAction.action.Enable();
            }

            if (dashAction != null && dashAction.action != null)
            {
                dashAction.action.Enable();
                dashAction.action.performed += OnDashInput;
            }
        }

        private void OnDisable()
        {
            if (moveAction != null && moveAction.action != null)
            {
                moveAction.action.Disable();
            }

            if (dashAction != null && dashAction.action != null)
            {
                dashAction.action.performed -= OnDashInput;
                dashAction.action.Disable();
            }
        }

        private void Update()
        {
            ReadMovementInput();

            if (_isDashing)
            {
                // Khi đang dash: di chuyển tốc độ cao theo hướng dash
                _controller.Move(_dashDirection * (EffectiveDashSpeed * Time.deltaTime));
            }
            else
            {
                ApplyMovement();
                ApplyRotation();
            }

            AnimateLimbsAndTorso();
        }

        private void OnDashInput(InputAction.CallbackContext context)
        {
            if (!_isInputActive||_runeDashMode) return;
            PerformDash();
        }

        public void SetRuneDashMode(bool enabled)=>_runeDashMode=enabled;

        /// <summary>
        /// Kích hoạt kỹ năng Lướt (Dash).
        /// Lướt nhân vật về hướng đang di chuyển (hoặc hướng đang nhìn nếu đứng yên),
        /// tạo vệt trắng phía sau.
        /// </summary>
        public void PerformDash()=>TryPerformDash();

        public bool TryPerformDash()
        {
            if (_isDashing || !_isInputActive||Time.timeScale<=0||GetComponent<PlayerController>()?.IsDead==true) return false;
            if (!AdminSandboxState.NoCooldown && Time.time < _lastDashTime + EffectiveDashCooldown) return false;

            _lastDashTime = Time.time;

            // Xác định hướng lướt: ưu tiên hướng đang di chuyển
            if (IsMoving)
            {
                _dashDirection = InputToWorldDirection(_inputVector).normalized;
                if (_dashDirection.sqrMagnitude < 0.0001f) _dashDirection = transform.forward;
            }
            else
            {
                _dashDirection = transform.forward;
            }

            // Xoay tức thì theo hướng lướt
            transform.rotation = Quaternion.LookRotation(_dashDirection, Vector3.up);

            StartCoroutine(DashRoutine());

            OnDashExecuted?.Invoke();
            TryEvaluatePerfectDash();

            // Rung phản hồi nếu thiết bị hỗ trợ
            if (GameSettings.VibrationEnabled)
            {
                #if UNITY_ANDROID && !UNITY_EDITOR
                Handheld.Vibrate();
                #endif
            }
            return true;
        }

        private void TryEvaluatePerfectDash()
        {
            if (Time.time < _nextPerfectDashReadyAt) return;

            int hitCount = Physics.OverlapSphereNonAlloc(transform.position, PerfectDashScanRadius, _threatBuffer, 1 << 10, QueryTriggerInteraction.Collide);
            for (int i = 0; i < hitCount; i++)
            {
                if (_threatBuffer[i] != null)
                {
                    TryTriggerPerfectDash(_threatBuffer[i].transform.position);
                    return;
                }
            }

            float scanSq = PerfectDashScanRadius * PerfectDashScanRadius;
            var telegraphs = ArcaneTelegraph.Active;
            for (int i = telegraphs.Count - 1; i >= 0; i--)
            {
                ArcaneTelegraph telegraph = telegraphs[i];
                if (telegraph == null || telegraph.Style != TelegraphStyle.Danger || !telegraph.IsVisible) continue;
                Vector3 delta = telegraph.transform.position - transform.position;
                delta.y = 0f;
                if (delta.sqrMagnitude <= scanSq)
                {
                    TryTriggerPerfectDash(telegraph.transform.position);
                    return;
                }
            }

            if (RuneClashController.FindCastingBossThreat(transform.position, PerfectDashBossScanRadius, out Vector3 bossThreatPos))
            {
                TryTriggerPerfectDash(bossThreatPos);
            }
        }

        public bool TryTriggerPerfectDash(Vector3 threatPosition)
        {
            if (Time.time < _nextPerfectDashReadyAt) return false;
            _nextPerfectDashReadyAt = Time.time + PerfectDashCooldown;
            PerfectDashCount++;
            SoulLightController.AddSoulLightFor(gameObject, SoulLightController.PerfectDashGain);
            VfxFactory.Ring(transform.position, DarkFantasyTheme.Gold, 1.5f, 0.35f, 24);
            VfxFactory.Burst(transform.position + Vector3.up * 0.9f, DarkFantasyTheme.Gold, 14, 4.2f, 0.16f, 0.38f, 0.2f);
            CombatImpactFeedback.Emit(transform.position, 0.45f);
            CombatToast.Show(LocalizationService.Get("combat.perfect_dash", "LƯỚT HOÀN HẢO! +25 Hồn Quang"));
            OnPerfectDash?.Invoke(threatPosition);
            return true;
        }

        private IEnumerator DashRoutine()
        {
            _isDashing = true;

            if (dashTrailEffect != null)
            {
                dashTrailEffect.StartDashTrail(dashDuration);
            }

            yield return new WaitForSeconds(dashDuration);

            _isDashing = false;

            if (dashTrailEffect != null)
            {
                dashTrailEffect.StopDashTrail();
            }
        }

        private void AnimateLimbsAndTorso()
        {
            if (_isDashing)
            {
                // Khi Dash: người chúi mạnh về phía trước, chân co lại tạo thế lao đi
                if (torso != null)
                {
                    torso.localRotation = Quaternion.Slerp(torso.localRotation, _torsoDefaultRotation*Quaternion.Euler(24f, 0f, 0f), 20f * Time.deltaTime);
                }
                if (leftLeg != null) leftLeg.localRotation = _leftLegDefaultRotation*Quaternion.Euler(-25f, 0f, 0f);
                if (rightLeg != null) rightLeg.localRotation = _rightLegDefaultRotation*Quaternion.Euler(35f, 0f, 0f);
                return;
            }

            if (IsMoving)
            {
                float cycle = Mathf.Sin(Time.time * 12f);
                float bobCycle = Mathf.Sin(Time.time * 24f);

                // 1. Chân bước nhịp nhàng luân phiên
                if (leftLeg != null) leftLeg.localRotation = _leftLegDefaultRotation*Quaternion.Euler(cycle * 32f, 0f, 0f);
                if (rightLeg != null) rightLeg.localRotation = _rightLegDefaultRotation*Quaternion.Euler(-cycle * 32f, 0f, 0f);

                // 2. Tay trái vung ngược pha với chân trái
                if (leftArm != null) leftArm.localRotation = _leftArmDefaultRotation*Quaternion.Euler(-cycle * 28f, 0f, 0f);

                // 3. Tay phải (cầm vũ khí đưa lên 1 góc): giữ tư thế cầm vũ khí và nhấp nhô nhẹ đồng bộ bước chạy
                if (rightArm != null)
                {
                    Quaternion bob = Quaternion.Euler(bobCycle * 4f, 0f, 0f);
                    rightArm.localRotation = _rightArmDefaultRotation * bob;
                }

                // 4. Thân người (Torso): nghiêng về phía trước 10-12 độ và nhấp nhô trước-sau theo bước chạy
                if (torso != null)
                {
                    float forwardLean = 11f;
                    float sway = bobCycle * 3f;
                    torso.localRotation = _torsoDefaultRotation*Quaternion.Euler(forwardLean + sway, 0f, 0f);
                }
            }
            else
            {
                // Khi đứng yên: trở về tư thế idle tự nhiên, thân người thở nhẹ
                float idleBreathing = Mathf.Sin(Time.time * 2.5f) * 1.5f;

                if (leftLeg != null) leftLeg.localRotation = Quaternion.Slerp(leftLeg.localRotation, _leftLegDefaultRotation, 10f * Time.deltaTime);
                if (rightLeg != null) rightLeg.localRotation = Quaternion.Slerp(rightLeg.localRotation, _rightLegDefaultRotation, 10f * Time.deltaTime);
                if (leftArm != null) leftArm.localRotation = Quaternion.Slerp(leftArm.localRotation, _leftArmDefaultRotation, 10f * Time.deltaTime);
                if (rightArm != null) rightArm.localRotation = Quaternion.Slerp(rightArm.localRotation, _rightArmDefaultRotation, 10f * Time.deltaTime);
                if (torso != null)
                {
                    Quaternion targetIdle = _torsoDefaultRotation * Quaternion.Euler(idleBreathing, 0f, 0f);
                    torso.localRotation = Quaternion.Slerp(torso.localRotation, targetIdle, 10f * Time.deltaTime);
                }
            }
        }

        private void ReadMovementInput()
        {
            if (!_isInputActive || _isDashing)
            {
                _inputVector = Vector2.zero;
                return;
            }

            // Đọc input qua action Player/Move (bàn phím, tay cầm và cần analog trên màn hình đều đi qua action này).
            _inputVector = moveAction != null && moveAction.action != null
                ? moveAction.action.ReadValue<Vector2>()
                : Vector2.zero;

            // Giới hạn độ dài vector input tối đa là 1 (tránh di chuyển chéo bị nhanh hơn)
            if (_inputVector.sqrMagnitude > 1f)
            {
                _inputVector.Normalize();
            }
        }

        private Vector3 InputToWorldDirection(Vector2 input)
        {
            if (!CameraRelativeMovement)
            {
                return new Vector3(input.x, 0f, input.y);
            }
            if (_mainCamera == null) _mainCamera = Camera.main;
            if (_mainCamera == null)
            {
                return new Vector3(input.x, 0f, input.y);
            }

            Transform cam = _mainCamera.transform;
            Vector3 forward = cam.forward;
            forward.y = 0f;
            if (forward.sqrMagnitude < 0.0001f)
            {
                forward = cam.up;
                forward.y = 0f;
            }
            forward.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
            return right * input.x + forward * input.y;
        }

        private void ApplyMovement()
        {
            // Chuyển đổi input 2D sang không gian 3D thế giới (X và Z)
            Vector3 moveDirection = InputToWorldDirection(_inputVector);
            Vector3 motion = moveDirection * (EffectiveMoveSpeed * Time.deltaTime);

            // Xử lý trọng lực để chân luôn chạm sàn Y=0
            if (_controller.isGrounded)
            {
                _velocity.y = -0.5f;
            }
            else
            {
                _velocity.y -= gravity * Time.deltaTime;
            }

            motion.y = _velocity.y * Time.deltaTime;
            _controller.Move(motion);
        }

        private void ApplyRotation()
        {
            if (_inputVector.sqrMagnitude > 0.04f)
            {
                Vector3 targetDir = InputToWorldDirection(_inputVector);
                if (targetDir.sqrMagnitude > 0.0001f)
                {
                    Quaternion targetRot = Quaternion.LookRotation(targetDir, Vector3.up);
                    transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, rotationSpeed * Time.deltaTime);
                }
            }
        }

        public void SetInputActive(bool active)
        {
            _isInputActive = active;
            if (!active)
            {
                _inputVector = Vector2.zero;
            }
        }

        public void RotateTowards(Vector3 direction)
        {
            direction.y = 0;
            if (direction.sqrMagnitude > 0.01f)
            {
                transform.rotation = Quaternion.LookRotation(direction.normalized, Vector3.up);
            }
        }

        public void SetArmAndTorsoReferences(Transform tTorso, Transform tLeftArm, Transform tRightArm, Transform tLeftLeg, Transform tRightLeg)
        {
            torso = tTorso;
            leftArm = tLeftArm;
            rightArm = tRightArm;
            leftLeg = tLeftLeg;
            rightLeg = tRightLeg;

            if (rightArm != null) _rightArmDefaultRotation = rightArm.localRotation;
            if (torso != null) _torsoDefaultRotation = torso.localRotation;
        }
    }
}
