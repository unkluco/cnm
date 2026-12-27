using System.Collections.Generic;
using LightSouls.Common;
using LightSouls.Common.Localization;
using LightSouls.Game.Progression;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace LightSouls.Game.UI
{
    public enum BestiaryFilter
    {
        All = 0,
        SpecialEnemies = 1,
        Bosses = 2
    }

    /// <summary>
    /// Event-driven uGUI Bestiary Codex overlay (LegacyRuntime font, zero TMPro dependency).
    /// Supports filtering, progressive tier reveal, gamepad/keyboard focus, and live VI/EN switching.
    /// </summary>
    public sealed class BestiaryOverlay : MonoBehaviour
    {
        private BestiaryTracker _tracker;
        private BestiaryFilter _filter = BestiaryFilter.All;
        private string _selectedEntryId = string.Empty;
        private bool _isOpen;

        private Canvas _canvas;
        private Text _titleText;
        private Text _detailTitleText;
        private Text _detailBodyText;
        private RectTransform _listContainer;
        private Button _closeButton;
        private Text _tabAllLabel;
        private Text _tabEnemiesLabel;
        private Text _tabBossesLabel;
        private Text _closeLabel;
        private readonly List<GameObject> _entryButtons = new List<GameObject>(16);

        public bool IsOpen => _isOpen;
        public BestiaryFilter CurrentFilter => _filter;
        public int RenderedEntryCount => _entryButtons.Count;
        public string SelectedEntryId => _selectedEntryId;
        public string SelectedDetailText => _detailBodyText != null ? _detailBodyText.text : string.Empty;

        public static BestiaryOverlay CreateOrFind()
        {
            BestiaryOverlay existing = FindAnyObjectByType<BestiaryOverlay>(FindObjectsInactive.Include);
            if (existing != null)
            {
                return existing;
            }
            var go = new GameObject("BestiaryOverlay");
            return go.AddComponent<BestiaryOverlay>();
        }

        private void OnEnable()
        {
            LocalizationService.LanguageChanged += HandleLanguageChanged;
        }

        private void OnDisable()
        {
            LocalizationService.LanguageChanged -= HandleLanguageChanged;
        }

        private void OnDestroy()
        {
            if (_isOpen)
            {
                _isOpen = false;
                BackButtonStack.Remove(this);
            }
        }

        public void Open(BestiaryTracker tracker)
        {
            _tracker = tracker ?? new BestiaryTracker();
            EnsureBuilt();
            _isOpen = true;
            _canvas.gameObject.SetActive(true);
            BackButtonStack.Push(this, Close);
            RefreshAll();

            if (_closeButton != null && EventSystem.current != null)
            {
                EventSystem.current.SetSelectedGameObject(_closeButton.gameObject);
            }
        }

        public void Close()
        {
            if (!_isOpen)
            {
                return;
            }

            _isOpen = false;
            BackButtonStack.Remove(this);
            if (_canvas != null)
            {
                _canvas.gameObject.SetActive(false);
            }
        }

        public void SetFilter(BestiaryFilter filter)
        {
            _filter = filter;
            RefreshAll();
        }

        public void SelectEntry(string entryId)
        {
            _selectedEntryId = entryId ?? string.Empty;
            RefreshDetail();
        }

        private void HandleLanguageChanged(AppLanguage _)
        {
            if (_isOpen)
            {
                RefreshAll();
            }
        }

        private void RefreshAll()
        {
            if (_canvas == null || _tracker == null)
            {
                return;
            }

            _titleText.text = LocalizationService.Get("bestiary.title", "Sổ Tay Quái Vật");
            _tabAllLabel.text = LocalizationService.Get("bestiary.tab_all", "Tất cả");
            _tabEnemiesLabel.text = LocalizationService.Get("bestiary.tab_enemies", "Quái Đặc Biệt");
            _tabBossesLabel.text = LocalizationService.Get("bestiary.tab_bosses", "Đại Thủ Vệ");
            _closeLabel.text = LocalizationService.Get("bestiary.close", "Đóng");

            for (int i = _entryButtons.Count - 1; i >= 0; i--)
            {
                GameObject btnGo = _entryButtons[i];
                if (btnGo != null)
                {
                    if (Application.isPlaying) Destroy(btnGo);
                    else DestroyImmediate(btnGo);
                }
            }
            _entryButtons.Clear();

            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            IReadOnlyList<BestiaryEntryDefinition> all = BestiaryCatalog.AllEntries;
            string firstVisibleId = string.Empty;
            bool selectedStillVisible = false;

            for (int i = 0; i < all.Count; i++)
            {
                BestiaryEntryDefinition def = all[i];
                if (_filter == BestiaryFilter.SpecialEnemies && def.IsBoss) continue;
                if (_filter == BestiaryFilter.Bosses && !def.IsBoss) continue;

                if (string.IsNullOrEmpty(firstVisibleId)) firstVisibleId = def.Id;
                if (def.Id == _selectedEntryId) selectedStillVisible = true;

                int kills = _tracker.GetKillCount(def.Id);
                BestiaryUnlockTier tier = def.EvaluateTier(kills);
                string label = tier >= BestiaryUnlockTier.Encountered
                    ? def.GetLocalizedName() + " (" + kills + ")"
                    : LocalizationService.Get("bestiary.locked_name", "???");

                CreateEntryRow(def.Id, label, tier, font);
            }

            if (!selectedStillVisible)
            {
                _selectedEntryId = firstVisibleId;
            }
            RefreshDetail();
        }

        private void RefreshDetail()
        {
            if (_detailTitleText == null || _detailBodyText == null || _tracker == null)
            {
                return;
            }

            BestiaryEntryDefinition def = BestiaryCatalog.GetById(_selectedEntryId);
            if (def == null)
            {
                _detailTitleText.text = string.Empty;
                _detailBodyText.text = string.Empty;
                return;
            }

            int kills = _tracker.GetKillCount(def.Id);
            BestiaryUnlockTier tier = def.EvaluateTier(kills);
            if (tier == BestiaryUnlockTier.Undiscovered)
            {
                _detailTitleText.text = LocalizationService.Get("bestiary.locked_name", "???");
                _detailBodyText.text = LocalizationService.Format(
                    "bestiary.locked_hint",
                    "Hạ gục {0} lần để mở khóa thông tin.",
                    def.TierThresholds[0]);
                return;
            }

            _detailTitleText.text = def.GetLocalizedName();
            var lines = new List<string>(4);
            lines.Add(LocalizationService.Format("bestiary.kills_fmt", "Số lần hạ gục: {0}", kills));

            if (tier >= BestiaryUnlockTier.TacticsUnlocked)
            {
                lines.Add(LocalizationService.Get("bestiary.weakness_label", "Điểm yếu") + ": " + def.GetLocalizedWeakness());
                lines.Add(LocalizationService.Get("bestiary.dodge_label", "Cách né") + ": " + def.GetLocalizedDodge());
            }
            else
            {
                lines.Add(LocalizationService.Format(
                    "bestiary.locked_hint",
                    "Hạ gục {0} lần để mở khóa thông tin.",
                    def.TierThresholds[1]));
            }

            if (tier >= BestiaryUnlockTier.Mastered)
            {
                lines.Add(LocalizationService.Get("bestiary.tier_mastered", "ĐÃ THÔNG THẠO"));
                lines.Add(LocalizationService.Get("bestiary.lore_label", "Truyền thuyết") + ": " + def.GetLocalizedLore());
            }

            _detailBodyText.text = string.Join("\n\n", lines.ToArray());
        }

        private void CreateEntryRow(string entryId, string label, BestiaryUnlockTier tier, Font font)
        {
            var go = new GameObject("Entry_" + entryId, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(_listContainer, false);
            var img = go.GetComponent<Image>();
            img.color = tier >= BestiaryUnlockTier.Mastered
                ? new Color(0.28f, 0.24f, 0.14f, 0.95f)
                : (tier >= BestiaryUnlockTier.Encountered
                    ? new Color(0.16f, 0.18f, 0.24f, 0.95f)
                    : new Color(0.10f, 0.10f, 0.13f, 0.90f));
            var layout = go.GetComponent<LayoutElement>();
            layout.minHeight = 46f;
            layout.preferredHeight = 46f;

            var txtGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            txtGo.transform.SetParent(go.transform, false);
            var txtRt = txtGo.GetComponent<RectTransform>();
            txtRt.anchorMin = Vector2.zero;
            txtRt.anchorMax = Vector2.one;
            txtRt.offsetMin = new Vector2(12f, 0f);
            txtRt.offsetMax = new Vector2(-12f, 0f);
            var txt = txtGo.GetComponent<Text>();
            txt.font = font;
            txt.fontSize = 20;
            txt.alignment = TextAnchor.MiddleLeft;
            txt.color = tier >= BestiaryUnlockTier.Encountered ? Color.white : new Color(0.55f, 0.55f, 0.62f, 1f);
            txt.text = label;

            string capturedId = entryId;
            go.GetComponent<Button>().onClick.AddListener(() => SelectEntry(capturedId));
            _entryButtons.Add(go);
        }

        private void EnsureBuilt()
        {
            if (_canvas != null)
            {
                return;
            }

            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var canvasGo = new GameObject("BestiaryCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            _canvas = canvasGo.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 160;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            var bg = new GameObject("Backdrop", typeof(RectTransform), typeof(Image), typeof(SafeAreaFitter));
            bg.transform.SetParent(canvasGo.transform, false);
            var bgRt = bg.GetComponent<RectTransform>();
            bgRt.anchorMin = Vector2.zero;
            bgRt.anchorMax = Vector2.one;
            bgRt.offsetMin = Vector2.zero;
            bgRt.offsetMax = Vector2.zero;
            bg.GetComponent<Image>().color = new Color(0.05f, 0.05f, 0.08f, 0.94f);

            _titleText = CreateText(bg.transform, "Title", font, 38, TextAnchor.MiddleLeft, DarkFantasyTheme.Gold);
            var titleRt = _titleText.rectTransform;
            titleRt.anchorMin = new Vector2(0.06f, 0.88f);
            titleRt.anchorMax = new Vector2(0.70f, 0.96f);
            titleRt.offsetMin = Vector2.zero;
            titleRt.offsetMax = Vector2.zero;

            var closeBtn = CreateButton(bg.transform, "CloseBtn", font, out _closeLabel, Close);
            var closeRt = closeBtn.GetComponent<RectTransform>();
            closeRt.anchorMin = new Vector2(0.82f, 0.89f);
            closeRt.anchorMax = new Vector2(0.94f, 0.95f);
            closeRt.offsetMin = Vector2.zero;
            closeRt.offsetMax = Vector2.zero;
            _closeButton = closeBtn;

            var tabAll = CreateButton(bg.transform, "TabAll", font, out _tabAllLabel, () => SetFilter(BestiaryFilter.All));
            PlaceRect(tabAll.GetComponent<RectTransform>(), new Vector2(0.06f, 0.80f), new Vector2(0.20f, 0.86f));
            var tabEnemies = CreateButton(bg.transform, "TabEnemies", font, out _tabEnemiesLabel, () => SetFilter(BestiaryFilter.SpecialEnemies));
            PlaceRect(tabEnemies.GetComponent<RectTransform>(), new Vector2(0.21f, 0.80f), new Vector2(0.39f, 0.86f));
            var tabBosses = CreateButton(bg.transform, "TabBosses", font, out _tabBossesLabel, () => SetFilter(BestiaryFilter.Bosses));
            PlaceRect(tabBosses.GetComponent<RectTransform>(), new Vector2(0.40f, 0.80f), new Vector2(0.56f, 0.86f));

            var listGo = new GameObject("EntryList", typeof(RectTransform), typeof(VerticalLayoutGroup));
            listGo.transform.SetParent(bg.transform, false);
            _listContainer = listGo.GetComponent<RectTransform>();
            PlaceRect(_listContainer, new Vector2(0.06f, 0.08f), new Vector2(0.42f, 0.77f));
            var vlg = listGo.GetComponent<VerticalLayoutGroup>();
            vlg.spacing = 6f;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var detailPanel = new GameObject("DetailPanel", typeof(RectTransform), typeof(Image));
            detailPanel.transform.SetParent(bg.transform, false);
            PlaceRect(detailPanel.GetComponent<RectTransform>(), new Vector2(0.46f, 0.08f), new Vector2(0.94f, 0.77f));
            detailPanel.GetComponent<Image>().color = new Color(0.11f, 0.11f, 0.15f, 0.95f);

            _detailTitleText = CreateText(detailPanel.transform, "DetailTitle", font, 32, TextAnchor.UpperLeft, DarkFantasyTheme.Gold);
            PlaceRect(_detailTitleText.rectTransform, new Vector2(0.05f, 0.82f), new Vector2(0.95f, 0.94f));

            _detailBodyText = CreateText(detailPanel.transform, "DetailBody", font, 24, TextAnchor.UpperLeft, Color.white);
            PlaceRect(_detailBodyText.rectTransform, new Vector2(0.05f, 0.06f), new Vector2(0.95f, 0.80f));
        }

        private static Text CreateText(Transform parent, string name, Font font, int size, TextAnchor align, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var t = go.GetComponent<Text>();
            t.font = font;
            t.fontSize = size;
            t.alignment = align;
            t.color = color;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            return t;
        }

        private static Button CreateButton(Transform parent, string name, Font font, out Text label, UnityEngine.Events.UnityAction onClick)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            go.GetComponent<Image>().color = new Color(0.22f, 0.22f, 0.28f, 0.96f);
            label = CreateText(go.transform, "Label", font, 22, TextAnchor.MiddleCenter, Color.white);
            PlaceRect(label.rectTransform, Vector2.zero, Vector2.one);
            var btn = go.GetComponent<Button>();
            btn.onClick.AddListener(onClick);
            return btn;
        }

        private static void PlaceRect(RectTransform rt, Vector2 anchorMin, Vector2 anchorMax)
        {
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }
    }
}
