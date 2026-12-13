using System.IO;
using System.Linq;
using LightSouls.AR;
using LightSouls.Combat;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.XR.ARCore;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR.ARFoundation;

namespace LightSouls.AR.Tests
{
    public class ARTabletopTests
    {
        [Test]
        public void SelectArenaTierMapsPlaneSizesCorrectly()
        {
            Assert.AreEqual(ARArenaTier.Small, ARTabletopMath.SelectArenaTier(new Vector2(0.45f, 0.80f)));
            Assert.AreEqual(ARArenaTier.Medium, ARTabletopMath.SelectArenaTier(new Vector2(0.70f, 0.70f)));
            Assert.AreEqual(ARArenaTier.Large, ARTabletopMath.SelectArenaTier(new Vector2(1.10f, 0.95f)));
        }

        [Test]
        public void ComputeOriginScaleClampsAndScalesInverselyWithUserMultiplier()
        {
            float baseScale = ARTabletopMath.ComputeOriginScale(28f, new Vector2(0.8f, 0.8f), 1f);
            float zoomedIn = ARTabletopMath.ComputeOriginScale(28f, new Vector2(0.8f, 0.8f), 1.5f);
            float zoomedOut = ARTabletopMath.ComputeOriginScale(28f, new Vector2(0.8f, 0.8f), 0.7f);

            Assert.GreaterOrEqual(baseScale, ARTabletopMath.MinOriginScale);
            Assert.LessOrEqual(baseScale, ARTabletopMath.MaxOriginScale);
            Assert.Less(zoomedIn, baseScale, "Smaller XROrigin scale makes the tabletop arena appear larger.");
            Assert.Greater(zoomedOut, baseScale, "Larger XROrigin scale makes the tabletop arena appear smaller.");
        }

        [Test]
        public void ComputeAlignedOriginPosePlacesSessionAnchorAtWorldPivot()
        {
            Vector3 sessionAnchor = new Vector3(0.15f, -0.35f, 0.85f);
            Quaternion sessionRot = Quaternion.Euler(0f, 35f, 0f);
            Vector3 arenaPivot = Vector3.zero;
            float scale = 24f;

            Pose originPose = ARTabletopMath.ComputeAlignedOriginPose(sessionAnchor, sessionRot, arenaPivot, scale);
            Vector3 worldAnchor = originPose.position + originPose.rotation * (sessionAnchor * scale);

            Assert.Less(Vector3.Distance(worldAnchor, arenaPivot), 0.001f);
        }

        [Test]
        public void BothUrpRenderersIncludeARBackgroundRendererFeature()
        {
            var mobile = AssetDatabase.LoadAssetAtPath<UniversalRendererData>("Assets/Settings/Mobile_Renderer.asset");
            var pc = AssetDatabase.LoadAssetAtPath<UniversalRendererData>("Assets/Settings/PC_Renderer.asset");

            Assert.NotNull(mobile);
            Assert.NotNull(pc);
            Assert.IsTrue(mobile.rendererFeatures.Any(f => f is ARBackgroundRendererFeature), "Mobile_Renderer must include ARBackgroundRendererFeature.");
            Assert.IsTrue(pc.rendererFeatures.Any(f => f is ARBackgroundRendererFeature), "PC_Renderer must include ARBackgroundRendererFeature.");
        }

        [Test]
        public void ARArenaSceneIsForceTextAndRegisteredInBuildSettings()
        {
            const string scenePath = "Assets/Scenes/ARArena.unity";
            Assert.IsTrue(File.Exists(scenePath), "ARArena.unity must exist.");

            string firstLine = File.ReadLines(scenePath).FirstOrDefault() ?? string.Empty;
            Assert.IsTrue(firstLine.StartsWith("%YAML"), "ARArena.unity must use Force Text YAML serialization.");

            var enabledPaths = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            CollectionAssert.Contains(enabledPaths, "Assets/Scenes/MainMenu.unity");
            CollectionAssert.Contains(enabledPaths, "Assets/Scenes/Game.unity");
            CollectionAssert.Contains(enabledPaths, "Assets/Scenes/Lobby.unity");
            CollectionAssert.Contains(enabledPaths, scenePath);
        }

