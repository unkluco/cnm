using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace LightSouls.Editor.Build
{
    [Serializable]
    public sealed class BuildAssetEntry
    {
        public string path;
        public string category;
        public long bytes;
        public float megabytes;
    }

    [Serializable]
    public sealed class BuildCategorySummary
    {
        public string category;
        public long bytes;
        public float megabytes;
        public int assetCount;
    }

    [Serializable]
    public sealed class BuildAuditReport
    {
        public string target;
        public string outputPath;
        public string result;
        public string source;
        public bool developmentBuild;
        public double totalSeconds;
        public long totalBytes;
        public float totalMegabytes;
        public int totalErrors;
        public int totalWarnings;
        public string[] scenes;
        public BuildCategorySummary[] categories;
        public BuildAssetEntry[] topAssets;
        public string generatedAtUtc;
        public string notes;
    }

    [Serializable]
    public sealed class AndroidDryCheckReport
    {
        public string productName;
        public string applicationIdentifier;
        public bool targetSupported;
        public bool linkXmlValid;
        public bool scenesValid;
        public string[] scenes;
        public string[] missingScenes;
        public string scriptingBackend;
        public string strippingLevel;
        public string status;
        public string generatedAtUtc;
    }

    [Serializable]
    public sealed class AssetBudgetCheckItem
    {
        public string name;
        public string path;
        public long actualBytes;
        public long budgetBytes;
        public bool passed;
        public string detail;
    }

    [Serializable]
    public sealed class AssetSizeBudgetReport
    {
        public string status;
        public bool androidTargetSupported;
        public bool linkXmlValid;
        public bool scenesValid;
        public AssetBudgetCheckItem[] checks;
        public string generatedAtUtc;
    }

    /// <summary>
    /// Repeatable Unity 6 build automation and BuildReport size auditor for Windows Standalone and Android dry-checks.
    /// </summary>
    public static class LightSoulsBuildPipeline
    {
        private const int TopAssetLimit = 15;
        private const string BytesPerMb = "1048576";

        [MenuItem("Light Souls/Build/Windows x64 (Release)")]
        public static void BuildWindowsMenu()
        {
            string defaultOutput = Path.Combine(Path.GetTempPath(), "LightSoulsBuild", "LightSouls.exe");
            string defaultReport = Path.Combine(Path.GetTempPath(), "LightSoulsBuild", "build-report.json");
            ExecuteWindowsBuild(defaultOutput, defaultReport, false);
        }

        [MenuItem("Light Souls/Build/Android Dry-Check")]
        public static void BuildAndroidDryCheckMenu()
        {
            string defaultReport = Path.Combine(Path.GetTempPath(), "LightSoulsBuild", "android-drycheck.json");
            ExecuteAndroidDryCheck(defaultReport);
        }

        [MenuItem("Light Souls/Build/Asset Size Budget Gate")]
        public static void AssetSizeBudgetGateMenu()
        {
            string defaultReport = Path.Combine(Path.GetTempPath(), "LightSoulsBuild", "asset-budget-gate.json");
            ExecuteAssetSizeBudgetGate(defaultReport);
        }

        public static void AssetSizeBudgetGateCli()
        {
            string reportPath = GetArgValue("-buildReportJson");
            ExecuteAssetSizeBudgetGate(reportPath);
        }

        public static void BuildWindowsCli()
        {
            string outputPath = GetArgValue("-buildOutput");
            if (string.IsNullOrWhiteSpace(outputPath))
            {
                outputPath = Path.Combine(Path.GetTempPath(), "LightSoulsBuild", "LightSouls.exe");
            }

            string reportPath = GetArgValue("-buildReportJson");
            bool development = HasFlag("-development");

            ExecuteWindowsBuild(outputPath, reportPath, development);
        }

        public static void BuildAndroidDryCheckCli()
        {
            string reportPath = GetArgValue("-buildReportJson");
            ExecuteAndroidDryCheck(reportPath);
        }

        private static void ExecuteWindowsBuild(string outputPath, string reportJsonPath, bool development)
        {
            string[] scenes = GetEnabledScenesOrThrow(out string[] missingScenes);
            if (missingScenes.Length > 0)
            {
                string message = "Missing enabled scenes in EditorBuildSettings: " + string.Join(", ", missingScenes);
                Debug.LogError("[LightSoulsBuildPipeline] " + message);
                throw new InvalidOperationException(message);
            }

            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Standalone, BuildTarget.StandaloneWindows64))
            {
                string message = "StandaloneWindows64 build support module is not installed in this Unity Editor.";
                WriteAuditReport(reportJsonPath, new BuildAuditReport
                {
                    target = BuildTarget.StandaloneWindows64.ToString(),
                    outputPath = outputPath,
                    result = "UnsupportedTarget",
                    source = "none",
                    developmentBuild = development,
                    scenes = scenes,
                    generatedAtUtc = DateTime.UtcNow.ToString("O"),
                    notes = message
                });
                Debug.LogError("[LightSoulsBuildPipeline] " + message);
                throw new InvalidOperationException(message);
            }

            string outputDir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = outputPath,
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = development ? BuildOptions.Development : BuildOptions.None
            };

            Debug.Log($"[LightSoulsBuildPipeline] Starting Windows x64 build -> {outputPath} ({scenes.Length} scenes, dev={development})");
            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildAuditReport audit = BuildAuditFromReport(report, outputPath, scenes, development);
            WriteAuditReport(reportJsonPath, audit);

            Debug.Log(
                $"[LightSoulsBuildPipeline] Result={audit.result} Size={audit.totalMegabytes:F2} MB " +
                $"Time={audit.totalSeconds:F1}s Errors={audit.totalErrors} Warnings={audit.totalWarnings} Source={audit.source}");

            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new InvalidOperationException(
                    $"Windows build failed with result={report.summary.result}, errors={report.summary.totalErrors}");
            }
        }

        private static void ExecuteAndroidDryCheck(string reportJsonPath)
        {
            string[] scenes = GetEnabledScenes(out string[] missingScenes);
            bool linkXmlValid = ValidateLinkXml("Assets/link.xml", out string linkError);
            bool targetSupported = BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android);
            string productName = PlayerSettings.productName;
            string appId = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);
            string backend = PlayerSettings.GetScriptingBackend(NamedBuildTarget.Android).ToString();
            string stripping = PlayerSettings.GetManagedStrippingLevel(NamedBuildTarget.Android).ToString();

            bool ok = scenes.Length > 0 &&
                      missingScenes.Length == 0 &&
                      linkXmlValid &&
                      !string.IsNullOrWhiteSpace(appId);

            var dryCheck = new AndroidDryCheckReport
            {
                productName = productName,
                applicationIdentifier = appId,
                targetSupported = targetSupported,
                linkXmlValid = linkXmlValid,
                scenesValid = scenes.Length > 0 && missingScenes.Length == 0,
                scenes = scenes,
                missingScenes = missingScenes,
                scriptingBackend = backend,
                strippingLevel = stripping,
                status = ok ? "OK" : "FAILED",
                generatedAtUtc = DateTime.UtcNow.ToString("O")
            };

            if (!string.IsNullOrWhiteSpace(reportJsonPath))
            {
                string dir = Path.GetDirectoryName(reportJsonPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(reportJsonPath, JsonUtility.ToJson(dryCheck, true));
            }

            Debug.Log(
                $"[LightSoulsBuildPipeline] AndroidDryCheck status={dryCheck.status} " +
                $"targetSupported={targetSupported} linkXmlValid={linkXmlValid} scenes={scenes.Length} " +
                $"backend={backend} stripping={stripping} appId={appId}");

            if (!ok)
            {
                string err = !linkXmlValid ? linkError : "Missing scenes or invalid Android configuration.";
                throw new InvalidOperationException("Android dry-check failed: " + err);
            }
        }

        private static void ExecuteAssetSizeBudgetGate(string reportJsonPath)
        {
            const long onnxBudgetBytes = 25L * 1024L * 1024L;
            const long lsooBudgetBytes = 64L * 1024L;

            var checks = new List<AssetBudgetCheckItem>
            {
                CheckFileBudget("ViTTinyRune ONNX Model", "Assets/Resources/RuneCasting/ViTTinyRune.onnx", onnxBudgetBytes),
                CheckFileBudget("LSOO Open-Set Profile", "Assets/Resources/RuneCasting/RuneOpenSetProfile.bytes", lsooBudgetBytes),
                CheckFileBudget("LSRU Reference Bank", "Assets/Resources/RuneCasting/RuneReferences.bytes", 256L * 1024L)
            };

            bool linkXmlValid = ValidateLinkXml("Assets/link.xml", out string linkError);
            string[] scenes = GetEnabledScenes(out string[] missingScenes);
            bool scenesValid = scenes.Length > 0 && missingScenes.Length == 0;
            bool androidSupported = BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android);

            checks.Add(new AssetBudgetCheckItem
            {
                name = "IL2CPP link.xml",
                path = "Assets/link.xml",
                actualBytes = File.Exists("Assets/link.xml") ? new FileInfo("Assets/link.xml").Length : 0,
                budgetBytes = 64L * 1024L,
                passed = linkXmlValid,
                detail = linkXmlValid ? "Valid XML" : linkError
            });

            bool allPassed = linkXmlValid && scenesValid;
            for (int i = 0; i < checks.Count; i++)
            {
                if (!checks[i].passed)
                {
                    allPassed = false;
                }
            }

            var report = new AssetSizeBudgetReport
            {
                status = allPassed ? "OK" : "FAILED",
                androidTargetSupported = androidSupported,
                linkXmlValid = linkXmlValid,
                scenesValid = scenesValid,
                checks = checks.ToArray(),
                generatedAtUtc = DateTime.UtcNow.ToString("O")
            };

            if (!string.IsNullOrWhiteSpace(reportJsonPath))
            {
                string dir = Path.GetDirectoryName(reportJsonPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(reportJsonPath, JsonUtility.ToJson(report, true));
            }

            Debug.Log($"[LightSoulsBuildPipeline] AssetSizeBudgetGate status={report.status} androidSupported={androidSupported} scenes={scenes.Length} missing={missingScenes.Length}");

            if (!allPassed)
            {
                throw new InvalidOperationException("AssetSizeBudgetGate failed. See JSON report for details.");
            }
        }

        private static AssetBudgetCheckItem CheckFileBudget(string name, string path, long budgetBytes)
        {
            if (!File.Exists(path))
            {
                return new AssetBudgetCheckItem
                {
                    name = name,
                    path = path,
                    actualBytes = 0,
                    budgetBytes = budgetBytes,
                    passed = false,
                    detail = "File missing"
                };
            }

            long size = new FileInfo(path).Length;
            bool ok = size > 0 && size <= budgetBytes;
            return new AssetBudgetCheckItem
            {
                name = name,
                path = path,
                actualBytes = size,
                budgetBytes = budgetBytes,
                passed = ok,
                detail = ok ? "Within budget" : $"Size {size} exceeds budget {budgetBytes}"
            };
        }

        private static BuildAuditReport BuildAuditFromReport(
            BuildReport report,
            string outputPath,
            string[] scenes,
            bool development)
        {
            var totalsByPath = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            string source = "packedAssets";

            PackedAssets[] packed = report.packedAssets;
            if (packed != null && packed.Length > 0)
            {
                for (int i = 0; i < packed.Length; i++)
                {
                    PackedAssets pack = packed[i];
                    if (pack == null || pack.contents == null)
                    {
                        continue;
                    }

                    PackedAssetInfo[] contents = pack.contents;
                    if (contents == null)
                    {
                        continue;
                    }

                    for (int j = 0; j < contents.Length; j++)
                    {
                        PackedAssetInfo info = contents[j];
                        string path = info.sourceAssetPath;
                        if (string.IsNullOrEmpty(path))
                        {
                            continue;
                        }
                        if (!path.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase) &&
                            !path.StartsWith("Packages/", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }
                        if (path.IndexOf("/aa/", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            path.EndsWith(".bundle", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        long size = (long)info.packedSize;
                        if (totalsByPath.TryGetValue(path, out long existing))
                        {
                            totalsByPath[path] = existing + size;
                        }
                        else
                        {
                            totalsByPath[path] = size;
                        }
                    }
                }
            }

            if (totalsByPath.Count == 0)
            {
                source = "files";
                BuildFile[] files = report.GetFiles();
                if (files != null)
                {
                    for (int i = 0; i < files.Length; i++)
                    {
                        BuildFile file = files[i];
                        string path = file.path ?? string.Empty;
                        if (string.IsNullOrEmpty(path))
                        {
                            continue;
                        }

                        long size = (long)file.size;
                        if (totalsByPath.TryGetValue(path, out long existing))
                        {
                            totalsByPath[path] = existing + size;
                        }
                        else
                        {
                            totalsByPath[path] = size;
                        }
                    }
                }
            }

            float mbDivisor = float.Parse(BytesPerMb);
            var categoryMap = new Dictionary<string, BuildCategorySummary>(StringComparer.OrdinalIgnoreCase);
            foreach (var kvp in totalsByPath)
            {
                string cat = ClassifyAsset(kvp.Key);
                if (!categoryMap.TryGetValue(cat, out BuildCategorySummary summary))
                {
                    summary = new BuildCategorySummary { category = cat };
                    categoryMap[cat] = summary;
                }
                summary.bytes += kvp.Value;
                summary.assetCount++;
            }

            BuildCategorySummary[] categories = categoryMap.Values
                .OrderByDescending(c => c.bytes)
                .Select(c =>
                {
                    c.megabytes = c.bytes / mbDivisor;
                    return c;
                })
                .ToArray();

            BuildAssetEntry[] topAssets = totalsByPath
                .OrderByDescending(kvp => kvp.Value)
                .Take(TopAssetLimit)
                .Select(kvp => new BuildAssetEntry
                {
                    path = kvp.Key,
                    category = ClassifyAsset(kvp.Key),
                    bytes = kvp.Value,
                    megabytes = kvp.Value / mbDivisor
                })
                .ToArray();

            long totalBytes = (long)report.summary.totalSize;
            return new BuildAuditReport
            {
                target = report.summary.platform.ToString(),
                outputPath = outputPath,
                result = report.summary.result.ToString(),
                source = source,
                developmentBuild = development,
                totalSeconds = report.summary.totalTime.TotalSeconds,
                totalBytes = totalBytes,
                totalMegabytes = totalBytes / mbDivisor,
                totalErrors = report.summary.totalErrors,
                totalWarnings = report.summary.totalWarnings,
                scenes = scenes,
                categories = categories,
                topAssets = topAssets,
                generatedAtUtc = DateTime.UtcNow.ToString("O"),
                notes = source == "packedAssets"
                    ? "Sizes aggregated from BuildReport.packedAssets excluding Addressables .bundle blobs."
                    : "Fallback to BuildReport.GetFiles() because packedAssets was empty."
            };
        }

        private static string ClassifyAsset(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            switch (ext)
            {
                case ".png":
                case ".jpg":
                case ".jpeg":
                case ".tga":
                case ".psd":
                case ".exr":
                case ".tif":
                case ".tiff":
                    return "Texture";
                case ".fbx":
                case ".obj":
                case ".blend":
                case ".gltf":
                case ".glb":
                case ".asset":
                    if (path.IndexOf("Models", StringComparison.OrdinalIgnoreCase) >= 0) return "Model/Mesh";
                    return "Asset/Data";
                case ".wav":
                case ".mp3":
                case ".ogg":
                    return "Audio";
                case ".onnx":
                case ".bytes":
                    return "AI/Binary";
                case ".shader":
                case ".shadergraph":
                case ".mat":
                    return "Shader/Material";
                case ".unity":
                    return "Scene";
                case ".prefab":
                    return "Prefab";
                case ".dll":
                case ".so":
                case ".dylib":
                    return "Code/Native";
                case ".ttf":
                case ".otf":
                    return "Font";
                default:
                    return "Other";
            }
        }

        private static void WriteAuditReport(string reportJsonPath, BuildAuditReport audit)
        {
            if (string.IsNullOrWhiteSpace(reportJsonPath))
            {
                return;
            }

            string dir = Path.GetDirectoryName(reportJsonPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            File.WriteAllText(reportJsonPath, JsonUtility.ToJson(audit, true));
        }

        private static string[] GetEnabledScenesOrThrow(out string[] missingScenes)
        {
            string[] scenes = GetEnabledScenes(out missingScenes);
            if (scenes.Length == 0)
            {
                throw new InvalidOperationException("No enabled scenes found in EditorBuildSettings.");
            }
            return scenes;
        }

        private static string[] GetEnabledScenes(out string[] missingScenes)
        {
            var enabled = new List<string>();
            var missing = new List<string>();
            foreach (EditorBuildSettingsScene scene in EditorBuildSettings.scenes)
            {
                if (scene == null || !scene.enabled)
                {
                    continue;
                }

                enabled.Add(scene.path);
                if (!File.Exists(scene.path))
                {
                    missing.Add(scene.path);
                }
            }

            missingScenes = missing.ToArray();
            return enabled.ToArray();
        }

        private static bool ValidateLinkXml(string relativePath, out string error)
        {
            error = null;
            if (!File.Exists(relativePath))
            {
                error = "Missing " + relativePath;
                return false;
            }

            try
            {
                XDocument doc = XDocument.Load(relativePath);
                if (doc.Root == null || doc.Root.Name.LocalName != "linker")
                {
                    error = "Root element in link.xml must be <linker>.";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static string GetArgValue(string flag)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }
            return null;
        }

        private static bool HasFlag(string flag)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            return false;
        }
    }
}
