using System;
using System.Collections;
using System.Collections.Generic;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using UnityEngine.Rendering;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace LightSouls.AR
{
    public enum ARTrackingMode
    {
        Initializing = 0,
        ARCore = 1,
        CameraGyroFallback = 2
    }

    /// <summary>
    /// Điều phối AR Foundation (ARKit trên iOS / ARCore trên Android):
    /// - Đảm bảo XROrigin.CameraYOffset = 0 để triệt tiêu độ lệch 1.1176m của Device Tracking Origin Mode trên iOS ARKit.
    /// - Hiển thị vòng tròn ngắm 3D (reticle) ưu tiên mặt bàn cao/gần camera/gần tâm màn hình thay vì sàn nhà.
    /// - Khóa cứng mô hình theo ARAnchor 6DoF ngoài đời thực (không bao giờ trôi theo camera).
    /// - Đóng băng an toàn và tự khôi phục neo khi ARSession mất dấu tạm thời hoặc reset.
    /// - Hỗ trợ người chơi chủ động Di chuyển (kéo 1 ngón), Xoay (2 ngón / nút ±15°) và Đổi tỉ lệ (chụm 2 ngón / nút ±) khi bật Chỉnh AR.
    /// </summary>
    public sealed class ARTabletopAnchorRig : MonoBehaviour
    {
        [Header("Tham chiếu XR / AR")]
        [SerializeField] private XROrigin xrOrigin;
        [SerializeField] private ARSession arSession;
        [SerializeField] private ARPlaneManager planeManager;
        [SerializeField] private ARRaycastManager raycastManager;
        [SerializeField] private ARAnchorManager anchorManager;
        [SerializeField] private ARCameraManager cameraManager;
        [SerializeField] private ARCameraBackground cameraBackground;
        [SerializeField] private Camera arCamera;
        [SerializeField] private Light directionalLight;
        [SerializeField] private Transform arenaOrigin;

        [Header("Cấu hình Tabletop")]
        [SerializeField, Min(1.5f)] private float fallbackTimeoutSeconds = 4.5f;
        [SerializeField, Min(8f)] private float defaultArenaDiameter = 28f;

        private const int OuterRingSegments = 64;
        private const int InnerRingSegments = 32;

        private readonly List<ARRaycastHit> raycastHits = new List<ARRaycastHit>();
        private readonly List<TabletopPlaneCandidate> candidateBuffer = new List<TabletopPlaneCandidate>(24);
        private readonly List<ARPlane> candidatePlanes = new List<ARPlane>(24);

        private ARAnchor activeAnchor;
        private Pose lastARCoreSessionPose = Pose.identity;
        private Pose fallbackOriginPose = Pose.identity;
        private float activeArenaDiameter = 28f;
        private float userYawOffsetDegrees;
        private float nextPlanePollTime;
        private float baseLightIntensity = 1.1f;
        private bool isTrackingInterrupted;

        // Trạng thái thao tác chủ động (Chỉnh AR: kéo 1 ngón di chuyển, 2 ngón xoay & thu phóng)
        private bool isDraggingArena;
        private ARPlane lastDragHitPlane;
        private bool wasTwoFingerGesture;
        private float prevPinchDistance;
        private float prevTwistAngle;

        // Vòng tròn ngắm 3D (Reticle) trước khi đặt
        private GameObject reticleRoot;
        private LineRenderer outerFootprintRing;
        private LineRenderer innerAimRing;
        private readonly LineRenderer[] crosshairTicks = new LineRenderer[4];
        private MeshRenderer centerDotRenderer;
        private Material reticleOuterMat;
        private Material reticleInnerMat;
        private ARPlane currentReticlePlane;

        // Fallback Camera + Gyro
        private WebCamTexture webCam;
        private GameObject backgroundQuad;
        private Material backgroundMat;
        private bool gyroEnabled;
        private Quaternion gyroCalibrationInverse = Quaternion.identity;
        private bool hasGyroBaseline;
        private float fallbackYaw = 0f;
        private float fallbackPitch = 52f;
        private float fallbackDistance = 0.95f;

        public ARTrackingMode Mode { get; private set; } = ARTrackingMode.Initializing;
        public bool IsPlaced { get; private set; }
        public bool IsManipulationMode { get; private set; }
        public bool HasActiveAnchor => activeAnchor != null;
        public TrackingState ActiveAnchorTrackingState => activeAnchor != null ? activeAnchor.trackingState : TrackingState.None;
        public bool HasValidReticleTarget { get; private set; }
        public Pose CurrentReticlePose { get; private set; } = Pose.identity;
        public Vector2 CurrentReticlePlaneSize { get; private set; } = new Vector2(0.65f, 0.65f);
        public TabletopSurfaceLevel CurrentReticleSurfaceLevel { get; private set; } = TabletopSurfaceLevel.SingleOrTabletop;
        public Vector2 LargestPlaneSize { get; private set; } = new Vector2(0.85f, 0.85f);
        public int DetectedPlaneCount { get; private set; }
        public float UserScaleMultiplier { get; private set; } = 1f;
        public float UserYawOffsetDegrees => userYawOffsetDegrees;
        public float CurrentOriginScale { get; private set; } = 28f;
        public string StatusSummary { get; private set; } = "Đang khởi tạo AR...";
        public bool CameraPermissionGranted { get; private set; } = true;

        public event Action<Vector2, ARArenaTier> OnArenaPlaced;
        public event Action OnReanchorRequested;
        public event Action<bool> OnManipulationModeChanged;

        private void Awake()
        {
            if (directionalLight != null) baseLightIntensity = directionalLight.intensity;
            if (arCamera != null)
            {
                arCamera.nearClipPlane = 0.02f;
                arCamera.farClipPlane = 80f;
            }
            activeArenaDiameter = defaultArenaDiameter;
            EnforceZeroCameraYOffset();
        }

        private void EnforceZeroCameraYOffset()
        {
            if (xrOrigin == null) return;
            // ARKit luôn dùng Device Tracking Origin Mode; nếu để mặc định 1.1176m sẽ làm sàn đấu tụt xuống 1.12m và bị trôi thị sai.
            xrOrigin.CameraYOffset = 0f;
            if (xrOrigin.CameraFloorOffsetObject != null)
            {
                xrOrigin.CameraFloorOffsetObject.transform.localPosition = Vector3.zero;
                xrOrigin.CameraFloorOffsetObject.transform.localRotation = Quaternion.identity;
            }
        }

        private void OnEnable()
        {
            if (cameraManager != null)
            {
                cameraManager.frameReceived += HandleCameraFrameReceived;
            }
            ARSession.stateChanged += HandleARSessionStateChanged;
        }

        private void OnDisable()
        {
            if (cameraManager != null)
            {
                cameraManager.frameReceived -= HandleCameraFrameReceived;
            }
            ARSession.stateChanged -= HandleARSessionStateChanged;
            StopWebCam();
            SetReticleVisible(false);
        }

        private void OnDestroy()
        {
            ClearActiveAnchor();
            if (reticleRoot != null) Destroy(reticleRoot);
            if (reticleOuterMat != null) Destroy(reticleOuterMat);
            if (reticleInnerMat != null) Destroy(reticleInnerMat);
            if (backgroundMat != null) Destroy(backgroundMat);
        }

        private void Start()
        {
            StartCoroutine(InitializeRoutine());
        }

        private IEnumerator InitializeRoutine()
        {
            StatusSummary = "Đang kiểm tra quyền Camera...";

#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Permission.HasUserAuthorizedPermission(Permission.Camera))
            {
                Permission.RequestUserPermission(Permission.Camera);
                float waitUntil = Time.realtimeSinceStartup + 8f;
                while (!Permission.HasUserAuthorizedPermission(Permission.Camera) && Time.realtimeSinceStartup < waitUntil)
                {
                    yield return null;
                }
            }

            CameraPermissionGranted = Permission.HasUserAuthorizedPermission(Permission.Camera);
            if (!CameraPermissionGranted)
            {
                ActivateCameraGyroFallback("Chưa có quyền Camera. Đang chạy góc nhìn cảm biến dự phòng.");
                yield break;
            }
#endif

#if UNITY_EDITOR
            if (arSession == null || !arSession.enabled)
            {
                ActivateCameraGyroFallback("Editor Preview (Camera/Gyro Fallback).");
                yield break;
            }
#endif

            StatusSummary = "Đang khởi tạo AR...";
            if (arSession != null)
            {
                yield return ARSession.CheckAvailability();
                if (ARSession.state == ARSessionState.NeedsInstall)
                {
                    StatusSummary = "Đang cài đặt dịch vụ AR...";
                    yield return ARSession.Install();
                }

                float deadline = Time.realtimeSinceStartup + fallbackTimeoutSeconds;
                while (Time.realtimeSinceStartup < deadline)
                {
                    ARSessionState state = ARSession.state;
                    if (state == ARSessionState.Unsupported)
                    {
                        break;
                    }
                    if (state == ARSessionState.Ready || state == ARSessionState.SessionInitializing || state == ARSessionState.SessionTracking)
                    {
                        Mode = ARTrackingMode.ARCore;
                        EnforceZeroCameraYOffset();
                        StatusSummary = "Hãy hướng camera vào mặt bàn phẳng để hiện vòng tròn ngắm.";
                        SetPlanesVisible(true);
                        EnsureReticleVisual();
                        yield break;
                    }
                    yield return null;
                }
            }

            ActivateCameraGyroFallback("Thiết bị chưa bật AR — tự động chuyển sang Camera + Gyro.");
        }

        private void HandleARSessionStateChanged(ARSessionStateChangedEventArgs args)
        {
            if (Mode != ARTrackingMode.ARCore || !IsPlaced) return;

            if (args.state == ARSessionState.SessionTracking)
            {
                EnforceZeroCameraYOffset();
                // Nếu sau khi gián đoạn/relocalize mà ARAnchor cũ bị hủy, tự động tạo lại neo tại vị trí hợp lệ cuối cùng
                if (activeAnchor == null && !isDraggingArena)
                {
                    RebindAnchorAtSessionPose(lastARCoreSessionPose, null);
                }

                if (isTrackingInterrupted)
                {
                    isTrackingInterrupted = false;
                    StatusSummary = ARTabletopMath.FormatPlacementStatus(true, HasActiveAnchor, LargestPlaneSize, CurrentOriginScale);
                }
            }
            else if (args.state == ARSessionState.SessionInitializing || args.state == ARSessionState.Ready)
            {
                isTrackingInterrupted = true;
                StatusSummary = "Tạm mất dấu không gian AR — Hướng chậm camera lại mặt bàn để khôi phục...";
            }
        }

        public void ActivateCameraGyroFallback(string reason)
        {
            Mode = ARTrackingMode.CameraGyroFallback;
            StatusSummary = reason;
            LargestPlaneSize = new Vector2(0.9f, 0.9f);
            DetectedPlaneCount = 1;
            HasValidReticleTarget = false;
            SetManipulationMode(false);
            SetReticleVisible(false);

            if (planeManager != null) planeManager.enabled = false;
            if (raycastManager != null) raycastManager.enabled = false;
            if (anchorManager != null) anchorManager.enabled = false;
            if (cameraBackground != null) cameraBackground.enabled = false;
            if (cameraManager != null) cameraManager.enabled = false;
            if (arSession != null) arSession.enabled = false;

            if (arCamera != null)
            {
                var poseDriver = arCamera.GetComponent<UnityEngine.InputSystem.XR.TrackedPoseDriver>();
                if (poseDriver != null) poseDriver.enabled = false;
                arCamera.clearFlags = CameraClearFlags.SolidColor;
                arCamera.backgroundColor = new Color(0.06f, 0.08f, 0.11f, 1f);
            }

            StartRearWebCam();
            TryEnableAttitudeSensor();
            ApplyFallbackRigPose();
        }

        private void StartRearWebCam()
        {
            if (!CameraPermissionGranted || webCam != null) return;
            try
            {
                var devices = WebCamTexture.devices;
                if (devices == null || devices.Length == 0) return;

                string chosen = devices[0].name;
                foreach (var d in devices)
                {
                    if (!d.isFrontFacing)
                    {
                        chosen = d.name;
                        break;
                    }
                }

                webCam = new WebCamTexture(chosen, 1280, 720, 30);
                webCam.Play();
                EnsureBackgroundQuad();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ARTabletopAnchorRig] Không thể mở WebCamTexture: {ex.Message}", this);
            }
        }

        private void StopWebCam()
        {
            if (webCam != null)
            {
                if (webCam.isPlaying) webCam.Stop();
                Destroy(webCam);
                webCam = null;
            }
        }

        private void EnsureBackgroundQuad()
        {
            if (arCamera == null || backgroundQuad != null) return;
            backgroundQuad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            backgroundQuad.name = "FallbackCameraQuad";
            var col = backgroundQuad.GetComponent<Collider>();
            if (col != null) Destroy(col);

            backgroundQuad.transform.SetParent(arCamera.transform, false);
            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Texture");
            backgroundMat = new Material(unlit);
            if (webCam != null) backgroundMat.mainTexture = webCam;

            var mr = backgroundQuad.GetComponent<MeshRenderer>();
            mr.sharedMaterial = backgroundMat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;
            UpdateBackgroundQuadGeometry();
        }

        private void UpdateBackgroundQuadGeometry()
        {
            if (backgroundQuad == null || arCamera == null) return;
            float dist = arCamera.farClipPlane * 0.85f;
            float height = 2f * dist * Mathf.Tan(arCamera.fieldOfView * 0.5f * Mathf.Deg2Rad);
            float width = height * Mathf.Max(0.5f, arCamera.aspect);

            backgroundQuad.transform.localPosition = new Vector3(0f, 0f, dist);
            float rotAngle = webCam != null ? -webCam.videoRotationAngle : 0f;
            backgroundQuad.transform.localRotation = Quaternion.Euler(0f, 0f, rotAngle);

            bool swapAxes = webCam != null && (Mathf.Abs(webCam.videoRotationAngle) == 90 || Mathf.Abs(webCam.videoRotationAngle) == 270);
            float sx = swapAxes ? height : width;
            float sy = swapAxes ? width : height;
            if (webCam != null && webCam.videoVerticallyMirrored) sy = -sy;
            backgroundQuad.transform.localScale = new Vector3(sx, sy, 1f);
        }

        private void TryEnableAttitudeSensor()
        {
            var attitude = AttitudeSensor.current;
            if (attitude != null)
            {
                InputSystem.EnableDevice(attitude);
                gyroEnabled = attitude.enabled;
                hasGyroBaseline = false;
            }
        }

        private void Update()
        {
            if (Mode == ARTrackingMode.ARCore)
            {
                EnforceZeroCameraYOffset();
                PollDetectedPlanes();
                if (!IsPlaced)
                {
                    UpdateReticleTarget();
                    UpdateReticleVisual();
                    HandlePlacementTap();
                }
                else if (IsManipulationMode)
                {
                    HandleActiveManipulationGestures();
                }
            }
            else if (Mode == ARTrackingMode.CameraGyroFallback)
            {
                UpdateBackgroundQuadGeometry();
                UpdateFallbackCameraOrbit();
                if (!IsPlaced)
                {
                    HandlePlacementTap();
                }
                else if (IsManipulationMode)
                {
                    HandleActiveManipulationGestures();
                }
            }
        }

        private void LateUpdate()
        {
            if (!IsPlaced || xrOrigin == null || arenaOrigin == null) return;

            if (Mode == ARTrackingMode.ARCore)
            {
                if (isDraggingArena)
                {
                    ApplyOriginTransform(lastARCoreSessionPose);
                    return;
                }

                bool sessionTracking = ARSession.state == ARSessionState.SessionTracking;
                if (sessionTracking && activeAnchor != null)
                {
                    TrackingState trackState = activeAnchor.trackingState;
                    if (trackState == TrackingState.Tracking)
                    {
                        lastARCoreSessionPose = new Pose(activeAnchor.transform.localPosition, activeAnchor.transform.localRotation);
                        if (isTrackingInterrupted)
                        {
                            isTrackingInterrupted = false;
                            if (!IsManipulationMode)
                            {
                                StatusSummary = ARTabletopMath.FormatPlacementStatus(true, true, LargestPlaneSize, CurrentOriginScale);
                            }
                        }
                    }
                    else if (trackState == TrackingState.None)
                    {
                        isTrackingInterrupted = true;
                    }
                }
                else if (sessionTracking && activeAnchor == null)
                {
                    RebindAnchorAtSessionPose(lastARCoreSessionPose, null);
                }

                // Giữ cố định XROrigin theo tọa độ ARAnchor trong không gian thực (không bao giờ đọc vị trí/hướng camera)
                ApplyOriginTransform(lastARCoreSessionPose);
            }
            else if (Mode == ARTrackingMode.CameraGyroFallback)
            {
                ApplyFallbackRigPose();
            }
        }

        public void ToggleManipulationMode() => SetManipulationMode(!IsManipulationMode);

        public void SetManipulationMode(bool active)
        {
            bool next = active && IsPlaced;
            if (IsManipulationMode == next) return;

            if (!next && isDraggingArena)
            {
                FinishDragAndRebindAnchor();
            }

            IsManipulationMode = next;
            wasTwoFingerGesture = false;

            if (Mode == ARTrackingMode.ARCore && IsPlaced)
            {
                SetPlanesVisible(IsManipulationMode);
                StatusSummary = IsManipulationMode
                    ? "Chế độ Chỉnh AR: Kéo 1 ngón để dời vị trí · 2 ngón xoay/thu phóng · Bấm Khóa khi xong."
                    : ARTabletopMath.FormatPlacementStatus(true, HasActiveAnchor, LargestPlaneSize, CurrentOriginScale);
            }

            OnManipulationModeChanged?.Invoke(IsManipulationMode);
        }

        public void RotateArena(float deltaYawDegrees)
        {
            userYawOffsetDegrees = Mathf.Repeat(userYawOffsetDegrees + deltaYawDegrees + 180f, 360f) - 180f;
            if (IsPlaced)
            {
                ApplyScaleAndPose(GetCurrentActivePose());
            }
            else
            {
                UpdateReticleVisual();
            }
        }

        private void HandleActiveManipulationGestures()
        {
            if (Touchscreen.current != null)
            {
                // Thu thập tối đa 2 ngón tay đang chạm ngoài vùng UI
                Vector2 touch0 = default;
                Vector2 touch1 = default;
                int touchCount = 0;

                var touches = Touchscreen.current.touches;
                for (int i = 0; i < touches.Count && touchCount < 2; i++)
                {
                    TouchControl tc = touches[i];
                    if (!tc.press.isPressed) continue;
                    int id = tc.touchId.ReadValue();
                    if (IsPointerOverUi(id)) continue;

                    if (touchCount == 0) touch0 = tc.position.ReadValue();
                    else touch1 = tc.position.ReadValue();
                    touchCount++;
                }

                if (touchCount == 2)
                {
                    if (isDraggingArena)
                    {
                        FinishDragAndRebindAnchor();
                    }

                    float dist = Vector2.Distance(touch0, touch1);
                    Vector2 diff = touch1 - touch0;
                    float angle = Mathf.Atan2(diff.y, diff.x) * Mathf.Rad2Deg;

                    if (!wasTwoFingerGesture)
                    {
                        wasTwoFingerGesture = true;
                        prevPinchDistance = Mathf.Max(10f, dist);
                        prevTwistAngle = angle;
                    }
                    else
                    {
                        if (dist > 10f && prevPinchDistance > 10f)
                        {
                            float ratio = dist / prevPinchDistance;
                            SetScaleMultiplier(UserScaleMultiplier * ratio);
                            prevPinchDistance = dist;
                        }

                        float deltaAngle = Mathf.DeltaAngle(prevTwistAngle, angle);
                        if (Mathf.Abs(deltaAngle) > 0.05f)
                        {
                            RotateArena(-deltaAngle);
                            prevTwistAngle = angle;
                        }
                    }
                    return;
                }

                wasTwoFingerGesture = false;

                if (touchCount == 1 && Mode == ARTrackingMode.ARCore)
                {
                    DragArenaToScreenPoint(touch0);
                    return;
                }
            }
            else if (Mouse.current != null && Mouse.current.leftButton.isPressed && !IsPointerOverUi(-1) && Mode == ARTrackingMode.ARCore)
            {
                DragArenaToScreenPoint(Mouse.current.position.ReadValue());
                return;
            }

            if (isDraggingArena)
            {
                FinishDragAndRebindAnchor();
            }
        }

        private void DragArenaToScreenPoint(Vector2 screenPoint)
        {
            if (xrOrigin == null || xrOrigin.TrackablesParent == null || arCamera == null) return;

            Transform tp = xrOrigin.TrackablesParent;
            if (!isDraggingArena)
            {
                isDraggingArena = true;
                ClearActiveAnchor();
            }

            ARPlane hitPlane = null;
            Vector3 newSessionPos = lastARCoreSessionPose.position;
            bool gotTarget = false;

            if (raycastManager != null)
            {
                raycastHits.Clear();
                if (raycastManager.Raycast(screenPoint, raycastHits, TrackableType.PlaneWithinPolygon | TrackableType.PlaneWithinBounds))
                {
                    // Chọn mặt phẳng ngang cao nhất (gần mặt bàn hiện tại nhất) trúng ngón tay kéo
                    float bestSessionY = float.NegativeInfinity;
                    for (int i = 0; i < raycastHits.Count; i++)
                    {
                        ARPlane p = raycastHits[i].trackable as ARPlane;
                        if (!IsUsableHorizontalPlane(p)) continue;

                        Vector3 candidateSession = tp.InverseTransformPoint(raycastHits[i].pose.position);
                        if (!gotTarget || candidateSession.y > bestSessionY)
                        {
                            bestSessionY = candidateSession.y;
                            newSessionPos = candidateSession;
                            hitPlane = p;
                            gotTarget = true;
                        }
                    }
                }
            }

            // Dự phòng trượt mượt trên cùng mặt phẳng ngang hiện tại khi kéo ra sát mép polygon
            if (!gotTarget)
            {
                Ray worldRay = arCamera.ScreenPointToRay(screenPoint);
                Vector3 sessionOrigin = tp.InverseTransformPoint(worldRay.origin);
                Vector3 sessionDir = tp.InverseTransformDirection(worldRay.direction).normalized;
                Ray sessionRay = new Ray(sessionOrigin, sessionDir);
                Plane horizontalSessionPlane = new Plane(Vector3.up, lastARCoreSessionPose.position);
                if (horizontalSessionPlane.Raycast(sessionRay, out float enter) && enter > 0.08f && enter < 6f)
                {
                    newSessionPos = sessionRay.GetPoint(enter);
                    gotTarget = true;
                }
            }

            if (gotTarget)
            {
                lastDragHitPlane = hitPlane;
                lastARCoreSessionPose = new Pose(newSessionPos, lastARCoreSessionPose.rotation);
                ApplyOriginTransform(lastARCoreSessionPose);
            }
        }

        private void FinishDragAndRebindAnchor()
        {
            isDraggingArena = false;
            RebindAnchorAtSessionPose(lastARCoreSessionPose, lastDragHitPlane);
            lastDragHitPlane = null;
        }

        private void RebindAnchorAtSessionPose(Pose sessionPose, ARPlane preferredPlane)
        {
            if (xrOrigin == null || xrOrigin.TrackablesParent == null) return;
            Transform tp = xrOrigin.TrackablesParent;
            Pose worldPose = new Pose(
                tp.TransformPoint(sessionPose.position),
                tp.rotation * sessionPose.rotation);
            lastARCoreSessionPose = TryAttachAnchorToPlane(preferredPlane, worldPose);
            ApplyOriginTransform(lastARCoreSessionPose);
        }

        private void PollDetectedPlanes()
        {
            if (planeManager == null || Time.unscaledTime < nextPlanePollTime) return;
            nextPlanePollTime = Time.unscaledTime + 0.25f;

            int count = 0;
            bool shouldShowPlanes = !IsPlaced || IsManipulationMode;
            foreach (ARPlane plane in planeManager.trackables)
            {
                if (plane != null)
                {
                    SetSinglePlaneVisible(plane, shouldShowPlanes);
                }

                if (!IsUsableHorizontalPlane(plane)) continue;
                count++;
            }

            DetectedPlaneCount = count;
            if (count == 0 && !IsPlaced)
            {
                StatusSummary = "Hãy hướng camera quét chậm mặt bàn phẳng đủ ánh sáng để hiện vòng ngắm.";
            }
        }

        private void UpdateReticleTarget()
        {
            if (arCamera == null)
            {
                HasValidReticleTarget = false;
                return;
            }

            Vector2 screenCenter = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
            if (TrySelectBestTargetForScreenPoint(screenCenter, allowOffRayElevatedSnap: true, out Pose targetPose, out ARPlane targetPlane, out Vector2 targetSize, out TabletopSurfaceLevel level))
            {
                HasValidReticleTarget = true;
                CurrentReticlePose = targetPose;
                currentReticlePlane = targetPlane;
                CurrentReticlePlaneSize = targetSize;
                CurrentReticleSurfaceLevel = level;

                float dist = Vector3.Distance(arCamera.transform.position, targetPose.position);
                StatusSummary = ARTabletopMath.FormatReticleAimStatus(level, targetSize, dist);
            }
            else
            {
                HasValidReticleTarget = false;
                currentReticlePlane = null;
            }
        }

        private bool TrySelectBestTargetForScreenPoint(
            Vector2 screenPoint,
            bool allowOffRayElevatedSnap,
            out Pose chosenPose,
            out ARPlane chosenPlane,
            out Vector2 chosenPlaneSize,
            out TabletopSurfaceLevel chosenLevel)
        {
            chosenPose = Pose.identity;
            chosenPlane = null;
            chosenPlaneSize = new Vector2(0.65f, 0.65f);
            chosenLevel = TabletopSurfaceLevel.SingleOrTabletop;

            if (arCamera == null) return false;

            candidateBuffer.Clear();
            candidatePlanes.Clear();

            Vector2 aimViewport = new Vector2(
                Screen.width > 0 ? screenPoint.x / Screen.width : 0.5f,
                Screen.height > 0 ? screenPoint.y / Screen.height : 0.5f);

            // Chuyển tọa độ sang không gian mét thực 1:1 của TrackablesParent để công thức độ cao luôn chuẩn dù XROrigin scale bao nhiêu
            Transform tp = xrOrigin != null && xrOrigin.TrackablesParent != null ? xrOrigin.TrackablesParent : null;
            Vector3 camSessionPos = tp != null ? tp.InverseTransformPoint(arCamera.transform.position) : arCamera.transform.position;

            if (raycastManager != null)
            {
                raycastHits.Clear();
                if (raycastManager.Raycast(screenPoint, raycastHits, TrackableType.PlaneWithinPolygon | TrackableType.PlaneWithinBounds))
                {
                    for (int i = 0; i < raycastHits.Count; i++)
                    {
                        ARRaycastHit hit = raycastHits[i];
                        ARPlane plane = hit.trackable as ARPlane;
                        if (!IsUsableHorizontalPlane(plane)) continue;

                        bool inPolygon = (hit.hitType & TrackableType.PlaneWithinPolygon) != 0;
                        Vector3 hitSessionPos = tp != null ? tp.InverseTransformPoint(hit.pose.position) : hit.pose.position;
                        int id = candidatePlanes.Count;
                        candidatePlanes.Add(plane);
                        candidateBuffer.Add(new TabletopPlaneCandidate(
                            id: id,
                            targetPosition: hitSessionPos,
                            rotation: ComputeTableAlignedRotation(plane),
                            planeSize: ARTabletopMath.SanitizePlaneSize(plane.size),
                            viewportDistanceFromCenter: inPolygon ? 0f : 0.04f,
                            isDirectRayHit: inPolygon));
                    }
                }
            }

            if (planeManager != null)
            {
                Ray aimRay = arCamera.ScreenPointToRay(screenPoint);
                float maxSnapDist = allowOffRayElevatedSnap ? ARTabletopMath.MaxOffCenterAutoSnapViewportDist : 0.14f;

                foreach (ARPlane plane in planeManager.trackables)
                {
                    if (!IsUsableHorizontalPlane(plane)) continue;
                    if (ContainsPlane(candidatePlanes, plane)) continue;

                    Vector3 worldPointOnPlane = ComputeClampedRayPlanePoint(aimRay, plane);
                    Vector3 vp = arCamera.WorldToViewportPoint(worldPointOnPlane);
                    if (vp.z <= 0.08f) continue;

                    float vpDist = Vector2.Distance(new Vector2(vp.x, vp.y), aimViewport);
                    if (vpDist > maxSnapDist) continue;

                    Vector3 sessionPoint = tp != null ? tp.InverseTransformPoint(worldPointOnPlane) : worldPointOnPlane;
                    int id = candidatePlanes.Count;
                    candidatePlanes.Add(plane);
                    candidateBuffer.Add(new TabletopPlaneCandidate(
                        id: id,
                        targetPosition: sessionPoint,
                        rotation: ComputeTableAlignedRotation(plane),
                        planeSize: ARTabletopMath.SanitizePlaneSize(plane.size),
                        viewportDistanceFromCenter: vpDist,
                        isDirectRayHit: false));
                }
            }

            if (!ARTabletopMath.SelectBestTabletopCandidate(
                    camSessionPos,
                    candidateBuffer,
                    out TabletopPlaneCandidate best,
                    out TabletopSurfaceLevel level))
            {
                return false;
            }

            Vector3 worldTargetPos = tp != null ? tp.TransformPoint(best.TargetPosition) : best.TargetPosition;
            chosenPose = new Pose(worldTargetPos, best.Rotation);
            chosenPlane = best.Id >= 0 && best.Id < candidatePlanes.Count ? candidatePlanes[best.Id] : null;
            chosenPlaneSize = best.PlaneSize;
            chosenLevel = level;
            return true;
        }

        private static bool IsUsableHorizontalPlane(ARPlane plane)
        {
            if (plane == null || plane.trackingState == TrackingState.None) return false;
            return plane.alignment == PlaneAlignment.HorizontalUp;
        }

        private static bool ContainsPlane(List<ARPlane> list, ARPlane target)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i] == target) return true;
            }
            return false;
        }

        private Quaternion ComputeTableAlignedRotation(ARPlane plane)
        {
            Vector3 up = plane != null && Vector3.Dot(plane.transform.up, Vector3.up) > 0.5f
                ? plane.transform.up
                : Vector3.up;

            // Chỉ lấy hướng ngang tại đúng khoảnh khắc đặt ban đầu để mặt trước sàn đấu quay về người chơi; sau khi đặt KHÔNG cập nhật theo camera nữa.
            Vector3 forward = arCamera != null
                ? Vector3.ProjectOnPlane(arCamera.transform.forward, up)
                : Vector3.forward;

            if (forward.sqrMagnitude < 0.001f && arCamera != null)
            {
                forward = Vector3.ProjectOnPlane(arCamera.transform.up, up);
            }
            if (forward.sqrMagnitude < 0.001f)
            {
                forward = Vector3.forward;
            }

            return Quaternion.LookRotation(forward.normalized, up);
        }

        private static Vector3 ComputeClampedRayPlanePoint(Ray ray, ARPlane plane)
        {
            if (plane == null) return ray.GetPoint(0.75f);

            Plane mathPlane = new Plane(plane.transform.up, plane.center);
            Vector3 worldHit = mathPlane.Raycast(ray, out float enter) && enter > 0.08f && enter < 8f
                ? ray.GetPoint(enter)
                : plane.center;

            Vector3 local = plane.transform.InverseTransformPoint(worldHit);
            Vector2 c = plane.centerInPlaneSpace;
            Vector2 ext = plane.extents;
            float marginX = Mathf.Max(0.02f, ext.x * 0.92f);
            float marginZ = Mathf.Max(0.02f, ext.y * 0.92f);

            local.x = Mathf.Clamp(local.x, c.x - marginX, c.x + marginX);
            local.y = 0f;
            local.z = Mathf.Clamp(local.z, c.y - marginZ, c.y + marginZ);
            return plane.transform.TransformPoint(local);
        }

        private void HandlePlacementTap()
        {
            if (IsPlaced) return;
            if (!TryGetTapDown(out Vector2 screenPos, out int pointerId)) return;
            if (IsPointerOverUi(pointerId)) return;

            if (Mode == ARTrackingMode.ARCore)
            {
                TryPlaceWithRaycast(screenPos);
            }
            else if (Mode == ARTrackingMode.CameraGyroFallback)
            {
                PlaceAtBestSurfaceOrCenter();
            }
        }

        private bool TryPlaceWithRaycast(Vector2 screenPos)
        {
            if (!TrySelectBestTargetForScreenPoint(
                    screenPos,
                    allowOffRayElevatedSnap: false,
                    out Pose targetPose,
                    out ARPlane targetPlane,
                    out Vector2 planeSize,
                    out _))
            {
                return false;
            }

            userYawOffsetDegrees = 0f;
            Pose sessionPose = TryAttachAnchorToPlane(targetPlane, targetPose);
            FinalizePlacement(sessionPose, planeSize);
            return true;
        }

        public bool PlaceAtBestSurfaceOrCenter()
        {
            if (Mode == ARTrackingMode.ARCore)
            {
                UpdateReticleTarget();
                if (HasValidReticleTarget)
                {
                    userYawOffsetDegrees = 0f;
                    Pose sessionPose = TryAttachAnchorToPlane(currentReticlePlane, CurrentReticlePose);
                    FinalizePlacement(sessionPose, CurrentReticlePlaneSize);
                    return true;
                }

                StatusSummary = "Chưa có mặt phẳng trong vòng ngắm. Hãy hướng camera vào mặt bàn sáng hơn.";
                return false;
            }

            fallbackOriginPose = new Pose(new Vector3(0f, -0.35f, fallbackDistance), Quaternion.identity);
            FinalizePlacement(fallbackOriginPose, LargestPlaneSize);
            return true;
        }

        private Pose TryAttachAnchorToPlane(ARPlane plane, Pose worldPose)
        {
            ClearActiveAnchor();
            EnforceZeroCameraYOffset();

            if (anchorManager != null && plane != null && plane.trackingState == TrackingState.Tracking)
            {
                activeAnchor = anchorManager.AttachAnchor(plane, worldPose);
            }

            // Nếu không gắn vào plane được (hoặc vừa kéo sang vị trí tự do trên bàn), tạo trực tiếp ARAnchor 6DoF trong không gian thực của ARKit/ARCore
            if (activeAnchor == null && xrOrigin != null && xrOrigin.TrackablesParent != null)
            {
                Transform tp = xrOrigin.TrackablesParent;
                Pose sessionPose = GetSessionPoseFromWorld(worldPose);
                var anchorGo = new GameObject("AR_TabletopWorldAnchor");
                anchorGo.transform.SetParent(tp, false);
                anchorGo.transform.SetLocalPositionAndRotation(sessionPose.position, sessionPose.rotation);
                activeAnchor = anchorGo.AddComponent<ARAnchor>();
            }

            ARSessionState sessionState = ARSession.state;
            if (activeAnchor != null)
            {
                Debug.Log($"[ARTabletopAnchorRig] Neo AR 6DoF thành công | Session={sessionState} | id={activeAnchor.trackableId} | localPos={activeAnchor.transform.localPosition}", this);
                return new Pose(activeAnchor.transform.localPosition, activeAnchor.transform.localRotation);
            }

            Debug.LogWarning($"[ARTabletopAnchorRig] Không tạo được ARAnchor | Session={sessionState}", this);
            return GetSessionPoseFromWorld(worldPose);
        }

        private void ClearActiveAnchor()
        {
            if (activeAnchor != null)
            {
                Destroy(activeAnchor.gameObject);
                activeAnchor = null;
            }
        }

        private Pose GetCurrentActivePose()
        {
            if (Mode == ARTrackingMode.ARCore)
            {
                return activeAnchor != null && activeAnchor.trackingState != TrackingState.None
                    ? new Pose(activeAnchor.transform.localPosition, activeAnchor.transform.localRotation)
                    : lastARCoreSessionPose;
            }
            return fallbackOriginPose;
        }

        private Pose GetSessionPoseFromWorld(Pose worldPose)
        {
            if (xrOrigin == null || xrOrigin.TrackablesParent == null) return worldPose;
            Transform tp = xrOrigin.TrackablesParent;
            return new Pose(
                tp.InverseTransformPoint(worldPose.position),
                Quaternion.Inverse(tp.rotation) * worldPose.rotation);
        }

        private void FinalizePlacement(Pose sessionPose, Vector2 planeSize)
        {
            Vector2 cleanSize = ARTabletopMath.SanitizePlaneSize(planeSize);
            if (Mode == ARTrackingMode.ARCore) lastARCoreSessionPose = sessionPose;
            LargestPlaneSize = cleanSize;
            IsPlaced = true;
            isTrackingInterrupted = false;
            SetManipulationMode(false);
            SetPlanesVisible(false);
            SetReticleVisible(false);
            ApplyScaleAndPose(sessionPose);

            ARArenaTier tier = ARTabletopMath.SelectArenaTier(cleanSize);
            StatusSummary = ARTabletopMath.FormatPlacementStatus(Mode == ARTrackingMode.ARCore, HasActiveAnchor, cleanSize, CurrentOriginScale);

            OnArenaPlaced?.Invoke(cleanSize, tier);
        }

        public void SetArenaWorldDiameter(float diameter)
        {
            activeArenaDiameter = Mathf.Max(8f, diameter);
            if (IsPlaced)
            {
                ApplyScaleAndPose(GetCurrentActivePose());
            }
        }

        public void AdjustScale(float delta) => SetScaleMultiplier(UserScaleMultiplier + delta);

        public void SetScaleMultiplier(float multiplier)
        {
            UserScaleMultiplier = Mathf.Clamp(multiplier, ARTabletopMath.MinUserScaleMultiplier, ARTabletopMath.MaxUserScaleMultiplier);
            if (!IsPlaced)
            {
                UpdateReticleVisual();
                return;
            }

            ApplyScaleAndPose(GetCurrentActivePose());
        }

        public void Reanchor()
        {
            SetManipulationMode(false);
            IsPlaced = false;
            isDraggingArena = false;
            isTrackingInterrupted = false;
            userYawOffsetDegrees = 0f;
            ClearActiveAnchor();
            lastARCoreSessionPose = Pose.identity;
            HasValidReticleTarget = false;

            if (xrOrigin != null)
            {
                EnforceZeroCameraYOffset();
                xrOrigin.transform.localScale = Vector3.one;
                xrOrigin.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            }

            if (Mode == ARTrackingMode.ARCore)
            {
                SetPlanesVisible(true);
                StatusSummary = "Hướng vòng tròn ngắm lên mặt bàn rồi chạm hoặc bấm Đặt.";
            }
            else
            {
                StatusSummary = "Bấm Đặt đấu trường để căn lại vị trí trên màn hình.";
            }
            OnReanchorRequested?.Invoke();
        }

        private void EnsureReticleVisual()
        {
            if (reticleRoot != null) return;

            Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Sprites/Default");
            reticleOuterMat = new Material(unlit);
            reticleInnerMat = new Material(unlit);

            reticleRoot = new GameObject("AR_PlacementReticle");
            reticleOuterMat.color = new Color(0.96f, 0.78f, 0.36f, 0.9f);
            reticleInnerMat.color = new Color(0.18f, 0.94f, 0.86f, 0.95f);

            outerFootprintRing = CreateRingRenderer("OuterArenaFootprint", reticleRoot.transform, OuterRingSegments, 0.007f, reticleOuterMat, true);
            innerAimRing = CreateRingRenderer("InnerAimRing", reticleRoot.transform, InnerRingSegments, 0.0055f, reticleInnerMat, true);

            for (int i = 0; i < 4; i++)
            {
                crosshairTicks[i] = CreateRingRenderer($"CrosshairTick_{i}", reticleRoot.transform, 2, 0.005f, reticleInnerMat, false);
            }

            var dotGo = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            dotGo.name = "CenterDot";
            var col = dotGo.GetComponent<Collider>();
            if (col != null) Destroy(col);
            dotGo.transform.SetParent(reticleRoot.transform, false);
            dotGo.transform.localPosition = new Vector3(0f, 0.006f, 0f);
            dotGo.transform.localScale = new Vector3(0.022f, 0.001f, 0.022f);

            centerDotRenderer = dotGo.GetComponent<MeshRenderer>();
            centerDotRenderer.sharedMaterial = reticleInnerMat;
            centerDotRenderer.shadowCastingMode = ShadowCastingMode.Off;
            centerDotRenderer.receiveShadows = false;

            reticleRoot.SetActive(false);
        }

        private static LineRenderer CreateRingRenderer(string name, Transform parent, int positionCount, float width, Material mat, bool loop)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = false;
            lr.loop = loop;
            lr.positionCount = positionCount;
            lr.widthMultiplier = width;
            lr.sharedMaterial = mat;
            lr.shadowCastingMode = ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.numCapVertices = 2;
            lr.numCornerVertices = 2;
            return lr;
        }

        private void UpdateReticleVisual()
        {
            if (IsPlaced || Mode != ARTrackingMode.ARCore || !HasValidReticleTarget)
            {
                SetReticleVisible(false);
                return;
            }

            EnsureReticleVisual();
            if (reticleRoot == null) return;

            SetReticleVisible(true);
            Quaternion previewRot = CurrentReticlePose.rotation * Quaternion.Euler(0f, userYawOffsetDegrees, 0f);
            reticleRoot.transform.SetPositionAndRotation(CurrentReticlePose.position, previewRot);

            float previewDiameter = ARTabletopMath.ComputePreviewDiameterMeters(activeArenaDiameter, CurrentReticlePlaneSize, UserScaleMultiplier);
            float outerRadius = Mathf.Max(0.14f, previewDiameter * 0.5f);
            float pulse = 1f + 0.07f * Mathf.Sin(Time.unscaledTime * 4.5f);
            float innerRadius = Mathf.Min(outerRadius * 0.48f, 0.07f) * pulse;

            WriteCirclePoints(outerFootprintRing, OuterRingSegments, outerRadius, 0.004f);
            WriteCirclePoints(innerAimRing, InnerRingSegments, innerRadius, 0.006f);

            float tickStart = innerRadius + 0.012f;
            float tickEnd = Mathf.Min(outerRadius - 0.01f, innerRadius + 0.048f);
            Vector3[] dirs = { Vector3.forward, Vector3.back, Vector3.right, Vector3.left };
            for (int i = 0; i < 4; i++)
            {
                if (crosshairTicks[i] == null) continue;
                crosshairTicks[i].SetPosition(0, dirs[i] * tickStart + Vector3.up * 0.006f);
                crosshairTicks[i].SetPosition(1, dirs[i] * Mathf.Max(tickStart + 0.01f, tickEnd) + Vector3.up * 0.006f);
            }

            ApplyReticleColors(CurrentReticleSurfaceLevel);
        }

        private static void WriteCirclePoints(LineRenderer lr, int segments, float radius, float yOffset)
        {
            if (lr == null || segments <= 2) return;
            if (lr.positionCount != segments) lr.positionCount = segments;

            float step = (Mathf.PI * 2f) / segments;
            for (int i = 0; i < segments; i++)
            {
                float angle = i * step;
                lr.SetPosition(i, new Vector3(Mathf.Cos(angle) * radius, yOffset, Mathf.Sin(angle) * radius));
            }
        }

        private void ApplyReticleColors(TabletopSurfaceLevel level)
        {
            Color innerColor;
            Color outerColor;

            if (level == TabletopSurfaceLevel.LowFloor)
            {
                innerColor = new Color(1.00f, 0.45f, 0.14f, 0.96f);
                outerColor = new Color(0.95f, 0.36f, 0.12f, 0.88f);
            }
            else if (level == TabletopSurfaceLevel.ElevatedTabletop)
            {
                innerColor = new Color(0.16f, 0.96f, 0.84f, 0.96f);
                outerColor = new Color(0.96f, 0.80f, 0.34f, 0.90f);
            }
            else
            {
                innerColor = new Color(0.24f, 0.88f, 0.94f, 0.94f);
                outerColor = new Color(0.90f, 0.76f, 0.42f, 0.85f);
            }

            SetMaterialColor(reticleInnerMat, innerColor);
            SetMaterialColor(reticleOuterMat, outerColor);
        }

        private static void SetMaterialColor(Material mat, Color color)
        {
            if (mat == null) return;
            mat.color = color;
            if (mat.HasProperty("_BaseColor"))
            {
                mat.SetColor("_BaseColor", color);
            }
        }

        private void SetReticleVisible(bool visible)
        {
            if (reticleRoot != null && reticleRoot.activeSelf != visible)
            {
                reticleRoot.SetActive(visible);
            }
        }

        private void ApplyScaleAndPose(Pose sessionPose)
        {
            CurrentOriginScale = ARTabletopMath.ComputeOriginScale(activeArenaDiameter, LargestPlaneSize, UserScaleMultiplier);
            if (Mode == ARTrackingMode.ARCore)
            {
                ApplyOriginTransform(sessionPose);
            }
            else
            {
                ApplyFallbackRigPose();
            }
        }

        private void ApplyOriginTransform(Pose sessionAnchorPose)
        {
            if (xrOrigin == null) return;
            Vector3 pivot = arenaOrigin != null ? arenaOrigin.position : Vector3.zero;
            Transform tp = xrOrigin.TrackablesParent;
            Vector3 tpLocalPos = tp != null ? tp.localPosition : Vector3.zero;
            Quaternion tpLocalRot = tp != null ? tp.localRotation : Quaternion.identity;

            Pose originPose = ARTabletopMath.ComputeAlignedOriginPoseFromTrackables(
                tpLocalPos,
                tpLocalRot,
                sessionAnchorPose.position,
                sessionAnchorPose.rotation,
                pivot,
                CurrentOriginScale,
                userYawOffsetDegrees);

            xrOrigin.transform.localScale = Vector3.one * CurrentOriginScale;
            xrOrigin.transform.SetPositionAndRotation(originPose.position, originPose.rotation);
        }

        private void ApplyFallbackRigPose()
        {
            if (xrOrigin == null || arCamera == null) return;
            xrOrigin.transform.localScale = Vector3.one;
            xrOrigin.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            if (xrOrigin.CameraFloorOffsetObject != null)
            {
                xrOrigin.CameraFloorOffsetObject.transform.localPosition = Vector3.zero;
                xrOrigin.CameraFloorOffsetObject.transform.localRotation = Quaternion.identity;
            }

            Vector3 pivot = arenaOrigin != null ? arenaOrigin.position : Vector3.zero;
            float orbitDist = fallbackDistance * CurrentOriginScale * 0.65f;
            Quaternion orbitRot = Quaternion.Euler(fallbackPitch, fallbackYaw + userYawOffsetDegrees, 0f);
            Vector3 camPos = pivot - (orbitRot * Vector3.forward) * orbitDist;
            arCamera.transform.SetPositionAndRotation(camPos, orbitRot);
        }

        private void UpdateFallbackCameraOrbit()
        {
            if (!IsPlaced) return;

            if (gyroEnabled && AttitudeSensor.current != null)
            {
                Quaternion raw = AttitudeSensor.current.attitude.ReadValue();
                Quaternion unityAttitude = new Quaternion(raw.x, raw.y, -raw.z, -raw.w);
                Quaternion worldAligned = Quaternion.Euler(90f, 0f, 0f) * unityAttitude;
                if (!hasGyroBaseline)
                {
                    gyroCalibrationInverse = Quaternion.Inverse(worldAligned);
                    hasGyroBaseline = true;
                }
                Quaternion delta = gyroCalibrationInverse * worldAligned;
                Vector3 euler = delta.eulerAngles;
                fallbackYaw = Mathf.DeltaAngle(0f, euler.y);
                fallbackPitch = Mathf.Clamp(52f + Mathf.DeltaAngle(0f, euler.x) * 0.6f, 25f, 82f);
            }
            else if (Mouse.current != null && Mouse.current.rightButton.isPressed)
            {
                Vector2 delta = Mouse.current.delta.ReadValue();
                fallbackYaw += delta.x * 0.25f;
                fallbackPitch = Mathf.Clamp(fallbackPitch - delta.y * 0.2f, 25f, 85f);
            }
        }

        private void SetPlanesVisible(bool visible)
        {
            if (planeManager == null) return;
            foreach (ARPlane plane in planeManager.trackables)
            {
                SetSinglePlaneVisible(plane, visible);
            }
        }

        private static void SetSinglePlaneVisible(ARPlane plane, bool visible)
        {
            if (plane == null) return;
            if (plane.TryGetComponent<MeshRenderer>(out var mr))
            {
                mr.enabled = visible;
            }
            if (plane.TryGetComponent<ARPlaneMeshVisualizer>(out var vis))
            {
                vis.enabled = visible;
            }
        }

        private void HandleCameraFrameReceived(ARCameraFrameEventArgs args)
        {
            if (directionalLight == null) return;
            if (args.lightEstimation.averageBrightness.HasValue)
            {
                float b = args.lightEstimation.averageBrightness.Value;
                directionalLight.intensity = baseLightIntensity * Mathf.Clamp(0.65f + b * 0.9f, 0.65f, 1.35f);
            }
            if (args.lightEstimation.colorCorrection.HasValue)
            {
                directionalLight.color = Color.Lerp(Color.white, args.lightEstimation.colorCorrection.Value, 0.35f);
            }
        }

        private static bool TryGetTapDown(out Vector2 position, out int pointerId)
        {
            if (Touchscreen.current != null)
            {
                TouchControl primary = Touchscreen.current.primaryTouch;
                if (primary.press.wasPressedThisFrame)
                {
                    position = primary.position.ReadValue();
                    pointerId = primary.touchId.ReadValue();
                    return true;
                }
            }

            if (Mouse.current != null && Mouse.current.leftButton.wasPressedThisFrame)
            {
                position = Mouse.current.position.ReadValue();
                pointerId = -1;
                return true;
            }

            position = default;
            pointerId = -1;
            return false;
        }

        private static bool IsPointerOverUi(int pointerId)
        {
            if (EventSystem.current == null) return false;
            return pointerId >= 0
                ? EventSystem.current.IsPointerOverGameObject(pointerId)
                : EventSystem.current.IsPointerOverGameObject();
        }
    }
}