        [Test]
        public void PlayerMovementCameraRelativeDefaultsToFalse()
        {
            var go = new GameObject("PlayerMovementDefaultCheck");
            try
            {
                var movement = go.AddComponent<PlayerMovement>();
                Assert.IsFalse(movement.CameraRelativeMovement);
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void AndroidARCoreIsOptionalAndOpenGLES3IsPrimary()
        {
            Assert.NotNull(ARCoreSettings.currentSettings, "ARCoreSettings.currentSettings must be assigned.");
            Assert.AreEqual(ARCoreSettings.Requirement.Optional, ARCoreSettings.currentSettings.requirement,
                "ARCore must be Optional so uncertified Redmi Note 14 Pro+ SKUs can still install and run fallback.");

            Assert.IsFalse(PlayerSettings.GetUseDefaultGraphicsAPIs(BuildTarget.Android));
            var apis = PlayerSettings.GetGraphicsAPIs(BuildTarget.Android);
            Assert.IsNotEmpty(apis);
            Assert.AreEqual(GraphicsDeviceType.OpenGLES3, apis[0], "OpenGLES3 should be primary for reliable ARCore camera feed.");
        }

        [Test]
        public void FormatPlacementStatusRequiresActiveAnchorForARCoreAnchoredLabel()
        {
            string anchored = ARTabletopMath.FormatPlacementStatus(true, true, new Vector2(0.80f, 0.90f), 24f);
            string unanchored = ARTabletopMath.FormatPlacementStatus(true, false, new Vector2(0.80f, 0.90f), 24f);
            string fallback = ARTabletopMath.FormatPlacementStatus(false, false, new Vector2(0.80f, 0.90f), 24f);

            StringAssert.Contains("ARCore đã neo", anchored);
            StringAssert.DoesNotContain("ARCore đã neo", unanchored);
            StringAssert.Contains("ARCore chưa tạo được neo", unanchored);
            StringAssert.Contains("Camera + Gyro Fallback", fallback);
        }

        [Test]
        public void SelectBestTabletopCandidatePrefersElevatedBoxOverLargeFloorBelow()
        {
            Vector3 camPos = new Vector3(0f, 1.25f, 0f);
            // Mặt sàn nhà lớn (3.70m x 1.49m) bên dưới, dù tia tâm xuyên trúng trực tiếp
            var floorHit = new TabletopPlaneCandidate(
                id: 1,
                targetPosition: new Vector3(0f, 0.0f, 1.15f),
                rotation: Quaternion.identity,
                planeSize: new Vector2(3.70f, 1.49f),
                viewportDistanceFromCenter: 0.01f,
                isDirectRayHit: true);

            // Mặt hộp gỗ / bàn cao hơn (Y = 0.62m), gần camera hơn và gần tâm ngắm
            var tabletopBox = new TabletopPlaneCandidate(
                id: 2,
                targetPosition: new Vector3(0.03f, 0.62f, 0.58f),
                rotation: Quaternion.identity,
                planeSize: new Vector2(0.40f, 0.38f),
                viewportDistanceFromCenter: 0.07f,
                isDirectRayHit: false);

            bool ok = ARTabletopMath.SelectBestTabletopCandidate(
                camPos,
                new[] { floorHit, tabletopBox },
                out var chosen,
                out var level);

            Assert.IsTrue(ok);
            Assert.AreEqual(2, chosen.Id, "Elevated tabletop near camera & screen center must win over the large floor below.");
            Assert.AreEqual(TabletopSurfaceLevel.ElevatedTabletop, level);
        }

        [Test]
        public void SelectBestTabletopCandidateMarksLowFloorWhenTableIsOffScreen()
        {
            Vector3 camPos = new Vector3(0f, 1.30f, 0f);
            var floorHit = new TabletopPlaneCandidate(
                id: 10,
                targetPosition: new Vector3(0f, 0.0f, 1.20f),
                rotation: Quaternion.identity,
                planeSize: new Vector2(3.50f, 2.10f),
                viewportDistanceFromCenter: 0.02f,
                isDirectRayHit: true);

            // Mặt bàn nằm lệch hẳn ra rìa ngoài vùng tự bắt tâm (> MaxOffCenterAutoSnapViewportDist)
            var offscreenTable = new TabletopPlaneCandidate(
                id: 11,
                targetPosition: new Vector3(0.95f, 0.72f, 0.60f),
                rotation: Quaternion.identity,
                planeSize: new Vector2(0.55f, 0.50f),
                viewportDistanceFromCenter: 0.62f,
                isDirectRayHit: false);

            bool ok = ARTabletopMath.SelectBestTabletopCandidate(
                camPos,
                new[] { floorHit, offscreenTable },
                out var chosen,
                out var level);

            Assert.IsTrue(ok);
            Assert.AreEqual(10, chosen.Id, "When aiming far away from the table at the floor, reticle targets the floor with LowFloor warning.");
            Assert.AreEqual(TabletopSurfaceLevel.LowFloor, level);
        }

        [Test]
        public void SanitizePlaneSizeDoesNotInflateSmallBoxToRoomFloor()
        {
            Vector2 sanitized = ARTabletopMath.SanitizePlaneSize(new Vector2(0.18f, 0.22f));
            Assert.AreEqual(0.25f, sanitized.x, 0.001f);
            Assert.AreEqual(0.25f, sanitized.y, 0.001f);
        }

        [Test]
        public void ComputeAlignedOriginPoseFromTrackablesEliminatesARKitDeviceYOffsetAndPreservesPivotOnRotate()
        {
            // Giả lập iOS ARKit Device mode có TrackablesParent lệch (0, 1.1176, 0) + người chơi xoay chủ động 45 độ ở scale 28x
            Vector3 trackablesOffset = new Vector3(0f, 1.1176f, 0f);
            Quaternion trackablesRot = Quaternion.Euler(0f, 12f, 0f);
            Vector3 anchorLocalPos = new Vector3(0.18f, -0.42f, 0.74f);
            Quaternion anchorLocalRot = Quaternion.Euler(0f, -25f, 0f);
            Vector3 arenaPivot = Vector3.zero;
            float scale = 28f;
            float userYaw = 45f;

            Pose originPose = ARTabletopMath.ComputeAlignedOriginPoseFromTrackables(
                trackablesOffset,
                trackablesRot,
                anchorLocalPos,
                anchorLocalRot,
                arenaPivot,
                scale,
                userYaw);

            Vector3 anchorInOrigin = trackablesOffset + trackablesRot * anchorLocalPos;
            Vector3 worldAnchorPos = originPose.position + originPose.rotation * (anchorInOrigin * scale);
            Quaternion worldAnchorRot = originPose.rotation * (trackablesRot * anchorLocalRot);

            Assert.Less(Vector3.Distance(worldAnchorPos, arenaPivot), 0.001f, "World position of ARAnchor must match arenaPivot with zero vertical drop or parallax lever arm.");
            Assert.Less(Quaternion.Angle(worldAnchorRot, Quaternion.Euler(0f, userYaw, 0f)), 0.01f, "Arena yaw rotation must match userYawDegrees around Y.");
        }

        [Test]
        public void ARArenaSceneXROriginHasZeroCameraYOffsetForARKitCompatibility()
        {
            string sceneText = File.ReadAllText("Assets/Scenes/ARArena.unity");
            StringAssert.Contains("m_CameraYOffset: 0", sceneText, "XROrigin CameraYOffset must be 0 so ARKit Device TrackingOriginMode does not shift TrackablesParent by 1.1176m.");
            StringAssert.DoesNotContain("m_CameraYOffset: 1.1176", sceneText);
        }
    }
}
