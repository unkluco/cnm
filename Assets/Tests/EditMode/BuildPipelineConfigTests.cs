using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using NUnit.Framework;
using UnityEditor;

namespace LightSouls.MapGeneration.Tests
{
    public class BuildPipelineConfigTests
    {
        [Test]
        public void LinkXml_ExistsAndPreservesRequiredAssemblies()
        {
            const string path = "Assets/link.xml";
            Assert.IsTrue(File.Exists(path), "Assets/link.xml is required for IL2CPP managed stripping.");

            XDocument doc = XDocument.Load(path);
            Assert.NotNull(doc.Root);
            Assert.AreEqual("linker", doc.Root.Name.LocalName);

            var assemblies = doc.Root.Elements("assembly")
                .Select(e => (string)e.Attribute("fullname"))
                .Where(n => !string.IsNullOrEmpty(n))
                .ToHashSet();

            Assert.IsTrue(assemblies.Contains("LightSouls.Account"), "link.xml must preserve LightSouls.Account DTOs.");
            Assert.IsTrue(assemblies.Contains("LightSouls.Game"), "link.xml must preserve LightSouls.Game replay DTOs.");
            Assert.IsTrue(assemblies.Contains("LightSouls.Combat"), "link.xml must preserve LightSouls.Combat rune types.");
            Assert.IsTrue(assemblies.Contains("Unity.InferenceEngine"), "link.xml must preserve Unity.InferenceEngine.");
        }

        [Test]
        public void EditorBuildSettings_AllEnabledScenesExistOnDiskAndHaveNoMissingPaths()
        {
            EditorBuildSettingsScene[] scenes = EditorBuildSettings.scenes;
            Assert.NotNull(scenes);

            var enabled = new List<EditorBuildSettingsScene>();
            foreach (EditorBuildSettingsScene scene in scenes)
            {
                if (scene != null && scene.enabled)
                {
                    enabled.Add(scene);
                    Assert.IsFalse(string.IsNullOrWhiteSpace(scene.path), "Enabled scene has empty path.");
                    Assert.IsTrue(File.Exists(scene.path), "Enabled scene missing on disk: " + scene.path);
                }
            }

            Assert.GreaterOrEqual(enabled.Count, 4, "Expected MainMenu, Game, Lobby, and ARArena enabled.");
        }

        [Test]
        public void EditorBuildSettings_FirstEnabledSceneIsMainMenu()
        {
            EditorBuildSettingsScene first = EditorBuildSettings.scenes.FirstOrDefault(s => s != null && s.enabled);
            Assert.NotNull(first);
            Assert.AreEqual("Assets/Scenes/MainMenu.unity", first.path);
        }
    }
}
