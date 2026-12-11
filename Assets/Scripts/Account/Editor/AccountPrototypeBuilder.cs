using System.IO;
using LightSouls.Account.UI;
using LightSouls.Common;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace LightSouls.Account.Editor
{
    /// <summary>
    /// Tạo sẵn cấu hình ProfileApiConfig, các prefab UI_Account*, Scene AccountTest
    /// và gắn nút Tài khoản vào MainMenu theo đúng quy ước (Canvas sort order 8/22, SafeAreaFitter, >= 96 px).
    /// </summary>
    public static class AccountPrototypeBuilder
    {
        private const string ConfigFolder = "Assets/ScriptableObjects/Account/Resources";
        private const string ConfigPath = ConfigFolder + "/ProfileApiConfig.asset";
        private const string PrefabFolder = "Assets/Prefabs/Account";
        private const string BadgePrefabFolder = PrefabFolder + "/Resources";
        private const string PanelPrefabPath = PrefabFolder + "/UI_AccountPanel.prefab";
        private const string EntryPrefabPath = PrefabFolder + "/UI_AccountEntryButton.prefab";
        private const string BadgePrefabPath = BadgePrefabFolder + "/UI_AccountSyncBadge.prefab";
        private const string AccountTestSceneFolder = "Assets/Scenes/AccountTest";
        private const string AccountTestScenePath = "Assets/Scenes/AccountTest.unity";
        private const string MainMenuScenePath = "Assets/Scenes/MainMenu.unity";
        private const string DefaultTmpFontPath = "Assets/TextMesh Pro/Resources/Fonts & Materials/LiberationSans SDF.asset";

        [MenuItem("LightSouls/Account/Build Account Prefabs & AccountTest Scene")]
        public static void BuildAll()
        {
            if (EditorApplication.isPlaying)
            {
                Debug.LogWarning("[AccountPrototypeBuilder] Vui lòng tắt Play Mode trước khi chạy Builder.");
                return;
            }

            EnsureFolder(ConfigFolder);
            EnsureFolder(PrefabFolder);
            EnsureFolder(BadgePrefabFolder);
            EnsureFolder(AccountTestSceneFolder);

            TMP_FontAsset font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(DefaultTmpFontPath);
            ProfileApiConfigSO config = CreateOrLoadConfig();
            AccountPanelUI panelPrefab = BuildAccountPanelPrefab(font);
            BuildSyncBadgePrefab(font);
            BuildEntryButtonPrefab(font, panelPrefab);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            BuildAccountTestScene();
            AddAccountToMainMenu();

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log($"[AccountPrototypeBuilder] Đã tạo xong config ({config.BaseUrl}), 3 prefab Account, AccountTest và cập nhật MainMenu.");
        }

        private static ProfileApiConfigSO CreateOrLoadConfig()
        {
            var existing = AssetDatabase.LoadAssetAtPath<ProfileApiConfigSO>(ConfigPath);
            if (existing != null)
            {
                return existing;
            }

            var cfg = ScriptableObject.CreateInstance<ProfileApiConfigSO>();
            AssetDatabase.CreateAsset(cfg, ConfigPath);
            EditorUtility.SetDirty(cfg);
            return cfg;
        }

        private static AccountPanelUI BuildAccountPanelPrefab(TMP_FontAsset font)
        {
            string path = PrefabFolder + "/UI_AccountPanel.prefab";

            var root = new GameObject("UI_AccountPanel");
            var canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 8;

            var scaler = root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            root.AddComponent<GraphicRaycaster>();

            var panelUi = root.AddComponent<AccountPanelUI>();

            // SafeArea container
            var safeArea = CreateRect("SafeArea", root.transform);
            StretchFull(safeArea);
            safeArea.gameObject.AddComponent<SafeAreaFitter>();

            // Dimmed backdrop + Window
            var panelRoot = CreateRect("Panel_Backdrop", safeArea);
            StretchFull(panelRoot);
            var backdropImg = panelRoot.gameObject.AddComponent<Image>();
            backdropImg.color = new Color(0.03f, 0.04f, 0.07f, 0.82f);

            var window = CreateRect("Window_Card", panelRoot);
            window.anchorMin = new Vector2(0.5f, 0.5f);
            window.anchorMax = new Vector2(0.5f, 0.5f);
            window.sizeDelta = new Vector2(920f, 820f);
            var windowImg = window.gameObject.AddComponent<Image>();
            windowImg.color = new Color(0.09f, 0.11f, 0.16f, 0.98f);

            // Header
            var titleText = CreateLabel("Title", window, font, "ĐĂNG NHẬP", 36, TextAlignmentOptions.Center,
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -52f), new Vector2(650f, 60f));
            titleText.fontStyle = FontStyles.Bold;

            var closeButton = CreateButton("Button_Close", window, font, "X", 32,
                new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-68f, -58f), new Vector2(96f, 96f),
                new Color(0.45f, 0.16f, 0.18f, 1f));

            // Status & Retry row
            var statusText = CreateLabel("Text_Status", window, font, string.Empty, 24, TextAlignmentOptions.Center,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-90f, 62f), new Vector2(620f, 68f));

            var retryButton = CreateButton("Button_Retry", window, font, "THỬ LẠI", 24,
                new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-125f, 62f), new Vector2(180f, 96f),
                new Color(0.62f, 0.42f, 0.14f, 1f));
            retryButton.gameObject.SetActive(false);

            // View 1: Login
            var loginView = CreateRect("View_Login", window);
            StretchWithPadding(loginView, 60f, 120f, 60f, 130f);

            var loginUser = CreateInputField("Input_LoginUsername", loginView, font, "Tên đăng nhập...",
                new Vector2(0f, 145f), new Vector2(660f, 96f), false);
            var loginPass = CreateInputField("Input_LoginPassword", loginView, font, "Mật khẩu...",
                new Vector2(0f, 25f), new Vector2(660f, 96f), true);

            var loginSubmit = CreateButton("Button_LoginSubmit", loginView, font, "ĐĂNG NHẬP", 28,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, -105f), new Vector2(420f, 96f),
                new Color(0.18f, 0.44f, 0.28f, 1f));
            var goToRegister = CreateButton("Button_GoToRegister", loginView, font, "Chưa có tài khoản? Đăng ký", 24,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, -215f), new Vector2(480f, 96f),
                new Color(0.20f, 0.26f, 0.38f, 1f));

            // View 2: Register
            var registerView = CreateRect("View_Register", window);
            StretchWithPadding(registerView, 60f, 105f, 60f, 120f);
            registerView.gameObject.SetActive(false);

            var regUser = CreateInputField("Input_RegUsername", registerView, font, "Tên đăng nhập (3-32 ký tự)...",
                new Vector2(0f, 215f), new Vector2(660f, 82f), false);
            var regName = CreateInputField("Input_RegDisplayName", registerView, font, "Tên hiển thị...",
                new Vector2(0f, 120f), new Vector2(660f, 82f), false);
            var regPass = CreateInputField("Input_RegPassword", registerView, font, "Mật khẩu (>= 8 ký tự)...",
                new Vector2(0f, 25f), new Vector2(660f, 82f), true);
            var regConfirm = CreateInputField("Input_RegConfirm", registerView, font, "Nhập lại mật khẩu...",
                new Vector2(0f, -70f), new Vector2(660f, 82f), true);

            var regSubmit = CreateButton("Button_RegisterSubmit", registerView, font, "TẠO TÀI KHOẢN", 26,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-175f, -185f), new Vector2(320f, 96f),
                new Color(0.18f, 0.44f, 0.28f, 1f));
            var goToLogin = CreateButton("Button_GoToLogin", registerView, font, "Đã có tài khoản", 24,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(175f, -185f), new Vector2(320f, 96f),
                new Color(0.20f, 0.26f, 0.38f, 1f));

            // View 3: Profile
            var profileView = CreateRect("View_Profile", window);
            StretchWithPadding(profileView, 60f, 110f, 60f, 130f);
            profileView.gameObject.SetActive(false);

            var profDisplayName = CreateLabel("Text_DisplayName", profileView, font, "Tên hiển thị", 32, TextAlignmentOptions.Center,
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -25f), new Vector2(700f, 44f));
            profDisplayName.fontStyle = FontStyles.Bold;
            var profUsername = CreateLabel("Text_Username", profileView, font, "@username", 22, TextAlignmentOptions.Center,
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -68f), new Vector2(700f, 34f));
            profUsername.color = new Color(0.68f, 0.78f, 0.92f);

            var runsVal = CreateStatRow("Row_Runs", profileView, font, "Lượt đã kết thúc", new Vector2(0f, 75f));
            var dungeonsVal = CreateStatRow("Row_Dungeons", profileView, font, "Hầm ngục đã vào", new Vector2(0f, 20f));
            var roomsVal = CreateStatRow("Row_Rooms", profileView, font, "Phòng chiến đấu đã dọn", new Vector2(0f, -35f));
            var bossesVal = CreateStatRow("Row_Bosses", profileView, font, "Boss đã hạ", new Vector2(0f, -90f));

            var updatedAt = CreateLabel("Text_UpdatedAt", profileView, font, "Cập nhật: Chưa có dữ liệu", 22, TextAlignmentOptions.Center,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, -145f), new Vector2(700f, 36f));

            var refreshBtn = CreateButton("Button_RefreshProfile", profileView, font, "TẢI LẠI", 26,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-170f, 48f), new Vector2(300f, 96f),
                new Color(0.20f, 0.38f, 0.58f, 1f));
            var logoutBtn = CreateButton("Button_Logout", profileView, font, "ĐĂNG XUẤT", 26,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(170f, 48f), new Vector2(300f, 96f),
                new Color(0.52f, 0.18f, 0.18f, 1f));

            // Wire SerializedObject
            var so = new SerializedObject(panelUi);
            so.FindProperty("panelRoot").objectReferenceValue = panelRoot.gameObject;
            so.FindProperty("titleText").objectReferenceValue = titleText;
            so.FindProperty("closeButton").objectReferenceValue = closeButton;
            so.FindProperty("statusText").objectReferenceValue = statusText;
            so.FindProperty("retryButton").objectReferenceValue = retryButton;

            so.FindProperty("loginView").objectReferenceValue = loginView.gameObject;
            so.FindProperty("loginUsernameInput").objectReferenceValue = loginUser;
            so.FindProperty("loginPasswordInput").objectReferenceValue = loginPass;
            so.FindProperty("loginSubmitButton").objectReferenceValue = loginSubmit;
            so.FindProperty("goToRegisterButton").objectReferenceValue = goToRegister;

            so.FindProperty("registerView").objectReferenceValue = registerView.gameObject;
            so.FindProperty("registerUsernameInput").objectReferenceValue = regUser;
            so.FindProperty("registerDisplayNameInput").objectReferenceValue = regName;
            so.FindProperty("registerPasswordInput").objectReferenceValue = regPass;
            so.FindProperty("registerConfirmPasswordInput").objectReferenceValue = regConfirm;
            so.FindProperty("registerSubmitButton").objectReferenceValue = regSubmit;
            so.FindProperty("goToLoginButton").objectReferenceValue = goToLogin;

            so.FindProperty("profileView").objectReferenceValue = profileView.gameObject;
            so.FindProperty("profileDisplayNameText").objectReferenceValue = profDisplayName;
            so.FindProperty("profileUsernameText").objectReferenceValue = profUsername;
            so.FindProperty("runsCompletedText").objectReferenceValue = runsVal;
            so.FindProperty("dungeonsEnteredText").objectReferenceValue = dungeonsVal;
            so.FindProperty("combatRoomsClearedText").objectReferenceValue = roomsVal;
            so.FindProperty("bossesDefeatedText").objectReferenceValue = bossesVal;
            so.FindProperty("updatedAtText").objectReferenceValue = updatedAt;
            so.FindProperty("refreshProfileButton").objectReferenceValue = refreshBtn;
            so.FindProperty("logoutButton").objectReferenceValue = logoutBtn;
            so.ApplyModifiedPropertiesWithoutUndo();

            var prefabGo = PrefabUtility.SaveAsPrefabAsset(root, path);
            Object.DestroyImmediate(root);
            return prefabGo.GetComponent<AccountPanelUI>();
        }

        private static AccountSyncBadgeUI BuildSyncBadgePrefab(TMP_FontAsset font)
        {
            string path = BadgePrefabFolder + "/UI_AccountSyncBadge.prefab";

            var root = new GameObject("UI_AccountSyncBadge");
            var canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 22;

            var scaler = root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            var badgeUi = root.AddComponent<AccountSyncBadgeUI>();

            var safeArea = CreateRect("SafeArea", root.transform);
            StretchFull(safeArea);
            safeArea.gameObject.AddComponent<SafeAreaFitter>();

            var badgeRoot = CreateRect("Badge_Root", safeArea);
            badgeRoot.anchorMin = new Vector2(0.5f, 1f);
            badgeRoot.anchorMax = new Vector2(0.5f, 1f);
            badgeRoot.anchoredPosition = new Vector2(0f, -44f);
            badgeRoot.sizeDelta = new Vector2(460f, 56f);
            var bg = badgeRoot.gameObject.AddComponent<Image>();
            bg.color = new Color(0.14f, 0.24f, 0.42f, 0.94f);
            bg.raycastTarget = false;

            var msg = CreateLabel("Text_Message", badgeRoot, font, "Đang lưu thống kê…", 24, TextAlignmentOptions.Center,
                new Vector2(0f, 0f), new Vector2(1f, 1f), Vector2.zero, Vector2.zero);
            msg.raycastTarget = false;

            var so = new SerializedObject(badgeUi);
            so.FindProperty("badgeRoot").objectReferenceValue = badgeRoot.gameObject;
            so.FindProperty("backgroundImage").objectReferenceValue = bg;
            so.FindProperty("messageText").objectReferenceValue = msg;
            so.ApplyModifiedPropertiesWithoutUndo();

            var prefabGo = PrefabUtility.SaveAsPrefabAsset(root, path);
            Object.DestroyImmediate(root);
            return prefabGo.GetComponent<AccountSyncBadgeUI>();
        }

        private static AccountEntryButton BuildEntryButtonPrefab(TMP_FontAsset font, AccountPanelUI panelPrefab)
        {
            string path = PrefabFolder + "/UI_AccountEntryButton.prefab";

            var root = new GameObject("UI_AccountEntryButton");
            var canvas = root.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 5;

            var scaler = root.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            root.AddComponent<GraphicRaycaster>();

            var entry = root.AddComponent<AccountEntryButton>();

            var safeArea = CreateRect("SafeArea", root.transform);
            StretchFull(safeArea);
            safeArea.gameObject.AddComponent<SafeAreaFitter>();

            var container = CreateRect("Container_AccountEntry", safeArea);
            container.anchorMin = new Vector2(1f, 1f);
            container.anchorMax = new Vector2(1f, 1f);
            container.anchoredPosition = new Vector2(-180f, -86f);
            container.sizeDelta = new Vector2(300f, 148f);

            var btn = CreateButton("Button_Account", container, font, "TÀI KHOẢN", 26,
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -48f), new Vector2(280f, 96f),
                new Color(0.18f, 0.28f, 0.44f, 0.96f));

            var greeting = CreateLabel("Text_Greeting", container, font, "Chưa đăng nhập", 22, TextAlignmentOptions.Center,
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 20f), new Vector2(300f, 36f));
            greeting.color = new Color(0.92f, 0.94f, 0.98f);

            var so = new SerializedObject(entry);
            so.FindProperty("accountButton").objectReferenceValue = btn;
            so.FindProperty("greetingText").objectReferenceValue = greeting;
            so.FindProperty("accountPanelPrefab").objectReferenceValue = panelPrefab;
            so.ApplyModifiedPropertiesWithoutUndo();

            var prefabGo = PrefabUtility.SaveAsPrefabAsset(root, path);
            Object.DestroyImmediate(root);
            return prefabGo.GetComponent<AccountEntryButton>();
        }

        private static void BuildAccountTestScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            if (Object.FindAnyObjectByType<EventSystem>() == null)
            {
                var es = new GameObject("EventSystem");
                es.AddComponent<EventSystem>();
                es.AddComponent<InputSystemUIInputModule>();
            }

            var panelAsset = AssetDatabase.LoadAssetAtPath<GameObject>(PanelPrefabPath);
            var entryAsset = AssetDatabase.LoadAssetAtPath<GameObject>(EntryPrefabPath);

            var panelInstance = panelAsset != null ? PrefabUtility.InstantiatePrefab(panelAsset) as GameObject : null;
            var entryInstance = entryAsset != null ? PrefabUtility.InstantiatePrefab(entryAsset) as GameObject : null;
            if (panelInstance != null)
            {
                var panelComp = panelInstance.GetComponent<AccountPanelUI>();
                if (panelComp != null)
                {
                    var panelSo = new SerializedObject(panelComp);
                    panelSo.FindProperty("openOnStart").boolValue = true;
                    panelSo.ApplyModifiedPropertiesWithoutUndo();
                }

                if (entryInstance != null)
                {
                    var entryComp = entryInstance.GetComponent<AccountEntryButton>();
                    var so = new SerializedObject(entryComp);
                    so.FindProperty("accountPanel").objectReferenceValue = panelComp;
                    so.ApplyModifiedPropertiesWithoutUndo();
                }
            }

            EditorSceneManager.SaveScene(scene, AccountTestScenePath);
        }

        private static void AddAccountToMainMenu()
        {
            if (!File.Exists(MainMenuScenePath))
            {
                Debug.LogWarning($"[AccountPrototypeBuilder] Không tìm thấy {MainMenuScenePath}");
                return;
            }

            var panelAsset = AssetDatabase.LoadAssetAtPath<GameObject>(PanelPrefabPath);
            var entryAsset = AssetDatabase.LoadAssetAtPath<GameObject>(EntryPrefabPath);

            var scene = EditorSceneManager.OpenScene(MainMenuScenePath, OpenSceneMode.Single);

            var existingEntry = Object.FindAnyObjectByType<AccountEntryButton>(FindObjectsInactive.Include);
            var existingPanel = Object.FindAnyObjectByType<AccountPanelUI>(FindObjectsInactive.Include);

            if (existingPanel == null && panelAsset != null)
            {
                var panelGo = PrefabUtility.InstantiatePrefab(panelAsset) as GameObject;
                if (panelGo != null)
                {
                    existingPanel = panelGo.GetComponent<AccountPanelUI>();
                }
            }

            if (existingEntry == null && entryAsset != null)
            {
                var entryGo = PrefabUtility.InstantiatePrefab(entryAsset) as GameObject;
                if (entryGo != null)
                {
                    existingEntry = entryGo.GetComponent<AccountEntryButton>();
                }
            }

            if (existingEntry != null && existingPanel != null)
            {
                var so = new SerializedObject(existingEntry);
                so.FindProperty("accountPanel").objectReferenceValue = existingPanel;
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            EditorSceneManager.SaveScene(scene);
        }

        private static RectTransform CreateRect(string name, Transform parent)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go.AddComponent<RectTransform>();
        }

        private static void StretchFull(RectTransform rt)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }

        private static void StretchWithPadding(RectTransform rt, float left, float top, float right, float bottom)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
        }

        private static TMP_Text CreateLabel(
            string name,
            Transform parent,
            TMP_FontAsset font,
            string text,
            float fontSize,
            TextAlignmentOptions alignment,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 anchoredPos,
            Vector2 sizeDelta)
        {
            var rt = CreateRect(name, parent);
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = sizeDelta;

            var tmp = rt.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.font = font;
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.alignment = alignment;
            tmp.color = Color.white;
            return tmp;
        }

        private static Button CreateButton(
            string name,
            Transform parent,
            TMP_FontAsset font,
            string label,
            float fontSize,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 anchoredPos,
            Vector2 sizeDelta,
            Color bgColor)
        {
            var rt = CreateRect(name, parent);
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = sizeDelta;

            var img = rt.gameObject.AddComponent<Image>();
            img.color = bgColor;

            var btn = rt.gameObject.AddComponent<Button>();
            btn.targetGraphic = img;

            var tmp = CreateLabel("Label", rt, font, label, fontSize, TextAlignmentOptions.Center,
                Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            tmp.fontStyle = FontStyles.Bold;
            return btn;
        }

        private static TMP_InputField CreateInputField(
            string name,
            Transform parent,
            TMP_FontAsset font,
            string placeholder,
            Vector2 anchoredPos,
            Vector2 sizeDelta,
            bool isPassword)
        {
            var rt = CreateRect(name, parent);
            rt.anchorMin = new Vector2(0.5f, 0.5f);
            rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = sizeDelta;

            var bg = rt.gameObject.AddComponent<Image>();
            bg.color = new Color(0.15f, 0.18f, 0.25f, 1f);

            var textArea = CreateRect("Text Area", rt);
            StretchWithPadding(textArea, 20f, 10f, 20f, 10f);
            textArea.gameObject.AddComponent<RectMask2D>();

            var ph = CreateLabel("Placeholder", textArea, font, placeholder, 24, TextAlignmentOptions.MidlineLeft,
                Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            ph.color = new Color(0.55f, 0.60f, 0.68f, 0.8f);
            ph.raycastTarget = false;

            var txt = CreateLabel("Text", textArea, font, string.Empty, 26, TextAlignmentOptions.MidlineLeft,
                Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            txt.color = Color.white;

            var input = rt.gameObject.AddComponent<TMP_InputField>();
            input.targetGraphic = bg;
            input.textViewport = textArea;
            input.textComponent = txt;
            input.placeholder = ph;
            input.fontAsset = font;
            input.pointSize = 26;
            input.contentType = isPassword ? TMP_InputField.ContentType.Password : TMP_InputField.ContentType.Standard;
            return input;
        }

        private static TMP_Text CreateStatRow(string name, Transform parent, TMP_FontAsset font, string label, Vector2 anchoredPos)
        {
            var row = CreateRect(name, parent);
            row.anchorMin = new Vector2(0.5f, 0.5f);
            row.anchorMax = new Vector2(0.5f, 0.5f);
            row.anchoredPosition = anchoredPos;
            row.sizeDelta = new Vector2(680f, 44f);

            var lbl = CreateLabel("Label", row, font, label, 26, TextAlignmentOptions.MidlineLeft,
                new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(230f, 0f), new Vector2(460f, 44f));
            lbl.color = new Color(0.82f, 0.86f, 0.94f);

            var val = CreateLabel("Value", row, font, "0", 28, TextAlignmentOptions.MidlineRight,
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-90f, 0f), new Vector2(180f, 44f));
            val.fontStyle = FontStyles.Bold;
            val.color = new Color(0.38f, 0.92f, 0.68f);
            return val;
        }

        private static void EnsureFolder(string assetPath)
        {
            if (AssetDatabase.IsValidFolder(assetPath))
            {
                return;
            }

            string[] parts = assetPath.Split('/');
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
