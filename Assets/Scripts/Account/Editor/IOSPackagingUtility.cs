using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace LightSouls.Account.Editor
{
    /// <summary>
    /// Công cụ cấu hình HTTPS LAN, ghim chứng chỉ Caddy (Root + Intermediate CA) và đóng gói Xcode cho iOS.
    /// </summary>
    public static class IOSPackagingUtility
    {
        private const string ConfigAssetPath = "Assets/ScriptableObjects/Account/Resources/ProfileApiConfig.asset";
        private const string ApiFolder = "Tools/PlayerProfileApi";
        private const string RootCertFile = ApiFolder + "/caddy-local-root.crt";
        private const string IntermediateCertFile = ApiFolder + "/caddy-local-intermediate.crt";
        private const string XcodeOutputPath = "Builds/iOS/LightSouls-Xcode";
        private const string CameraUsageReason = "Light Souls cần quyền camera cho chế độ Đấu trường AR.";

        private static readonly string[] ProductionScenes =
        {
            "Assets/Scenes/MainMenu.unity",
            "Assets/Scenes/Game.unity",
            "Assets/Scenes/Lobby.unity",
            "Assets/Scenes/ARArena.unity"
        };

        [MenuItem("LightSouls/iOS/1. Configure LAN HTTPS & Pin Caddy Root CA")]
        public static void ConfigureLanHttpsAndPinCert()
        {
            var config = AssetDatabase.LoadAssetAtPath<ProfileApiConfigSO>(ConfigAssetPath);
            if (config == null)
            {
                EditorUtility.DisplayDialog(
                    "Thiếu ProfileApiConfig",
                    $"Không tìm thấy {ConfigAssetPath}. Hãy chạy LightSouls > Account > Build Account Prefabs & AccountTest Scene trước.",
                    "Đóng");
                return;
            }

            string lanIp = DetectLocalLanIpv4();
            if (string.IsNullOrEmpty(lanIp))
            {
                lanIp = "localhost";
                Debug.LogWarning("[IOSPackaging] Không phát hiện được IP LAN IPv4; tạm dùng localhost.");
            }

            if (!File.Exists(RootCertFile))
            {
                EditorUtility.DisplayDialog(
                    "Chưa có caddy-local-root.crt",
                    $"Hãy chạy trong thư mục {ApiFolder}:\n\n" +
                    "docker compose cp caddy:/data/caddy/pki/authorities/local/root.crt ./caddy-local-root.crt\n" +
                    "docker compose cp caddy:/data/caddy/pki/authorities/local/intermediate.crt ./caddy-local-intermediate.crt",
                    "Đóng");
                return;
            }

            string rootPem = File.ReadAllText(RootCertFile, Encoding.UTF8).Trim();
            string sha256Hex = ComputePemSha256Hex(RootCertFile);

            var pemBundle = new StringBuilder(rootPem);
            if (File.Exists(IntermediateCertFile))
            {
                pemBundle.AppendLine();
                pemBundle.AppendLine(File.ReadAllText(IntermediateCertFile, Encoding.UTF8).Trim());
            }
            else
            {
                Debug.LogWarning("[IOSPackaging] Thiếu caddy-local-intermediate.crt. Thiết bị iOS cần cả Root + Intermediate CA trong pinnedRootCaPem.");
            }

            var serialized = new SerializedObject(config);
            serialized.FindProperty("baseUrl").stringValue = $"https://{lanIp}:8443";
            serialized.FindProperty("pinnedRootCaSha256").stringValue = sha256Hex;
            serialized.FindProperty("pinnedRootCaPem").stringValue = pemBundle.ToString();
            serialized.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssets();

            string envPath = Path.Combine(ApiFolder, ".env");
            bool envUpdated = TryUpdateEnvTlsSite(envPath, lanIp);

            Debug.Log($"[IOSPackaging] Đã cấu hình ProfileApiConfig: baseUrl=https://{lanIp}:8443, rootSha256={sha256Hex}, updatedEnv={envUpdated}");
            EditorUtility.DisplayDialog(
                "Đã cấu hình LAN HTTPS cho iOS",
                $"Base URL: https://{lanIp}:8443\n" +
                $"Root SHA-256: {sha256Hex.Substring(0, 16)}…\n" +
                (envUpdated
                    ? $"Đã cập nhật TLS_SITE={lanIp} trong .env.\n\nNhớ chạy lại Caddy để cấp chứng chỉ cho IP này:\ndocker compose -f {ApiFolder}/compose.yaml up -d --force-recreate caddy"
                    : $"Hãy đặt TLS_SITE={lanIp} trong {envPath} và recreate Caddy."),
                "OK");
        }

        [MenuItem("LightSouls/iOS/2. Reset ProfileApiConfig to Localhost (Before Commit)")]
        public static void ResetConfigToLocalhost()
        {
            var config = AssetDatabase.LoadAssetAtPath<ProfileApiConfigSO>(ConfigAssetPath);
            if (config == null) return;

            var serialized = new SerializedObject(config);
            serialized.FindProperty("baseUrl").stringValue = "https://localhost:8443";
            serialized.FindProperty("pinnedRootCaSha256").stringValue = string.Empty;
            serialized.FindProperty("pinnedRootCaPem").stringValue = string.Empty;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(config);
            AssetDatabase.SaveAssets();
            Debug.Log("[IOSPackaging] Đã đưa ProfileApiConfig.asset về https://localhost:8443 và xóa PEM cục bộ trước khi commit.");
        }

        [MenuItem("LightSouls/iOS/3. Prepare iOS PlayerSettings")]
        public static void PrepareIOSPlayerSettings()
        {
            PlayerSettings.productName = "Light Souls";
            PlayerSettings.SetApplicationIdentifier(NamedBuildTarget.iOS, "com.unkluco.lightsouls");
            PlayerSettings.SetScriptingBackend(NamedBuildTarget.iOS, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetArchitecture(NamedBuildTarget.iOS, 1); // 1 = ARM64
            PlayerSettings.iOS.targetOSVersionString = "15.0";
            PlayerSettings.iOS.cameraUsageDescription = CameraUsageReason;
            PlayerSettings.insecureHttpOption = InsecureHttpOption.NotAllowed;

            AssetDatabase.SaveAssets();
            Debug.Log("[IOSPackaging] Đã cấu hình iOS PlayerSettings (IL2CPP, ARM64, iOS 15.0, CameraUsageDescription, ATS HTTPS).");
        }

        [MenuItem("LightSouls/iOS/4. Build iOS Xcode Project (Dev LAN)")]
        public static void BuildIOSXcodeProject()
        {
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.iOS, BuildTarget.iOS))
            {
                EditorUtility.DisplayDialog(
                    "Thiếu iOS Build Support",
                    $"Unity Editor {Application.unityVersion} chưa cài module iOS Build Support.\n\n" +
                    "Mở Unity Hub > Installs > Add modules > chọn iOS Build Support, sau đó khởi động lại Editor và chạy lại bước này.",
                    "Đóng");
                return;
            }

            PrepareIOSPlayerSettings();

            var config = AssetDatabase.LoadAssetAtPath<ProfileApiConfigSO>(ConfigAssetPath);
            if (config != null && (config.BaseUrl.Contains("localhost") || string.IsNullOrEmpty(config.PinnedRootCaSha256)))
            {
                bool proceed = EditorUtility.DisplayDialog(
                    "ProfileApiConfig chưa trỏ LAN",
                    $"BaseUrl hiện tại là '{config.BaseUrl}'. Điện thoại iPhone thật không gọi được localhost.\n" +
                    "Bạn nên chạy '1. Configure LAN HTTPS & Pin Caddy Root CA' trước.\n\nVẫn tiếp tục xuất Xcode?",
                    "Tiếp tục",
                    "Hủy");
                if (!proceed) return;
            }

            string[] scenes = CollectBuildScenes();
            if (scenes.Length == 0)
            {
                throw new InvalidOperationException("[IOSPackaging] Không tìm thấy Scene hợp lệ trong Build Settings.");
            }

            Directory.CreateDirectory(XcodeOutputPath);

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = XcodeOutputPath,
                target = BuildTarget.iOS,
                options = BuildOptions.Development
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            BuildSummary summary = report.summary;
            if (summary.result != BuildResult.Succeeded)
            {
                throw new Exception($"[IOSPackaging] Xuất Xcode thất bại: {summary.result} ({summary.totalErrors} errors).");
            }

            Debug.Log($"[IOSPackaging] Đã xuất Xcode Project tại: {Path.GetFullPath(XcodeOutputPath)} ({summary.totalTime.TotalSeconds:0.1f}s)");
        }

        private static string[] CollectBuildScenes()
        {
            var enabled = EditorBuildSettings.scenes
                .Where(s => s.enabled && !string.IsNullOrEmpty(s.path))
                .Select(s => s.path)
                .ToList();

            if (enabled.Count > 0)
            {
                return enabled.ToArray();
            }

            return ProductionScenes.Where(File.Exists).ToArray();
        }

        public static string DetectLocalLanIpv4()
        {
            string fallback = string.Empty;
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                {
                    continue;
                }

                foreach (UnicastIPAddressInformation addr in ni.GetIPProperties().UnicastAddresses)
                {
                    if (addr.Address.AddressFamily != AddressFamily.InterNetwork)
                    {
                        continue;
                    }

                    string ip = addr.Address.ToString();
                    if (ip.StartsWith("127.") || ip.StartsWith("169.254."))
                    {
                        continue;
                    }

                    if (ni.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase))
                    {
                        return ip;
                    }

                    if (string.IsNullOrEmpty(fallback))
                    {
                        fallback = ip;
                    }
                }
            }

            return fallback;
        }

        private static string ComputePemSha256Hex(string certPath)
        {
            using var cert = new X509Certificate2(certPath);
            using var sha256 = SHA256.Create();
            byte[] hash = sha256.ComputeHash(cert.RawData);
            var sb = new StringBuilder(hash.Length * 2);
            for (int i = 0; i < hash.Length; i++)
            {
                sb.Append(hash[i].ToString("x2"));
            }
            return sb.ToString();
        }

        private static bool TryUpdateEnvTlsSite(string envPath, string lanIp)
        {
            if (!File.Exists(envPath) || string.IsNullOrEmpty(lanIp))
            {
                return false;
            }

            string[] lines = File.ReadAllLines(envPath, Encoding.UTF8);
            bool replaced = false;
            var output = new List<string>(lines.Length + 1);
            for (int i = 0; i < lines.Length; i++)
            {
                string trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("TLS_SITE=", StringComparison.Ordinal))
                {
                    output.Add($"TLS_SITE={lanIp}");
                    replaced = true;
                }
                else
                {
                    output.Add(lines[i]);
                }
            }

            if (!replaced)
            {
                output.Add($"TLS_SITE={lanIp}");
            }

            File.WriteAllLines(envPath, output, new UTF8Encoding(false));
            return true;
        }
    }

    /// <summary>
    /// Tự động bổ sung NSCameraUsageDescription vào Info.plist sau khi xuất Xcode Project cho iOS
    /// mà không cần phụ thuộc assembly UnityEditor.iOS.Xcode.
    /// </summary>
    public sealed class IOSInfoPlistPostprocessor : IPostprocessBuildWithReport
    {
        public int callbackOrder => 100;

        public void OnPostprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.iOS)
            {
                return;
            }

            string plistPath = Path.Combine(report.summary.outputPath, "Info.plist");
            if (!File.Exists(plistPath))
            {
                Debug.LogWarning($"[IOSPackaging] Không tìm thấy Info.plist tại {plistPath}");
                return;
            }

            PatchInfoPlist(plistPath, "Light Souls cần quyền camera cho chế độ Đấu trường AR.");
        }

        public static void PatchInfoPlist(string plistPath, string cameraReason)
        {
            XDocument doc = XDocument.Load(plistPath);
            if (doc.DocumentType != null && string.IsNullOrEmpty(doc.DocumentType.InternalSubset))
            {
                // .NET XDocument đọc DTD với InternalSubset = "" và ghi thành []>, làm Xcode/plutil lỗi.
                doc.DocumentType.InternalSubset = null;
            }

            XElement dict = doc.Root?.Element("dict");
            if (dict == null)
            {
                return;
            }

            SetPlistString(dict, "NSCameraUsageDescription", cameraReason);
            SetPlistBool(dict, "ITSAppUsesNonExemptEncryption", false);
            using (var ms = new MemoryStream())
            {
                doc.Save(ms);
                string xml = Encoding.UTF8.GetString(ms.ToArray()).Replace("PropertyList-1.0.dtd\"[]>", "PropertyList-1.0.dtd\">");
                File.WriteAllText(plistPath, xml, new UTF8Encoding(false));
            }
            Debug.Log("[IOSPackaging] Đã cập nhật NSCameraUsageDescription & ITSAppUsesNonExemptEncryption trong Info.plist.");
        }

        private static void SetPlistString(XElement dict, string key, string value)
        {
            XElement valueNode = FindOrCreateKey(dict, key, "string");
            valueNode.Value = value;
        }

        private static void SetPlistBool(XElement dict, string key, bool value)
        {
            XElement existingKey = dict.Elements("key").FirstOrDefault(k => k.Value == key);
            string tag = value ? "true" : "false";
            if (existingKey != null && existingKey.NextNode is XElement next)
            {
                next.ReplaceWith(new XElement(tag));
                return;
            }

            dict.Add(new XElement("key", key), new XElement(tag));
        }

        private static XElement FindOrCreateKey(XElement dict, string key, string valueTag)
        {
            XElement existingKey = dict.Elements("key").FirstOrDefault(k => k.Value == key);
            if (existingKey != null && existingKey.NextNode is XElement next)
            {
                return next;
            }

            var valueElement = new XElement(valueTag);
            dict.Add(new XElement("key", key), valueElement);
            return valueElement;
        }
    }
}
