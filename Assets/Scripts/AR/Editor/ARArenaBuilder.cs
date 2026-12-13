using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LightSouls.Art;
using LightSouls.Combat;
using LightSouls.Combat.UI;
using LightSouls.MapGeneration;
using LightSouls.UI;
using Unity.AI.Navigation;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEditor.XR.ARCore;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.XR;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.XR.ARCore;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using UnityEngine.XR.Management;

namespace LightSouls.AR.Editor
{
    public static class ARArenaBuilder
    {
        public const string ScenePath = "Assets/Scenes/ARArena.unity";
        private const string XrFolder = "Assets/XR";
        private const string XrSettingsFolder = "Assets/XR/Settings";
        private const string XrGeneralAssetPath = "Assets/XR/XRGeneralSettingsPerBuildTarget.asset";
        private const string ARCoreSettingsPath = "Assets/XR/Settings/ARCoreSettings.asset";
        private const string PlanePrefabPath = "Assets/Prefabs/AR/AR_PlaneVisual.prefab";
        private const string PlaneMaterialPath = "Assets/Prefabs/AR/Mat_ARPlane.mat";
        private const string ApkOutputPath = "Builds/Android/LightSouls-AR.apk";

        [MenuItem("Light Souls/AR/Build AR Arena & Configure Android")]
        public static void BuildAll()
        {
            ConfigureAndroidPlayerSettings();
            DisableAppUIManifestOverride();
            ConfigureAndroidXR();
            ConfigureUrpRenderer("Assets/Settings/Mobile_Renderer.asset");
            ConfigureUrpRenderer("Assets/Settings/PC_Renderer.asset");

            GameObject planePrefab = EnsurePlaneVisualPrefab();
            BuildScene(planePrefab);
            EnsureSceneInBuildSettings();

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[ARArenaBuilder] Đã cấu hình Android XR, URP ARBackground và dựng Assets/Scenes/ARArena.unity.");
        }

        [MenuItem("Light Souls/AR/Build Android APK")]
        public static void BuildAndroidApk()
        {
            string[] scenes = EditorBuildSettings.scenes
                .Where(s => s.enabled && !string.IsNullOrEmpty(s.path))
                .Select(s => s.path)
                .ToArray();

            string dir = Path.GetDirectoryName(ApkOutputPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = ApkOutputPath,
                target = BuildTarget.Android,
                options = BuildOptions.None
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;
            if (summary.result != BuildResult.Succeeded)
            {
                throw new Exception($"[ARArenaBuilder] Android APK build failed: {summary.result} ({summary.totalErrors} errors).");
            }

            Debug.Log($"[ARArenaBuilder] Android APK built OK: {ApkOutputPath} ({summary.totalSize / (1024f * 1024f):0.2f} MB in {summary.totalTime.TotalSeconds:0.1f}s)");
        }

        private static void ConfigureAndroidPlayerSettings()
        {
            PlayerSettings.productName = "Light Souls";
            PlayerSettings.SetApplicationIdentifier(UnityEditor.Build.NamedBuildTarget.Android, "com.unkluco.lightsouls");
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel26;
            PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;

            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[]
            {
                GraphicsDeviceType.OpenGLES3,
                GraphicsDeviceType.Vulkan
            });
        }

        private static void DisableAppUIManifestOverride()
        {
            const string appUiSettingsKey = "com.unity.dt.app-ui";
            const string appUiSettingsPath = "Assets/Settings/AppUISettings.asset";

            var appUiSettings = AssetDatabase.LoadAssetAtPath<Unity.AppUI.Core.AppUISettings>(appUiSettingsPath);
            if (appUiSettings == null)
            {
                EnsureFolder("Assets/Settings");
                appUiSettings = ScriptableObject.CreateInstance<Unity.AppUI.Core.AppUISettings>();
                AssetDatabase.CreateAsset(appUiSettings, appUiSettingsPath);
            }

            appUiSettings.autoOverrideAndroidManifest = false;
            EditorUtility.SetDirty(appUiSettings);
            EditorBuildSettings.AddConfigObject(appUiSettingsKey, appUiSettings, true);

            if (AssetDatabase.DeleteAsset("Assets/Plugins/Android/AndroidManifest.xml"))
            {
                Debug.Log("[ARArenaBuilder] Đã xóa AndroidManifest.xml do AppUI tự sinh (lỗi thiếu AppUIGameActivity).");
            }
        }

