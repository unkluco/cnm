using System;
using LightSouls.Common;
using LightSouls.Common.Localization;
using LightSouls.Game.Progression;
using LightSouls.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace LightSouls.Game.UI
{
    /// <summary>
    /// Event-driven Run Chronicle summary card showing Calligraphy Grade (S/A/B/C), run metrics,
    /// and a share button copying the compact LS1 share code.
    /// </summary>
    public sealed class RunChronicleCardUI : MonoBehaviour
    {
        private RunChronicleData _data;
        private bool _isOpen;

        private Canvas _canvas;
        private Text _titleText;
        private Text _gradeBadgeText;
        private Image _gradeBadgeBg;
        private Text _bodyText;
        private Text _shareLabel;
        private Text _closeLabel;
        private Text _statusText;
        private Button _shareButton;

        public bool IsOpen => _isOpen;
        public RunChronicleData CurrentData => _data;
        public string RenderedSummary => _bodyText != null ? _bodyText.text : string.Empty;
        public string RenderedGrade => _gradeBadgeText != null ? _gradeBadgeText.text : string.Empty;

        public event Action<string> ShareExported;

        public static RunChronicleCardUI CreateOrFind()
        {
            RunChronicleCardUI existing = FindAnyObjectByType<RunChronicleCardUI>(FindObjectsInactive.Include);
            if (existing != null)
            {
                return existing;
            }
            var go = new GameObject("RunChronicleCardUI");
            return go.AddComponent<RunChronicleCardUI>();
        }

        public static void AttachToResultScreen(GameResultScreen screen, RunChronicleData data)
        {
            if (screen == null || data == null)
            {
                return;
            }
            screen.SetChronicleSummary(RunChronicleBuilder.FormatLocalizedSummary(data));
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

        public void Open(RunChronicleData data)
        {
            if (data == null)
            {
                return;
            }

            _data = data;
            EnsureBuilt();
            _isOpen = true;
            _canvas.gameObject.SetActive(true);
            BackButtonStack.Push(this, Close);
            RefreshContent();

            if (_shareButton != null && EventSystem.current != null)
            {
                EventSystem.current.SetSelectedGameObject(_shareButton.gameObject);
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

        public string TriggerShare()
        {
            if (_data == null)
            {
                return string.Empty;
            }

            string code = string.IsNullOrEmpty(_data.shareCode)
                ? RunChronicleBuilder.ToShareCode(_data)
                : _data.shareCode;
            _data.shareCode = code;
            GUIUtility.systemCopyBuffer = code;
            if (_statusText != null)
            {
                _statusText.text = LocalizationService.Get("chronicle.copied_toast", "Đã sao chép mã Biên Niên Sử!");
            }
            ShareExported?.Invoke(code);
            return code;
        }

        private void HandleLanguageChanged(AppLanguage _)
        {
            if (_isOpen)
            {
                RefreshContent();
            }
        }

        private void RefreshContent()
        {
            if (_canvas == null || _data == null)
            {
                return;
            }

            _titleText.text = LocalizationService.Get("chronicle.title", "Biên Niên Sử Lượt Chơi");
            _gradeBadgeText.text = _data.calligraphyGrade;
            _gradeBadgeBg.color = GradeColor(_data.calligraphyGrade);
            _bodyText.text = RunChronicleBuilder.FormatLocalizedSummary(_data) + "\n\n" + _data.shareCode;
            _shareLabel.text = LocalizationService.Get("chronicle.share_btn", "Sao chép mã chia sẻ");
            _closeLabel.text = LocalizationService.Get("chronicle.close_btn", "Đóng");
            if (_statusText != null)
            {
                _statusText.text = string.Empty;
            }
        }

        private static Color GradeColor(string grade)
        {
            switch (grade)
            {
                case "S": return new Color(0.92f, 0.72f, 0.16f, 1f);
                case "A": return new Color(0.32f, 0.78f, 0.92f, 1f);
                case "B": return new Color(0.45f, 0.80f, 0.45f, 1f);
                default: return new Color(0.58f, 0.56f, 0.62f, 1f);
            }
        }

        private void EnsureBuilt()
        {
            if (_canvas != null)
            {
                return;
            }

            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var canvasGo = new GameObject("ChronicleCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            _canvas = canvasGo.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 165;
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            var bg = new GameObject("CardBackdrop", typeof(RectTransform), typeof(Image), typeof(SafeAreaFitter));
            bg.transform.SetParent(canvasGo.transform, false);
            PlaceRect(bg.GetComponent<RectTransform>(), Vector2.zero, Vector2.one);
            bg.GetComponent<Image>().color = new Color(0.04f, 0.04f, 0.07f, 0.88f);

            var card = new GameObject("ChronicleCard", typeof(RectTransform), typeof(Image));
            card.transform.SetParent(bg.transform, false);
            PlaceRect(card.GetComponent<RectTransform>(), new Vector2(0.22f, 0.14f), new Vector2(0.78f, 0.86f));
            card.GetComponent<Image>().color = new Color(0.11f, 0.11f, 0.16f, 0.97f);

            _titleText = CreateText(card.transform, "Title", font, 36, TextAnchor.MiddleLeft, DarkFantasyTheme.Gold);
            PlaceRect(_titleText.rectTransform, new Vector2(0.06f, 0.84f), new Vector2(0.72f, 0.95f));

            var badgeGo = new GameObject("GradeBadge", typeof(RectTransform), typeof(Image));
            badgeGo.transform.SetParent(card.transform, false);
            PlaceRect(badgeGo.GetComponent<RectTransform>(), new Vector2(0.76f, 0.78f), new Vector2(0.94f, 0.95f));
            _gradeBadgeBg = badgeGo.GetComponent<Image>();
            _gradeBadgeText = CreateText(badgeGo.transform, "GradeText", font, 52, TextAnchor.MiddleCenter, new Color(0.08f, 0.06f, 0.05f, 1f));
            PlaceRect(_gradeBadgeText.rectTransform, Vector2.zero, Vector2.one);

            _bodyText = CreateText(card.transform, "Body", font, 24, TextAnchor.UpperLeft, Color.white);
            PlaceRect(_bodyText.rectTransform, new Vector2(0.06f, 0.24f), new Vector2(0.94f, 0.78f));

            _statusText = CreateText(card.transform, "Status", font, 20, TextAnchor.MiddleCenter, new Color(0.58f, 0.95f, 0.72f, 1f));
            PlaceRect(_statusText.rectTransform, new Vector2(0.06f, 0.15f), new Vector2(0.94f, 0.22f));

            _shareButton = CreateButton(card.transform, "ShareBtn", font, out _shareLabel, () => TriggerShare());
            PlaceRect(_shareButton.GetComponent<RectTransform>(), new Vector2(0.06f, 0.05f), new Vector2(0.52f, 0.14f));

            var closeBtn = CreateButton(card.transform, "CloseBtn", font, out _closeLabel, Close);
            PlaceRect(closeBtn.GetComponent<RectTransform>(), new Vector2(0.58f, 0.05f), new Vector2(0.94f, 0.14f));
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
            go.GetComponent<Image>().color = new Color(0.24f, 0.23f, 0.30f, 0.96f);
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
