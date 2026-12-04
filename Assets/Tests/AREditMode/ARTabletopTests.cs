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
    }
}