        private static void ConfigureAndroidXR()
        {
            EnsureFolder(XrFolder);
            EnsureFolder(XrSettingsFolder);

            const string settingsKey = "com.unity.xr.management.loader_settings";
            if (!EditorBuildSettings.TryGetConfigObject(settingsKey, out XRGeneralSettingsPerBuildTarget perBuildTarget) || perBuildTarget == null)
            {
                perBuildTarget = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(XrGeneralAssetPath);
                if (perBuildTarget == null)
                {
                    perBuildTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                    AssetDatabase.CreateAsset(perBuildTarget, XrGeneralAssetPath);
                }
                EditorBuildSettings.AddConfigObject(settingsKey, perBuildTarget, true);
            }

            if (!perBuildTarget.HasSettingsForBuildTarget(BuildTargetGroup.Android))
            {
                perBuildTarget.CreateDefaultSettingsForBuildTarget(BuildTargetGroup.Android);
            }

            XRGeneralSettings androidGeneral = perBuildTarget.SettingsForBuildTarget(BuildTargetGroup.Android);
            if (androidGeneral != null && !AssetDatabase.Contains(androidGeneral))
            {
                AssetDatabase.AddObjectToAsset(androidGeneral, perBuildTarget);
            }

            if (!perBuildTarget.HasManagerSettingsForBuildTarget(BuildTargetGroup.Android))
            {
                perBuildTarget.CreateDefaultManagerSettingsForBuildTarget(BuildTargetGroup.Android);
            }

            XRManagerSettings androidManager = perBuildTarget.ManagerSettingsForBuildTarget(BuildTargetGroup.Android);
            if (androidManager != null)
            {
                if (!AssetDatabase.Contains(androidManager))
                {
                    AssetDatabase.AddObjectToAsset(androidManager, perBuildTarget);
                }
                androidManager.automaticLoading = true;
                androidManager.automaticRunning = true;

                string loaderName = typeof(ARCoreLoader).FullName;
                if (androidManager.activeLoaders == null || !androidManager.activeLoaders.Any(l => l != null && l.GetType() == typeof(ARCoreLoader)))
                {
                    XRPackageMetadataStore.AssignLoader(androidManager, loaderName, BuildTargetGroup.Android);
                }
                EditorUtility.SetDirty(androidManager);
            }

            if (androidGeneral != null) EditorUtility.SetDirty(androidGeneral);
            EditorUtility.SetDirty(perBuildTarget);

            // Bắt buộc đặt Optional để Redmi Note 14 Pro+ chưa chứng nhận ARCore vẫn cài và fallback mượt.
            ARCoreSettings arCoreSettings = ARCoreSettings.GetOrCreateSettings();
            if (!AssetDatabase.Contains(arCoreSettings))
            {
                AssetDatabase.CreateAsset(arCoreSettings, ARCoreSettingsPath);
            }
            arCoreSettings.requirement = ARCoreSettings.Requirement.Optional;
            arCoreSettings.depth = ARCoreSettings.Requirement.Optional;
            ARCoreSettings.currentSettings = arCoreSettings;
            EditorUtility.SetDirty(arCoreSettings);
        }

        private static void ConfigureUrpRenderer(string assetPath)
        {
            var rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(assetPath);
            if (rendererData == null)
            {
                Debug.LogWarning($"[ARArenaBuilder] Không tìm thấy renderer asset: {assetPath}");
                return;
            }

            if (rendererData.rendererFeatures != null && rendererData.rendererFeatures.Any(f => f is ARBackgroundRendererFeature))
            {
                return;
            }

            var feature = ScriptableObject.CreateInstance<ARBackgroundRendererFeature>();
            feature.name = nameof(ARBackgroundRendererFeature);
            AssetDatabase.AddObjectToAsset(feature, rendererData);
            AssetDatabase.SaveAssets();

            AssetDatabase.TryGetGUIDAndLocalFileIdentifier(feature, out _, out long localId);

            var so = new SerializedObject(rendererData);
            var featuresProp = so.FindProperty("m_RendererFeatures");
            var mapProp = so.FindProperty("m_RendererFeatureMap");

            int index = featuresProp.arraySize;
            featuresProp.arraySize = index + 1;
            featuresProp.GetArrayElementAtIndex(index).objectReferenceValue = feature;

            mapProp.arraySize = index + 1;
            mapProp.GetArrayElementAtIndex(index).longValue = localId;

            so.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(rendererData);
            AssetDatabase.SaveAssets();
        }

