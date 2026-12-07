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
    /// Điều phối AR Foundation + ARCore trên Android (bắt buộc mức Optional cho Redmi Note 14 Pro+),
    /// tự động chuyển sang Camera Passthrough + AttitudeSensor Gyro nếu máy không hỗ trợ ARCore.
    /// Giữ thế giới chiến đấu ở tỉ lệ 1x tại (0,0,0) và phóng đại XROrigin để giữ nguyên NavMesh và hitbox.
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

        private readonly List<ARRaycastHit> raycastHits = new List<ARRaycastHit>();
        private ARAnchor activeAnchor;
        private Pose lastARCoreSessionPose = Pose.identity;
        private Pose fallbackOriginPose = Pose.identity;
        private float activeArenaDiameter = 28f;
        private float nextPlanePollTime;
        private float baseLightIntensity = 1.1f;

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
        public bool HasActiveAnchor => activeAnchor != null;
        public Vector2 LargestPlaneSize { get; private set; } = new Vector2(0.85f, 0.85f);
        public int DetectedPlaneCount { get; private set; }
        public float UserScaleMultiplier { get; private set; } = 1f;
        public float CurrentOriginScale { get; private set; } = 28f;
        public string StatusSummary { get; private set; } = "Đang khởi tạo AR...";
        public bool CameraPermissionGranted { get; private set; } = true;

        public event Action<Vector2, ARArenaTier> OnArenaPlaced;
        public event Action OnReanchorRequested;

        private void Awake()
        {
            if (directionalLight != null) baseLightIntensity = directionalLight.intensity;
            if (arCamera != null)
            {
                arCamera.nearClipPlane = 0.02f;
                arCamera.farClipPlane = 80f;
            }
            activeArenaDiameter = defaultArenaDiameter;
        }

        private void OnEnable()
        {
            if (cameraManager != null)
            {
                cameraManager.frameReceived += HandleCameraFrameReceived;
            }
        }

        private void OnDisable()
        {
            if (cameraManager != null)
            {
                cameraManager.frameReceived -= HandleCameraFrameReceived;
            }
            StopWebCam();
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
            // Editor có thể chạy XR Simulation nếu subsystem sẵn sàng; nếu không thì tự chuyển fallback sau vài frame.
            if (arSession == null || !arSession.enabled)
            {
                ActivateCameraGyroFallback("Editor Preview (Camera/Gyro Fallback).");
                yield break;
            }
#endif

            StatusSummary = "Đang kiểm tra ARCore...";
            if (arSession != null)
            {
                yield return ARSession.CheckAvailability();
                if (ARSession.state == ARSessionState.NeedsInstall)
                {
                    StatusSummary = "Đang yêu cầu Google Play Services for AR...";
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
                        StatusSummary = "Hãy di chuyển máy quét mặt bàn phẳng, sau đó chạm để đặt đấu trường.";
                        SetPlanesVisible(true);
                        yield break;
                    }
                    yield return null;
                }
            }

            ActivateCameraGyroFallback("ARCore chưa hỗ trợ trên thiết bị này — tự động bật Camera + Gyro.");
        }

        public void ActivateCameraGyroFallback(string reason)
        {
            Mode = ARTrackingMode.CameraGyroFallback;
            StatusSummary = reason;
            LargestPlaneSize = new Vector2(0.9f, 0.9f);
            DetectedPlaneCount = 1;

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
                PollDetectedPlanes();
                HandlePlacementTap();
            }
            else if (Mode == ARTrackingMode.CameraGyroFallback)
            {
                UpdateBackgroundQuadGeometry();
                UpdateFallbackCameraOrbit();
                HandlePlacementTap();
            }
        }

        private void LateUpdate()
        {
            if (!IsPlaced || xrOrigin == null || arenaOrigin == null) return;

            if (Mode == ARTrackingMode.ARCore && activeAnchor != null)
            {
                // Anchor là con của TrackablesParent: localPosition/localRotation giữ tọa độ mét thực của ARCore.
                Pose anchorSessionPose = new Pose(activeAnchor.transform.localPosition, activeAnchor.transform.localRotation);
                ApplyOriginTransform(anchorSessionPose);
            }
            else if (Mode == ARTrackingMode.CameraGyroFallback)
            {
                ApplyFallbackRigPose();
            }
        }

        private void PollDetectedPlanes()
        {
            if (planeManager == null || Time.unscaledTime < nextPlanePollTime) return;
            nextPlanePollTime = Time.unscaledTime + 0.25f;

            int count = 0;
            Vector2 best = LargestPlaneSize;
            float bestArea = IsPlaced ? best.x * best.y : 0f;

            foreach (ARPlane plane in planeManager.trackables)
            {
                if (plane == null || plane.trackingState == TrackingState.None) continue;
                if (plane.alignment != PlaneAlignment.HorizontalUp && plane.alignment != PlaneAlignment.HorizontalDown) continue;
                count++;
                float area = plane.size.x * plane.size.y;
                if (area > bestArea)
                {
                    bestArea = area;
                    best = plane.size;
                }
            }

            DetectedPlaneCount = count;
            if (count > 0)
            {
                LargestPlaneSize = best;
                if (!IsPlaced)
                {
                    StatusSummary = $"Đã quét {count} mặt phẳng ({best.x:0.00}m × {best.y:0.00}m). Chạm để đặt đấu trường.";
                }
            }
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
            if (raycastManager == null) return false;
            raycastHits.Clear();
            if (!raycastManager.Raycast(screenPos, raycastHits, TrackableType.PlaneWithinPolygon)) return false;

            ARRaycastHit hit = raycastHits[0];
            ARPlane hitPlane = hit.trackable as ARPlane;
            Vector2 planeSize = hitPlane != null ? hitPlane.size : LargestPlaneSize;
            if (planeSize.x < 0.2f || planeSize.y < 0.2f) planeSize = LargestPlaneSize;

            Pose sessionPose = hitPlane != null
                ? TryAttachAnchorToPlane(hitPlane, hit.pose)
                : LogAndConvertUnanchoredPose(hit.pose, "hitPlane == null");

            FinalizePlacement(sessionPose, planeSize);
            return true;
        }

        public bool PlaceAtBestSurfaceOrCenter()
        {
            if (Mode == ARTrackingMode.ARCore)
            {
                Vector2 center = new Vector2(Screen.width * 0.5f, Screen.height * 0.5f);
                if (TryPlaceWithRaycast(center)) return true;

                // Nếu chưa raycast trúng polygon, thử đặt tại mặt phẳng lớn nhất đã phát hiện
                if (planeManager != null)
                {
                    ARPlane bestPlane = null;
                    float bestArea = 0f;
                    foreach (ARPlane p in planeManager.trackables)
                    {
                        if (p == null) continue;
                        float area = p.size.x * p.size.y;
                        if (area > bestArea) { bestArea = area; bestPlane = p; }
                    }
                    if (bestPlane != null)
                    {
                        Pose worldPose = new Pose(bestPlane.center, bestPlane.transform.rotation);
                        Pose sessionPose = TryAttachAnchorToPlane(bestPlane, worldPose);
                        FinalizePlacement(sessionPose, bestPlane.size);
                        return true;
                    }
                }
                StatusSummary = "Chưa thấy mặt phẳng hợp lệ. Hãy lia camera chậm qua mặt bàn sáng hơn.";
                return false;
            }

            // Camera + Gyro Fallback: đặt ngay phía trước camera ở cự ly mặt bàn
            fallbackOriginPose = new Pose(new Vector3(0f, -0.35f, fallbackDistance), Quaternion.identity);
            FinalizePlacement(fallbackOriginPose, LargestPlaneSize);
            return true;
        }

        private Pose TryAttachAnchorToPlane(ARPlane plane, Pose worldPose)
        {
            ClearActiveAnchor();

            if (anchorManager != null && plane != null)
            {
                activeAnchor = anchorManager.AttachAnchor(plane, worldPose);
            }

            ARSessionState sessionState = ARSession.state;
            if (activeAnchor != null)
            {
                Debug.Log($"[ARTabletopAnchorRig] Đặt đấu trường thành công | Session={sessionState} | activeAnchor != null (id={activeAnchor.trackableId}, plane={plane.trackableId})", this);
                return new Pose(activeAnchor.transform.localPosition, activeAnchor.transform.localRotation);
            }

            Debug.LogWarning($"[ARTabletopAnchorRig] AttachAnchor trả về null | Session={sessionState} | activeAnchor == null (plane={(plane != null ? plane.trackableId.ToString() : "null")}, anchorManager={(anchorManager != null ? "ok" : "null")})", this);
            return GetSessionPoseFromWorld(worldPose);
        }

        private Pose LogAndConvertUnanchoredPose(Pose worldPose, string reason)
        {
            ClearActiveAnchor();
            Debug.LogWarning($"[ARTabletopAnchorRig] Không có ARPlane để neo ({reason}) | Session={ARSession.state} | activeAnchor == null", this);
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
                return activeAnchor != null
                    ? new Pose(activeAnchor.transform.localPosition, activeAnchor.transform.localRotation)
                    : lastARCoreSessionPose;
            }
            return fallbackOriginPose;
        }

        private Pose GetSessionPoseFromWorld(Pose worldPose)
        {
            if (xrOrigin == null || xrOrigin.TrackablesParent == null) return worldPose;
            Transform tp = xrOrigin.TrackablesParent;
            Vector3 localPos = tp.InverseTransformPoint(worldPose.position);
            Quaternion localRot = Quaternion.Inverse(tp.rotation) * worldPose.rotation;
            return new Pose(localPos, localRot);
        }

        private void FinalizePlacement(Pose sessionPose, Vector2 planeSize)
        {
            if (Mode == ARTrackingMode.ARCore) lastARCoreSessionPose = sessionPose;
            LargestPlaneSize = planeSize;
            IsPlaced = true;
            SetPlanesVisible(false);
            ApplyScaleAndPose(sessionPose);

            ARArenaTier tier = ARTabletopMath.SelectArenaTier(planeSize);
            StatusSummary = ARTabletopMath.FormatPlacementStatus(Mode == ARTrackingMode.ARCore, HasActiveAnchor, planeSize, CurrentOriginScale);

            OnArenaPlaced?.Invoke(planeSize, tier);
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
            if (!IsPlaced) return;

            ApplyScaleAndPose(GetCurrentActivePose());
        }

        public void Reanchor()
        {
            IsPlaced = false;
            ClearActiveAnchor();
            lastARCoreSessionPose = Pose.identity;
            if (Mode == ARTrackingMode.ARCore)
            {
                SetPlanesVisible(true);
                StatusSummary = "Chạm vào mặt bàn để đặt lại đấu trường.";
            }
            else
            {
                StatusSummary = "Bấm Đặt đấu trường để căn lại vị trí trên màn hình.";
            }
            OnReanchorRequested?.Invoke();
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
            Pose originPose = ARTabletopMath.ComputeAlignedOriginPose(sessionAnchorPose.position, sessionAnchorPose.rotation, pivot, CurrentOriginScale);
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
            Quaternion orbitRot = Quaternion.Euler(fallbackPitch, fallbackYaw, 0f);
            Vector3 camPos = pivot - (orbitRot * Vector3.forward) * orbitDist;
            arCamera.transform.SetPositionAndRotation(camPos, orbitRot);
        }

        private void UpdateFallbackCameraOrbit()
        {
            if (!IsPlaced) return;

            if (gyroEnabled && AttitudeSensor.current != null)
            {
                Quaternion raw = AttitudeSensor.current.attitude.ReadValue();
                // Quy đổi hệ tọa độ cảm biến sang không gian Unity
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
                if (plane != null) plane.gameObject.SetActive(visible);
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
