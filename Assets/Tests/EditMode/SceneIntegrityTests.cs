using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LightSouls.MapGeneration.Tests
{
    public sealed class SceneIntegrityTests
    {
        private SceneSetup[] _savedSetup;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _savedSetup = EditorSceneManager.GetSceneManagerSetup();
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            if (_savedSetup != null && _savedSetup.Length > 0)
            {
                EditorSceneManager.RestoreSceneManagerSetup(_savedSetup);
            }
        }

        [Test]
        public void AllProductionBuildScenes_HaveZeroMissingScripts()
        {
            EditorBuildSettingsScene[] scenes = EditorBuildSettings.scenes;
            Assert.NotNull(scenes);

            var missing = new List<string>();
            int checkedCount = 0;

            for (int i = 0; i < scenes.Length; i++)
            {
                EditorBuildSettingsScene entry = scenes[i];
                if (entry == null || !entry.enabled)
                {
                    continue;
                }

                Scene scene = EditorSceneManager.OpenScene(entry.path, OpenSceneMode.Single);
                Assert.IsTrue(scene.IsValid(), "Failed to open scene: " + entry.path);
                checkedCount++;

                GameObject[] roots = scene.GetRootGameObjects();
                for (int r = 0; r < roots.Length; r++)
                {
                    Transform[] transforms = roots[r].GetComponentsInChildren<Transform>(true);
                    for (int t = 0; t < transforms.Length; t++)
                    {
                        GameObject go = transforms[t].gameObject;
                        int count = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(go);
                        if (count > 0)
                        {
                            missing.Add($"{entry.path} :: {GetHierarchyPath(go.transform)} ({count} missing)");
                        }
                    }
                }
            }

            Assert.GreaterOrEqual(checkedCount, 4, "Expected at least 4 enabled production scenes.");
            Assert.IsEmpty(missing, "Missing scripts detected in build scenes:\n" + string.Join("\n", missing));
        }

        [Test]
        public void LocalizationResources_LoadCleanlyInEditor()
        {
            TextAsset vi = Resources.Load<TextAsset>("Localization/strings_vi");
            TextAsset en = Resources.Load<TextAsset>("Localization/strings_en");
            Assert.NotNull(vi, "Missing Resources/Localization/strings_vi.json");
            Assert.NotNull(en, "Missing Resources/Localization/strings_en.json");
            Assert.IsNotEmpty(vi.text);
            Assert.IsNotEmpty(en.text);
        }

        private static string GetHierarchyPath(Transform transform)
        {
            string path = transform.name;
            Transform current = transform.parent;
            while (current != null)
            {
                path = current.name + "/" + path;
                current = current.parent;
            }
            return path;
        }
    }
}