        private static GameObject EnsurePlaneVisualPrefab()
        {
            EnsureFolder("Assets/Prefabs/AR");

            Material mat = AssetDatabase.LoadAssetAtPath<Material>(PlaneMaterialPath);
            if (mat == null)
            {
                Shader unlit = Shader.Find("Universal Render Pipeline/Unlit") ?? Shader.Find("Unlit/Color");
                mat = new Material(unlit);
                mat.color = new Color(0.18f, 0.82f, 0.78f, 0.28f);
                if (mat.HasProperty("_Surface")) mat.SetFloat("_Surface", 1f);
                if (mat.HasProperty("_Blend")) mat.SetFloat("_Blend", 0f);
                if (mat.HasProperty("_ZWrite")) mat.SetFloat("_ZWrite", 0f);
                mat.renderQueue = (int)RenderQueue.Transparent;
                AssetDatabase.CreateAsset(mat, PlaneMaterialPath);
            }

            GameObject existing = AssetDatabase.LoadAssetAtPath<GameObject>(PlanePrefabPath);
            if (existing != null) return existing;

            var go = new GameObject("AR_PlaneVisual", typeof(MeshFilter), typeof(MeshRenderer), typeof(ARPlaneMeshVisualizer));
            var mr = go.GetComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = ShadowCastingMode.Off;
            mr.receiveShadows = false;

            GameObject saved = PrefabUtility.SaveAsPrefabAsset(go, PlanePrefabPath);
            UnityEngine.Object.DestroyImmediate(go);
            return saved;
        }

