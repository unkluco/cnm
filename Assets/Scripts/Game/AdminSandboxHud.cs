using System;
using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Inventory;
using LightSouls.Combat.Items;
using LightSouls.Combat.UI;
using LightSouls.Combat.Weapons;
using LightSouls.Common;
using LightSouls.UI;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace LightSouls.Game
{
    /// <summary>
    /// Giao diện Sandbox cho tài khoản Admin offline (phong cách trượt trái kiểu Tập Tự Do MLBB).
    /// Tự khởi tạo DontDestroyOnLoad, thay đổi bộ nút linh hoạt giữa Lobby, Game và ARArena,
    /// giữ game chạy trực tiếp khi mở bảng và hỗ trợ cuộn dọc để không che HUD.
    /// </summary>
    public sealed class AdminSandboxHud : MonoBehaviour
    {
        private sealed class ToggleBinding
        {
            public Func<bool> Getter;
            public Image Background;
            public Outline Border;
            public Text Label;
            public bool HasState;
            public bool LastActive;
        }

        private static readonly Color ActiveBg = new Color32(118, 82, 34, 245);
        private static readonly Color InactiveBg = new Color32(42, 49, 62, 242);
        private static readonly Color ActiveBorder = new Color32(255, 214, 102, 255);
        private static readonly Color InactiveBorder = new Color32(92, 82, 68, 220);

        private static AdminSandboxHud instance;
        private static Sprite wrenchSprite;
        private static Font uiFont;

        private Canvas canvas;
        private GameObject wrenchButtonGo;
        private Image wrenchButtonBg;
        private Outline wrenchButtonBorder;
        private GameObject drawerRoot;
        private Text headerTitleText;
        private ScrollRect scrollRect;
        private RectTransform contentRoot;
        private GameObject weaponListContainer;
        private Text weaponPickerHeaderLabel;

        private readonly List<ToggleBinding> toggleBindings = new List<ToggleBinding>();
        private Text arModeButtonLabel;
        private string cachedSceneName = string.Empty;
        private string builtSceneName = string.Empty;
        private bool drawerOpen;
        private bool weaponPickerOpen;
        private bool hasVisualState;
        private bool lastShowDrawer;
        private bool hasArModeLabelState;
        private bool lastArBossMode;

        private PlayerController cachedPlayer;
        private GameBootstrap cachedGameBootstrap;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            instance = null;
            wrenchSprite = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureInstance()
        {
            if (instance != null) return;
            var go = new GameObject("UI_AdminSandboxHud");
            instance = go.AddComponent<AdminSandboxHud>();
            DontDestroyOnLoad(go);
        }

        private void Awake()
        {
            if (instance != null && instance != this)
            {
                Destroy(gameObject);
                return;
            }

            instance = this;
            DontDestroyOnLoad(gameObject);
            BuildRootCanvas();

            AdminSandboxState.Changed += HandleSandboxStateChanged;
            SceneManager.activeSceneChanged += HandleActiveSceneChanged;
        }

        private void Start()
        {
            cachedSceneName = SceneManager.GetActiveScene().name;
            RebuildForScene(cachedSceneName);
            RefreshVisibilityAndVisuals();
        }

        private void OnDestroy()
        {
            if (instance == this)
            {
                AdminSandboxState.Changed -= HandleSandboxStateChanged;
                SceneManager.activeSceneChanged -= HandleActiveSceneChanged;
                instance = null;
            }
        }

        private void Update()
        {
            RefreshVisibilityAndVisuals();
        }

        private void HandleSandboxStateChanged()
        {
            if (!AdminSandboxState.IsAdminActive)
            {
                drawerOpen = false;
                weaponPickerOpen = false;
            }
            RefreshVisibilityAndVisuals();
        }

        private void HandleActiveSceneChanged(Scene _, Scene next)
        {
            cachedSceneName = next.name ?? string.Empty;
            cachedPlayer = null;
            cachedGameBootstrap = null;
            drawerOpen = false;
            weaponPickerOpen = false;
            RebuildForScene(cachedSceneName);
            RefreshVisibilityAndVisuals();
        }

        private static bool IsGameplayScene(string sceneName)
        {
            return string.Equals(sceneName, SceneNames.Lobby, StringComparison.OrdinalIgnoreCase)
                || string.Equals(sceneName, SceneNames.Game, StringComparison.OrdinalIgnoreCase)
                || string.Equals(sceneName, SceneNames.ARArena, StringComparison.OrdinalIgnoreCase);
        }

        private void RefreshVisibilityAndVisuals()
        {
            string sceneName = cachedSceneName;
            bool modalOpen = BackButtonStack.HasOpenPanel;
            bool showWrench = AdminSandboxState.IsAdminActive && IsGameplayScene(sceneName) && !modalOpen;

            if (!showWrench && drawerOpen)
            {
                drawerOpen = false;
            }

            if (wrenchButtonGo != null && wrenchButtonGo.activeSelf != showWrench)
            {
                wrenchButtonGo.SetActive(showWrench);
            }

            bool showDrawer = showWrench && drawerOpen;
            if (drawerRoot != null && drawerRoot.activeSelf != showDrawer)
            {
                drawerRoot.SetActive(showDrawer);
            }

            if (!hasVisualState || lastShowDrawer != showDrawer)
            {
                hasVisualState = true;
                lastShowDrawer = showDrawer;
                if (wrenchButtonBg != null)
                {
                    wrenchButtonBg.color = showDrawer ? DarkFantasyTheme.Selected : DarkFantasyTheme.Panel;
                }
                if (wrenchButtonBorder != null)
                {
                    wrenchButtonBorder.effectColor = showDrawer ? ActiveBorder : DarkFantasyTheme.Bronze;
                }
            }

            if (!showDrawer) return;

            for (int i = 0; i < toggleBindings.Count; i++)
            {
                var binding = toggleBindings[i];
                bool active = binding.Getter != null && binding.Getter();
                if (binding.HasState && binding.LastActive == active)
                {
                    continue;
                }
                binding.HasState = true;
                binding.LastActive = active;
                if (binding.Background != null)
                {
                    binding.Background.color = active ? ActiveBg : InactiveBg;
                }
                if (binding.Border != null)
                {
                    binding.Border.effectColor = active ? ActiveBorder : InactiveBorder;
                }
                if (binding.Label != null)
                {
                    binding.Label.color = active ? DarkFantasyTheme.Gold : DarkFantasyTheme.Ivory;
                }
            }

            if (arModeButtonLabel != null)
            {
                var ar = SandboxARRegistry.Current;
                bool isBossMode = ar != null && ar.IsBossMode;
                if (!hasArModeLabelState || lastArBossMode != isBossMode)
                {
                    hasArModeLabelState = true;
                    lastArBossMode = isBossMode;
                    arModeButtonLabel.text = isBossMode ? "Đổi: Quái" : "Đổi: Boss";
                }
            }
        }

        private void BuildRootCanvas()
        {
            var canvasGo = new GameObject("Canvas_AdminSandbox", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 19;

            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            var safeGo = new GameObject("SafeArea", typeof(RectTransform), typeof(SafeAreaFitter));
            safeGo.transform.SetParent(canvasGo.transform, false);
            var safeRect = (RectTransform)safeGo.transform;
            StretchFull(safeRect);

            BuildWrenchButton(safeRect);
            BuildDrawer(safeRect);
        }

        private void BuildWrenchButton(RectTransform safeRect)
        {
            wrenchButtonGo = new GameObject("Btn_AdminSandbox", typeof(RectTransform), typeof(Image), typeof(Button), typeof(Outline));
            wrenchButtonGo.transform.SetParent(safeRect, false);

            var rt = (RectTransform)wrenchButtonGo.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
            rt.anchoredPosition = new Vector2(35f, -178f);
            rt.sizeDelta = new Vector2(86f, 86f);

            wrenchButtonBg = wrenchButtonGo.GetComponent<Image>();
            wrenchButtonBg.raycastTarget = true;

            wrenchButtonBorder = wrenchButtonGo.GetComponent<Outline>();
            wrenchButtonBorder.effectColor = DarkFantasyTheme.Bronze;
            wrenchButtonBorder.effectDistance = new Vector2(2f, -2f);

            var btn = wrenchButtonGo.GetComponent<Button>();
            btn.targetGraphic = wrenchButtonBg;
            DarkFantasyTheme.FrameButton(btn, DarkFantasyTheme.Panel, circular: true);
            btn.onClick.AddListener(ToggleDrawer);

            var iconGo = new GameObject("WrenchIcon", typeof(RectTransform), typeof(Image));
            iconGo.transform.SetParent(wrenchButtonGo.transform, false);
            var iconRt = (RectTransform)iconGo.transform;
            iconRt.anchorMin = iconRt.anchorMax = iconRt.pivot = new Vector2(0.5f, 0.5f);
            iconRt.sizeDelta = new Vector2(52f, 52f);

            var iconImg = iconGo.GetComponent<Image>();
            iconImg.sprite = GetWrenchSprite();
            iconImg.color = DarkFantasyTheme.Gold;
            iconImg.raycastTarget = false;

            wrenchButtonGo.SetActive(false);
        }

        private void BuildDrawer(RectTransform safeRect)
        {
            drawerRoot = new GameObject("Drawer_AdminSandbox", typeof(RectTransform));
            drawerRoot.transform.SetParent(safeRect, false);
            var rootRt = (RectTransform)drawerRoot.transform;
            StretchFull(rootRt);

            // Chạm vùng trống bên phải để đóng nhanh, đồng thời vẫn thấy quái/đấu trường bên phải phản ứng trực tiếp.
            var backdropGo = new GameObject("Backdrop_Close", typeof(RectTransform), typeof(Image), typeof(Button));
            backdropGo.transform.SetParent(rootRt, false);
            var bdRt = (RectTransform)backdropGo.transform;
            bdRt.anchorMin = new Vector2(0.54f, 0f);
            bdRt.anchorMax = new Vector2(1f, 1f);
            bdRt.offsetMin = Vector2.zero;
            bdRt.offsetMax = Vector2.zero;
            var bdImg = backdropGo.GetComponent<Image>();
            bdImg.color = new Color(0f, 0f, 0f, 0.14f);
            bdImg.raycastTarget = true;
            backdropGo.GetComponent<Button>().onClick.AddListener(() => SetDrawerOpen(false));

            var panelGo = new GameObject("Panel_LeftDrawer", typeof(RectTransform), typeof(Image), typeof(Outline));
            panelGo.transform.SetParent(rootRt, false);
            var panelRt = (RectTransform)panelGo.transform;
            panelRt.anchorMin = new Vector2(0f, 0f);
            panelRt.anchorMax = new Vector2(0.54f, 1f);
            panelRt.offsetMin = new Vector2(14f, 14f);
            panelRt.offsetMax = new Vector2(0f, -14f);

            var panelImg = panelGo.GetComponent<Image>();
            panelImg.color = DarkFantasyTheme.Ink;
            panelImg.raycastTarget = true;
            DarkFantasyTheme.FramePanel(panelImg, DarkFantasyTheme.Ink);

            var panelBorder = panelGo.GetComponent<Outline>();
            panelBorder.effectColor = DarkFantasyTheme.Bronze;
            panelBorder.effectDistance = new Vector2(2f, -2f);

            // Header
            var headerGo = new GameObject("Header", typeof(RectTransform), typeof(Image));
            headerGo.transform.SetParent(panelRt, false);
            var headerRt = (RectTransform)headerGo.transform;
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.anchoredPosition = Vector2.zero;
            headerRt.sizeDelta = new Vector2(0f, 70f);
            var headerImg = headerGo.GetComponent<Image>();
            headerImg.color = DarkFantasyTheme.Panel;
            headerImg.raycastTarget = false;

            headerTitleText = CreateLabel(headerRt, "Title", "SANDBOX", 28, DarkFantasyTheme.Gold, TextAnchor.MiddleLeft, bold: true);
            var titleRt = (RectTransform)headerTitleText.transform;
            titleRt.anchorMin = new Vector2(0f, 0f);
            titleRt.anchorMax = new Vector2(1f, 1f);
            titleRt.offsetMin = new Vector2(24f, 4f);
            titleRt.offsetMax = new Vector2(-96f, -4f);

            var closeGo = new GameObject("Btn_Close", typeof(RectTransform), typeof(Image), typeof(Button), typeof(Outline));
            closeGo.transform.SetParent(headerRt, false);
            var closeRt = (RectTransform)closeGo.transform;
            closeRt.anchorMin = closeRt.anchorMax = closeRt.pivot = new Vector2(1f, 0.5f);
            closeRt.anchoredPosition = new Vector2(-14f, 0f);
            closeRt.sizeDelta = new Vector2(68f, 50f);
            var closeImg = closeGo.GetComponent<Image>();
            closeImg.color = DarkFantasyTheme.Danger;
            closeImg.raycastTarget = true;
            closeGo.GetComponent<Outline>().effectColor = DarkFantasyTheme.Bronze;
            var closeBtn = closeGo.GetComponent<Button>();
            closeBtn.targetGraphic = closeImg;
            DarkFantasyTheme.FrameButton(closeBtn, DarkFantasyTheme.Danger);
            closeBtn.onClick.AddListener(() => SetDrawerOpen(false));
            var closeTxt = CreateLabel(closeRt, "Label", "✕", 26, DarkFantasyTheme.Ivory, TextAnchor.MiddleCenter, bold: true);
            StretchFull((RectTransform)closeTxt.transform);

            // ScrollView
            var scrollGo = new GameObject("ScrollView", typeof(RectTransform), typeof(ScrollRect));
            scrollGo.transform.SetParent(panelRt, false);
            var scrollRt = (RectTransform)scrollGo.transform;
            scrollRt.anchorMin = Vector2.zero;
            scrollRt.anchorMax = Vector2.one;
            scrollRt.offsetMin = new Vector2(12f, 12f);
            scrollRt.offsetMax = new Vector2(-12f, -78f);

            scrollRect = scrollGo.GetComponent<ScrollRect>();
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = ScrollRect.MovementType.Clamped;
            scrollRect.scrollSensitivity = 36f;

            var viewportGo = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(RectMask2D));
            viewportGo.transform.SetParent(scrollRt, false);
            var viewportRt = (RectTransform)viewportGo.transform;
            StretchFull(viewportRt);
            var vpImg = viewportGo.GetComponent<Image>();
            vpImg.color = Color.clear;
            vpImg.raycastTarget = true;
            scrollRect.viewport = viewportRt;

            var contentGo = new GameObject("Content", typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            contentGo.transform.SetParent(viewportRt, false);
            contentRoot = (RectTransform)contentGo.transform;
            contentRoot.anchorMin = new Vector2(0f, 1f);
            contentRoot.anchorMax = new Vector2(1f, 1f);
            contentRoot.pivot = new Vector2(0.5f, 1f);
            contentRoot.anchoredPosition = Vector2.zero;
            contentRoot.sizeDelta = Vector2.zero;

            var vlg = contentGo.GetComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(8, 8, 8, 16);
            vlg.spacing = 12f;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var fitter = contentGo.GetComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scrollRect.content = contentRoot;

            drawerRoot.SetActive(false);
        }

        private void RebuildForScene(string sceneName)
        {
            if (contentRoot == null) return;
            builtSceneName = sceneName ?? string.Empty;

            toggleBindings.Clear();
            arModeButtonLabel = null;
            hasArModeLabelState = false;
            weaponListContainer = null;
            weaponPickerHeaderLabel = null;

            for (int i = contentRoot.childCount - 1; i >= 0; i--)
            {
                Destroy(contentRoot.GetChild(i).gameObject);
            }

            if (!IsGameplayScene(builtSceneName))
            {
                if (headerTitleText != null) headerTitleText.text = "SANDBOX";
                return;
            }

            bool isLobby = string.Equals(builtSceneName, SceneNames.Lobby, StringComparison.OrdinalIgnoreCase);
            bool isGame = string.Equals(builtSceneName, SceneNames.Game, StringComparison.OrdinalIgnoreCase);
            bool isAR = string.Equals(builtSceneName, SceneNames.ARArena, StringComparison.OrdinalIgnoreCase);

            if (headerTitleText != null)
            {
                headerTitleText.text = isLobby
                    ? "SANDBOX • SẢNH"
                    : isAR
                        ? "SANDBOX • ĐẤU TRƯỜNG AR"
                        : "SANDBOX • HẦM NGỤC";
            }

            // 1. Nhóm Nhân Vật
            AddSectionHeader("• Nhân Vật");
            var charButtons = new List<Action<Transform>>
            {
                row => AddActionButton(row, "Hồi đầy HP", HealPlayerFull),
                row => AddToggleButton(row, "Bỏ hồi chiêu", () => AdminSandboxState.NoCooldown, v => AdminSandboxState.SetNoCooldown(v)),
                row => AddToggleButton(row, "Tốc chạy x2", () => AdminSandboxState.DoubleSpeed, v => AdminSandboxState.SetDoubleSpeed(v))
            };
            if (isGame || isAR)
            {
                charButtons.Add(row => AddToggleButton(row, "Bất tử", () => AdminSandboxState.GodMode, v => AdminSandboxState.SetGodMode(v)));
                charButtons.Add(row => AddToggleButton(row, "One-Shot x100", () => AdminSandboxState.OneShot, v => AdminSandboxState.SetOneShot(v)));
            }
            AddButtonGrid(charButtons);

            // 2. Nhóm Kho Đồ & Vũ Khí
            AddSectionHeader("• Kho Đồ & Vũ Khí");
            var gearButtons = new List<Action<Transform>>
            {
                row => AddActionButton(row, "+99999 Xu", GrantCoins),
                row => AddActionButton(row, "+5 Bình Máu", GrantHealthPotions)
            };
            if (!isAR)
            {
                gearButtons.Add(row => AddActionButton(row, "+99 Nguyên liệu", GrantCraftMaterials));
            }
            gearButtons.Add(row => weaponPickerHeaderLabel = AddActionButton(row, "Chọn Vũ Khí ▾", ToggleWeaponPicker));
            AddButtonGrid(gearButtons);

            BuildWeaponPickerSection();

            // 3. Nhóm Quái & Phòng (chỉ Game)
            if (isGame)
            {
                AddSectionHeader("• Quái & Phòng");
                AddButtonGrid(new List<Action<Transform>>
                {
                    row => AddActionButton(row, "Clear quái phòng", () => FindGameBootstrap()?.SandboxClearCurrentRoom()),
                    row => AddActionButton(row, "Spawn lại quái", () => FindGameBootstrap()?.SandboxRespawnCurrentRoom()),
                    row => AddToggleButton(row, "Đóng băng quái", () => AdminSandboxState.FreezeEnemies, v => AdminSandboxState.SetFreezeEnemies(v))
                });

                AddSectionHeader("• Màn Chơi");
                AddButtonGrid(new List<Action<Transform>>
                {
                    row => AddActionButton(row, "Tới Phòng Boss", () => FindGameBootstrap()?.SandboxTeleportToBossRoom()),
                    row => AddActionButton(row, "Tới Phòng Rương", () => FindGameBootstrap()?.SandboxTeleportToTreasureRoom()),
                    row => AddActionButton(row, "Skip màn kế", () => FindGameBootstrap()?.SandboxSkipToNextDungeon()),
                    row => AddActionButton(row, "Về Sảnh", ReturnToLobby)
                });
            }

            // 4. Nhóm Đấu Trường AR (chỉ ARArena)
            if (isAR)
            {
                AddSectionHeader("• Đấu Trường AR");
                AddButtonGrid(new List<Action<Transform>>
                {
                    row => AddActionButton(row, "Clear đấu trường", ClearArArena),
                    row => AddActionButton(row, "Spawn lại đợt AR", RespawnArArena),
                    row => arModeButtonLabel = AddActionButton(row, "Đổi: Quái", ToggleArMode),
                    row => AddToggleButton(row, "Đóng băng quái", () => AdminSandboxState.FreezeEnemies, v => AdminSandboxState.SetFreezeEnemies(v))
                });
            }

            if (scrollRect != null)
            {
                scrollRect.verticalNormalizedPosition = 1f;
            }
        }

        private void BuildWeaponPickerSection()
        {
            var containerGo = new GameObject("WeaponPickerContainer", typeof(RectTransform), typeof(VerticalLayoutGroup));
            containerGo.transform.SetParent(contentRoot, false);
            var vlg = containerGo.GetComponent<VerticalLayoutGroup>();
            vlg.spacing = 8f;
            vlg.padding = new RectOffset(6, 6, 4, 4);
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            weaponListContainer = containerGo;

            var weapons = CollectWeapons();
            if (weapons.Count == 0)
            {
                var emptyLbl = CreateLabel(containerGo.transform, "NoWeapons", "Chưa tìm thấy danh sách vũ khí.", 20, DarkFantasyTheme.Muted, TextAnchor.MiddleLeft, bold: false);
                var le = emptyLbl.gameObject.AddComponent<LayoutElement>();
                le.minHeight = 42f;
            }
            else
            {
                var actions = new List<Action<Transform>>(weapons.Count);
                foreach (var weapon in weapons)
                {
                    WeaponDataSO captured = weapon;
                    string label = string.IsNullOrEmpty(captured.DisplayName) ? captured.name : captured.DisplayName;
                    actions.Add(row => AddActionButton(row, label, () => EquipSandboxWeapon(captured)));
                }
                AddButtonGridTo(containerGo.transform, actions);
            }

            weaponListContainer.SetActive(weaponPickerOpen);
        }

        private void AddSectionHeader(string title)
        {
            var go = new GameObject($"Header_{title}", typeof(RectTransform), typeof(LayoutElement));
            go.transform.SetParent(contentRoot, false);
            var le = go.GetComponent<LayoutElement>();
            le.minHeight = 36f;

            var label = CreateLabel(go.transform, "Text", title, 23, DarkFantasyTheme.Gold, TextAnchor.MiddleLeft, bold: true);
            StretchFull((RectTransform)label.transform);
        }

        private void AddButtonGrid(List<Action<Transform>> builders)
        {
            AddButtonGridTo(contentRoot, builders);
        }

        private static void AddButtonGridTo(Transform parent, List<Action<Transform>> builders)
        {
            const int columns = 3;
            for (int i = 0; i < builders.Count; i += columns)
            {
                var rowGo = new GameObject("ButtonRow", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
                rowGo.transform.SetParent(parent, false);
                var rowLe = rowGo.GetComponent<LayoutElement>();
                rowLe.minHeight = 72f;

                var hlg = rowGo.GetComponent<HorizontalLayoutGroup>();
                hlg.spacing = 10f;
                hlg.childControlWidth = true;
                hlg.childControlHeight = true;
                hlg.childForceExpandWidth = true;
                hlg.childForceExpandHeight = true;

                int countInRow = Mathf.Min(columns, builders.Count - i);
                for (int c = 0; c < countInRow; c++)
                {
                    builders[i + c](rowGo.transform);
                }

                // Giữ độ rộng cột đồng đều ở hàng cuối nếu thiếu ô.
                for (int pad = countInRow; pad < columns; pad++)
                {
                    var spacer = new GameObject("Spacer", typeof(RectTransform), typeof(LayoutElement));
                    spacer.transform.SetParent(rowGo.transform, false);
                }
            }
        }

        private Text AddActionButton(Transform parent, string label, Action onClick)
        {
            var btn = CreateCellButton(parent, label, out _, out _, out Text text);
            btn.onClick.AddListener(() => onClick?.Invoke());
            return text;
        }

        private void AddToggleButton(Transform parent, string label, Func<bool> getter, Action<bool> setter)
        {
            var btn = CreateCellButton(parent, label, out Image bg, out Outline border, out Text text);
            toggleBindings.Add(new ToggleBinding
            {
                Getter = getter,
                Background = bg,
                Border = border,
                Label = text
            });
            btn.onClick.AddListener(() =>
            {
                bool next = getter != null && !getter();
                setter?.Invoke(next);
                RefreshVisibilityAndVisuals();
            });
        }

        private static Button CreateCellButton(Transform parent, string text, out Image bg, out Outline border, out Text label)
        {
            var go = new GameObject($"Btn_{text}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(Outline), typeof(LayoutElement));
            go.transform.SetParent(parent, false);

            var le = go.GetComponent<LayoutElement>();
            le.minHeight = 72f;

            bg = go.GetComponent<Image>();
            bg.color = InactiveBg;
            bg.raycastTarget = true;

            border = go.GetComponent<Outline>();
            border.effectColor = InactiveBorder;
            border.effectDistance = new Vector2(2f, -2f);

            var btn = go.GetComponent<Button>();
            btn.targetGraphic = bg;
            DarkFantasyTheme.FrameButton(btn, InactiveBg);

            label = CreateLabel(go.transform, "Label", text, 21, DarkFantasyTheme.Ivory, TextAnchor.MiddleCenter, bold: true);
            var lblRt = (RectTransform)label.transform;
            StretchFull(lblRt, new Vector2(8f, 6f));

            return btn;
        }

        private void ToggleDrawer()
        {
            SetDrawerOpen(!drawerOpen);
        }

        private void SetDrawerOpen(bool open)
        {
            if (drawerOpen == open) return;
            drawerOpen = open;
            if (drawerOpen && !string.Equals(builtSceneName, cachedSceneName, StringComparison.OrdinalIgnoreCase))
            {
                RebuildForScene(cachedSceneName);
            }
            RefreshVisibilityAndVisuals();
        }

        private void ToggleWeaponPicker()
        {
            weaponPickerOpen = !weaponPickerOpen;
            if (weaponListContainer != null)
            {
                weaponListContainer.SetActive(weaponPickerOpen);
            }
            if (weaponPickerHeaderLabel != null)
            {
                weaponPickerHeaderLabel.text = weaponPickerOpen ? "Chọn Vũ Khí ▴" : "Chọn Vũ Khí ▾";
            }
            LayoutRebuilder.ForceRebuildLayoutImmediate(contentRoot);
        }

        private void HealPlayerFull()
        {
            var player = FindPlayer();
            if (player == null || player.IsDead)
            {
                CombatToast.Show("Chưa có nhân vật hoạt động.");
                return;
            }

            player.GetComponent<HealthComponent>()?.Heal(player.MaxHealth);
            CombatToast.Show("Sandbox: Đã hồi đầy HP.");
        }

        private void GrantCoins()
        {
            RunState.AddCoins(99999);
            CombatToast.Show("Sandbox: +99999 Xu.");
        }

        private void GrantHealthPotions()
        {
            var player = FindPlayer();
            var inv = player != null ? player.Inventory : null;
            if (inv == null)
            {
                CombatToast.Show("Chưa tìm thấy túi đồ nhân vật.");
                return;
            }

            var potion = FindHealthPotion(inv.ItemDatabase);
            if (potion == null)
            {
                CombatToast.Show("Không tìm thấy Bình Máu trong ItemDatabase.");
                return;
            }

            int added = 0;
            for (int i = 0; i < 5; i++)
            {
                if (inv.TryAdd(potion, 1)) added++;
                else break;
            }

            CombatToast.Show(added > 0
                ? $"Sandbox: +{added} {potion.DisplayName}."
                : "Túi đồ đã đầy.");
        }

        private void GrantCraftMaterials()
        {
            var player = FindPlayer();
            var inv = player != null ? player.Inventory : null;
            if (inv == null)
            {
                CombatToast.Show("Chưa tìm thấy túi đồ nhân vật.");
                return;
            }

            int count = inv.GrantAllCraftMaterials(99);
            CombatToast.Show(count > 0
                ? "Sandbox: +99 tất cả nguyên liệu rèn."
                : "Nguyên liệu rèn đã đạt mức tối đa.");
        }

        private void EquipSandboxWeapon(WeaponDataSO weapon)
        {
            var player = FindPlayer();
            var inv = player != null ? player.Inventory : null;
            if (inv == null)
            {
                CombatToast.Show("Chưa tìm thấy túi đồ nhân vật.");
                return;
            }

            if (inv.TryGiveAndEquipWeapon(weapon))
            {
                CombatToast.Show($"Sandbox: Đã trang bị {weapon.DisplayName}.");
            }
        }

        private void ReturnToLobby()
        {
            SetDrawerOpen(false);
            SceneLoader.LoadLobby();
        }

        private void ClearArArena()
        {
            var ar = SandboxARRegistry.Current;
            if (ar == null || !ar.IsArenaPlaced)
            {
                CombatToast.Show("Hãy đặt đấu trường AR trước.");
                return;
            }

            if (!ar.SandboxClearArena())
            {
                CombatToast.Show("Không có quái nào trong đấu trường AR.");
            }
        }

        private void RespawnArArena()
        {
            var ar = SandboxARRegistry.Current;
            if (ar == null || !ar.IsArenaPlaced)
            {
                CombatToast.Show("Hãy đặt đấu trường AR trước.");
                return;
            }

            ar.SandboxRespawnEncounter();
        }

        private void ToggleArMode()
        {
            var ar = SandboxARRegistry.Current;
            if (ar == null)
            {
                CombatToast.Show("Không tìm thấy bộ điều phối AR.");
                return;
            }

            ar.SandboxToggleEncounterMode();
            RefreshVisibilityAndVisuals();
        }

        private PlayerController FindPlayer()
        {
            if (cachedPlayer == null)
            {
                cachedPlayer = FindAnyObjectByType<PlayerController>();
            }
            return cachedPlayer;
        }

        private GameBootstrap FindGameBootstrap()
        {
            if (cachedGameBootstrap == null)
            {
                cachedGameBootstrap = FindAnyObjectByType<GameBootstrap>();
            }
            return cachedGameBootstrap;
        }

        private List<WeaponDataSO> CollectWeapons()
        {
            var weapons = new List<WeaponDataSO>();
            var db = ResolveItemDatabase();
            if (db != null && db.AllItems != null)
            {
                foreach (var item in db.AllItems)
                {
                    if (item is WeaponDataSO weapon && !weapons.Contains(weapon))
                    {
                        weapons.Add(weapon);
                    }
                }
            }

            if (weapons.Count == 0)
            {
                foreach (var weapon in Resources.FindObjectsOfTypeAll<WeaponDataSO>())
                {
                    if (weapon != null && !weapons.Contains(weapon))
                    {
                        weapons.Add(weapon);
                    }
                }
            }

            return weapons;
        }

        private ItemDatabaseSO ResolveItemDatabase()
        {
            var player = FindPlayer();
            if (player != null && player.Inventory != null && player.Inventory.ItemDatabase != null)
            {
                return player.Inventory.ItemDatabase;
            }

            var loaded = Resources.FindObjectsOfTypeAll<ItemDatabaseSO>();
            return loaded != null && loaded.Length > 0 ? loaded[0] : null;
        }

        private ConsumableDataSO FindHealthPotion(ItemDatabaseSO db)
        {
            if (db == null) db = ResolveItemDatabase();
            if (db == null || db.AllItems == null) return null;

            ConsumableDataSO fallback = null;
            foreach (var item in db.AllItems)
            {
                if (!(item is ConsumableDataSO consumable) || consumable.TriggersOnDeath) continue;

                string id = consumable.ItemId ?? string.Empty;
                if (string.Equals(id, "consumable.large_potion", StringComparison.OrdinalIgnoreCase))
                {
                    return consumable;
                }

                if (fallback == null &&
                    (id.IndexOf("potion", StringComparison.OrdinalIgnoreCase) >= 0 &&
                     id.IndexOf("rage", StringComparison.OrdinalIgnoreCase) < 0 ||
                     consumable.HealAmount > 0f))
                {
                    fallback = consumable;
                }
            }

            return fallback;
        }

        private static Text CreateLabel(Transform parent, string name, string content, int fontSize, Color color, TextAnchor alignment, bool bold)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text), typeof(Outline));
            go.transform.SetParent(parent, false);
            var label = go.GetComponent<Text>();
            if (uiFont == null) uiFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.font = uiFont;
            label.text = content;
            label.fontSize = fontSize;
            label.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            label.color = color;
            label.alignment = alignment;
            label.raycastTarget = false;
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = Mathf.Max(11, fontSize - 8);
            label.resizeTextMaxSize = fontSize;

            var outline = go.GetComponent<Outline>();
            outline.effectColor = new Color32(12, 10, 14, 235);
            outline.effectDistance = new Vector2(1f, -1f);
            return label;
        }

        private static void StretchFull(RectTransform rt, Vector2 padding = default)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = padding;
            rt.offsetMax = -padding;
        }

        private static Sprite GetWrenchSprite()
        {
            if (wrenchSprite != null) return wrenchSprite;

            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            Color clear = new Color(1f, 1f, 1f, 0f);
            Color solid = Color.white;

            Vector2 headCenter = new Vector2(44f, 44f);
            Vector2 tailCenter = new Vector2(18f, 18f);
            Vector2 jawDir = (new Vector2(1f, 1f)).normalized;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    Vector2 p = new Vector2(x + 0.5f, y + 0.5f);

                    // Thân cờ lê chéo
                    float dShaft = DistanceToSegment(p, tailCenter, headCenter) - 5.2f;
                    // Đầu vòng tròn cờ lê
                    float dHead = Vector2.Distance(p, headCenter) - 13.5f;
                    // Khe hở miệng cờ lê hướng lên phải
                    Vector2 rel = p - headCenter;
                    float along = Vector2.Dot(rel, jawDir);
                    float perp = Mathf.Abs(Vector2.Dot(rel, new Vector2(-jawDir.y, jawDir.x)));
                    bool inMouth = along > 1.5f && perp < 5.6f;
                    // Lỗ tròn đuôi cờ lê
                    float dTailHole = Vector2.Distance(p, tailCenter) - 2.3f;

                    float sdf = Mathf.Min(dShaft, dHead);
                    if (inMouth || dTailHole < 0f)
                    {
                        tex.SetPixel(x, y, clear);
                        continue;
                    }

                    float alpha = Mathf.Clamp01(0.75f - sdf);
                    tex.SetPixel(x, y, alpha > 0.01f ? new Color(solid.r, solid.g, solid.b, alpha) : clear);
                }
            }

            tex.Apply();
            wrenchSprite = Sprite.Create(tex, new Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f);
            return wrenchSprite;
        }

        private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a;
            float lenSq = ab.sqrMagnitude;
            if (lenSq <= 0.0001f) return Vector2.Distance(p, a);
            float t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / lenSq);
            return Vector2.Distance(p, a + t * ab);
        }
    }
}