        private static void BuildScene(GameObject planePrefab)
        {
            EnsureFolder("Assets/Scenes");
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // 1. ARSession
            var sessionGo = new GameObject("ARSession", typeof(ARSession), typeof(ARInputManager));

            // 2. XR Origin (AR) + AR Camera
            var originGo = new GameObject("XR Origin (AR)", typeof(XROrigin), typeof(ARPlaneManager), typeof(ARRaycastManager), typeof(ARAnchorManager));
            var offsetGo = new GameObject("Camera Offset");
            offsetGo.transform.SetParent(originGo.transform, false);

            var camGo = new GameObject("AR Camera", typeof(Camera), typeof(AudioListener), typeof(UniversalAdditionalCameraData), typeof(ARCameraManager), typeof(ARCameraBackground), typeof(TrackedPoseDriver));
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(offsetGo.transform, false);

            var cam = camGo.GetComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            cam.nearClipPlane = 0.02f;
            cam.farClipPlane = 80f;

            var tpd = camGo.GetComponent<TrackedPoseDriver>();
            var posAction = new InputAction("Position", binding: "<XRHMD>/centerEyePosition", expectedControlType: "Vector3");
            posAction.AddBinding("<HandheldARInputDevice>/devicePosition");
            var rotAction = new InputAction("Rotation", binding: "<XRHMD>/centerEyeRotation", expectedControlType: "Quaternion");
            rotAction.AddBinding("<HandheldARInputDevice>/deviceRotation");
            tpd.positionInput = new InputActionProperty(posAction);
            tpd.rotationInput = new InputActionProperty(rotAction);

            var xrOrigin = originGo.GetComponent<XROrigin>();
            xrOrigin.CameraFloorOffsetObject = offsetGo;
            xrOrigin.Camera = cam;
            // Bắt buộc = 0 cho ARKit/ARCore Device Tracking Origin Mode để không cộng 1.1176m vào Camera Offset & TrackablesParent.
            xrOrigin.CameraYOffset = 0f;

            var planeMgr = originGo.GetComponent<ARPlaneManager>();
            planeMgr.planePrefab = planePrefab;
            planeMgr.requestedDetectionMode = PlaneDetectionMode.Horizontal;

            // 3. Ánh sáng & ngân sách đèn
            var lightGo = new GameObject("Directional Light", typeof(Light), typeof(UniversalAdditionalLightData), typeof(DarkFantasyLightBudget));
            var dirLight = lightGo.GetComponent<Light>();
            dirLight.type = LightType.Directional;
            dirLight.color = new Color(1f, 0.94f, 0.85f);
            dirLight.intensity = 1.15f;
            dirLight.shadows = LightShadows.Soft;
            lightGo.transform.rotation = Quaternion.Euler(52f, -32f, 0f);

            // 4. Gốc đấu trường tại (0,0,0) + NavMeshSurface
            var arenaOriginGo = new GameObject("AR_ArenaOrigin", typeof(NavMeshSurface));
            arenaOriginGo.transform.position = Vector3.zero;
            var navSurface = arenaOriginGo.GetComponent<NavMeshSurface>();
            navSurface.collectObjects = CollectObjects.Children;
            navSurface.agentTypeID = 0;

            // 5. EnemySpawner (quái thường + 10 quái đặc biệt)
            var spawnerGo = new GameObject("EnemySpawner", typeof(EnemySpawner));
            var spawner = spawnerGo.GetComponent<EnemySpawner>();
            spawner.SetEnemyPrefabs(LoadPrefabs(
                "Assets/Prefabs/Combat/Enemy_Melee_Zombie.prefab",
                "Assets/Prefabs/Combat/Enemy_Melee_Goblin.prefab",
                "Assets/Prefabs/Combat/Enemy_Ranged_Cultist.prefab"));
            spawner.SetSpecialEnemyPrefabs(LoadAllPrefabsInFolder("Assets/Prefabs/Combat/SpecialEnemies"));

            // 6. UI & Combat Prefabs
            InstantiateOptionalPrefab("Assets/Prefabs/UI/UI_EventSystem.prefab");
            GameObject touchControls = InstantiateOptionalPrefab("Assets/Prefabs/Combat/Combat_TouchControls.prefab");
            GameObject backpackGo = InstantiateOptionalPrefab("Assets/Prefabs/Combat/Combat_Backpack.prefab");
            GameObject resultGo = InstantiateOptionalPrefab("Assets/Prefabs/UI/UI_GameResult.prefab");
            GameObject pauseGo = InstantiateOptionalPrefab("Assets/Prefabs/UI/UI_PauseMenu.prefab");
            InstantiateOptionalPrefab("Assets/Prefabs/UI/UI_Settings.prefab");

            // 7. AR_Manager (AnchorRig + Bootstrap + Hud)
            var mgrGo = new GameObject("AR_Manager", typeof(ARTabletopAnchorRig), typeof(ARArenaBootstrap), typeof(ARArenaHud));
            var anchorRig = mgrGo.GetComponent<ARTabletopAnchorRig>();
            var bootstrap = mgrGo.GetComponent<ARArenaBootstrap>();
            var arHud = mgrGo.GetComponent<ARArenaHud>();

            WireAnchorRig(anchorRig, xrOrigin, sessionGo.GetComponent<ARSession>(), planeMgr,
                originGo.GetComponent<ARRaycastManager>(), originGo.GetComponent<ARAnchorManager>(),
                camGo.GetComponent<ARCameraManager>(), camGo.GetComponent<ARCameraBackground>(),
                cam, dirLight, arenaOriginGo.transform);

            WireBootstrap(bootstrap, anchorRig, navSurface, arenaOriginGo.transform, spawner,
                touchControls, backpackGo, resultGo, pauseGo, arHud);

            WireHud(arHud, anchorRig, bootstrap);

            EditorSceneManager.SaveScene(scene, ScenePath);
        }

        private static void WireAnchorRig(
            ARTabletopAnchorRig rig, XROrigin xrOrigin, ARSession session, ARPlaneManager planeMgr,
            ARRaycastManager raycastMgr, ARAnchorManager anchorMgr, ARCameraManager camMgr, ARCameraBackground camBg,
            Camera cam, Light dirLight, Transform arenaOrigin)
        {
            var so = new SerializedObject(rig);
            so.FindProperty("xrOrigin").objectReferenceValue = xrOrigin;
            so.FindProperty("arSession").objectReferenceValue = session;
            so.FindProperty("planeManager").objectReferenceValue = planeMgr;
            so.FindProperty("raycastManager").objectReferenceValue = raycastMgr;
            so.FindProperty("anchorManager").objectReferenceValue = anchorMgr;
            so.FindProperty("cameraManager").objectReferenceValue = camMgr;
            so.FindProperty("cameraBackground").objectReferenceValue = camBg;
            so.FindProperty("arCamera").objectReferenceValue = cam;
            so.FindProperty("directionalLight").objectReferenceValue = dirLight;
            so.FindProperty("arenaOrigin").objectReferenceValue = arenaOrigin;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void WireBootstrap(
            ARArenaBootstrap bootstrap, ARTabletopAnchorRig rig, NavMeshSurface navSurface, Transform arenaOrigin,
            EnemySpawner spawner, GameObject touchControls, GameObject backpackGo, GameObject resultGo, GameObject pauseGo, ARArenaHud arHud)
        {
            var so = new SerializedObject(bootstrap);
            so.FindProperty("anchorRig").objectReferenceValue = rig;
            so.FindProperty("navMeshSurface").objectReferenceValue = navSurface;
            so.FindProperty("arenaContainer").objectReferenceValue = arenaOrigin;
            so.FindProperty("bossArenaPrefab").objectReferenceValue = LoadRoomModule("Assets/Prefabs/MapGeneration/Rooms/Room_Exit.prefab");
            so.FindProperty("combatArenaPrefab").objectReferenceValue = LoadRoomModule("Assets/Prefabs/MapGeneration/Rooms/Room_Large_Arena.prefab");
            so.FindProperty("lavaArenaPrefab").objectReferenceValue = LoadRoomModule("Assets/Prefabs/MapGeneration/Rooms/Room_Lava_Arena.prefab");
            so.FindProperty("playerPrefab").objectReferenceValue = AssetDatabase.LoadAssetAtPath<PlayerController>("Assets/Prefabs/Combat/Player_Character.prefab");
            so.FindProperty("enemySpawner").objectReferenceValue = spawner;
            so.FindProperty("touchControlsRoot").objectReferenceValue = touchControls;
            so.FindProperty("combatHUD").objectReferenceValue = touchControls != null ? touchControls.GetComponentInChildren<CombatHUD>(true) : null;
            so.FindProperty("hotbar").objectReferenceValue = touchControls != null ? touchControls.GetComponentInChildren<HotbarUI>(true) : null;
            so.FindProperty("interactButton").objectReferenceValue = touchControls != null ? touchControls.GetComponentInChildren<InteractButtonUI>(true) : null;
            so.FindProperty("backpack").objectReferenceValue = backpackGo != null ? backpackGo.GetComponentInChildren<BackpackUI>(true) : null;
            so.FindProperty("resultScreen").objectReferenceValue = resultGo != null ? resultGo.GetComponentInChildren<GameResultScreen>(true) : null;
            so.FindProperty("pauseMenu").objectReferenceValue = pauseGo != null ? pauseGo.GetComponentInChildren<PauseMenuController>(true) : null;
            so.FindProperty("arHud").objectReferenceValue = arHud;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void WireHud(ARArenaHud hud, ARTabletopAnchorRig rig, ARArenaBootstrap bootstrap)
        {
            var so = new SerializedObject(hud);
            so.FindProperty("anchorRig").objectReferenceValue = rig;
            so.FindProperty("bootstrap").objectReferenceValue = bootstrap;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void EnsureSceneInBuildSettings()
        {
            var scenes = EditorBuildSettings.scenes.ToList();
            int existing = scenes.FindIndex(s => s.path == ScenePath);
            if (existing >= 0)
            {
                if (!scenes[existing].enabled)
                {
                    scenes[existing].enabled = true;
                    EditorBuildSettings.scenes = scenes.ToArray();
                }
                return;
            }

            scenes.Add(new EditorBuildSettingsScene(ScenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }

        private static GameObject InstantiateOptionalPrefab(string assetPath)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
            if (prefab == null)
            {
                Debug.LogWarning($"[ARArenaBuilder] Thiếu prefab: {assetPath}");
                return null;
            }
            return PrefabUtility.InstantiatePrefab(prefab) as GameObject;
        }

        private static RoomModule LoadRoomModule(string path)
        {
            var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            return go != null ? go.GetComponent<RoomModule>() : null;
        }

        private static GameObject[] LoadPrefabs(params string[] paths)
        {
            return paths
                .Select(AssetDatabase.LoadAssetAtPath<GameObject>)
                .Where(p => p != null)
                .ToArray();
        }

        private static GameObject[] LoadAllPrefabsInFolder(string folder)
        {
            if (!AssetDatabase.IsValidFolder(folder)) return Array.Empty<GameObject>();
            return AssetDatabase.FindAssets("t:Prefab", new[] { folder })
                .Select(guid => AssetDatabase.LoadAssetAtPath<GameObject>(AssetDatabase.GUIDToAssetPath(guid)))
                .Where(p => p != null)
                .ToArray();
        }

        private static void EnsureFolder(string folderPath)
        {
            string[] parts = folderPath.Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, parts[i]);
                }
                current = next;
            }
        }
    }
}
