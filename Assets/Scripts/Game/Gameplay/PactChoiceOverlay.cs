using System;
using System.Collections.Generic;
using LightSouls.Common;
using LightSouls.Common.Localization;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace LightSouls.Game.Gameplay
{
    /// <summary>
    /// Full-screen uGUI overlay offering a 1-of-3 Cursed Pact choice (or Skip).
    /// Participates cleanly in BackButtonStack and supports keyboard/gamepad initial selection.
    /// </summary>
    public sealed class PactChoiceOverlay : MonoBehaviour
    {
        private Canvas _canvas;
        private Text _titleText;
        private Button _firstButton;
        private RectTransform _cardRow;
        private Text _skipLabel;
        private Action<CursedPactId> _onSelected;
        private Action _onSkipped;
        private bool _isOpen;
        private float _timeScaleBeforeOpen = 1f;
        private bool _hasCapturedTimeScale;

        public bool IsOpen => _isOpen;

        public static PactChoiceOverlay CreateOrFind()
        {
            PactChoiceOverlay existing = FindAnyObjectByType<PactChoiceOverlay>(FindObjectsInactive.Include);
            if (existing != null)
            {
                return existing;
            }

            var go = new GameObject("PactChoiceOverlay");
            return go.AddComponent<PactChoiceOverlay>();
        }

        public void Open(IReadOnlyList<CursedPactDefinition> offers, Action<CursedPactId> onSelected, Action onSkipped)
        {
            EnsureBuilt();
            _onSelected = onSelected;
            _onSkipped = onSkipped;

            _titleText.text = LocalizationService.Get("pact.overlay.title", "Khế Ước Bị Nguyền");
            _skipLabel.text = LocalizationService.Get("pact.overlay.skip", "Bỏ qua");

            ClearCards();
            _firstButton = null;

            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            int count = offers != null ? offers.Count : 0;
            for (int i = 0; i < count; i++)
            {
                CursedPactDefinition def = offers[i];
                if (def == null)
                {
                    continue;
                }

                Button btn = BuildCard(def, font);
                if (_firstButton == null)
                {
                    _firstButton = btn;
                }
            }

            if (!_isOpen)
            {
                _timeScaleBeforeOpen = Time.timeScale;
                _hasCapturedTimeScale = true;
                Time.timeScale = 0f;
            }

            _canvas.gameObject.SetActive(true);
            _isOpen = true;
            BackButtonStack.Push(this, HandleSkip);

            if (_firstButton != null && EventSystem.current != null)
            {
                EventSystem.current.SetSelectedGameObject(_firstButton.gameObject);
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
            if (_hasCapturedTimeScale)
            {
                Time.timeScale = _timeScaleBeforeOpen;
                _hasCapturedTimeScale = false;
            }
            _onSelected = null;
            _onSkipped = null;
        }

        private void OnDestroy()
        {
            if (_isOpen)
            {
                _isOpen = false;
                BackButtonStack.Remove(this);
            }
            if (_hasCapturedTimeScale)
            {
                Time.timeScale = _timeScaleBeforeOpen;
                _hasCapturedTimeScale = false;
            }
        }

        private void HandlePick(CursedPactId id)
        {
            Action<CursedPactId> callback = _onSelected;
            Close();
            callback?.Invoke(id);
        }

        private void HandleSkip()
        {
            Action callback = _onSkipped;
            Close();
            callback?.Invoke();
        }

        private void ClearCards()
        {
            if (_cardRow == null)
            {
                return;
            }

            for (int i = _cardRow.childCount - 1; i >= 0; i--)
            {
                Destroy(_cardRow.GetChild(i).gameObject);
            }
        }

        private void EnsureBuilt()
        {
            if (_canvas != null)
            {
                return;
            }

            var canvasGo = new GameObject("PactOverlayCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            _canvas = canvasGo.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 1400;

            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            var dimmerGo = new GameObject("Dimmer", typeof(RectTransform), typeof(Image));
            dimmerGo.transform.SetParent(canvasGo.transform, false);
            var dimmerRect = (RectTransform)dimmerGo.transform;
            dimmerRect.anchorMin = Vector2.zero;
            dimmerRect.anchorMax = Vector2.one;
            dimmerRect.offsetMin = Vector2.zero;
            dimmerRect.offsetMax = Vector2.zero;
            dimmerGo.GetComponent<Image>().color = new Color(0.03f, 0.04f, 0.07f, 0.82f);

            var safeGo = new GameObject("SafeArea", typeof(RectTransform), typeof(SafeAreaFitter));
            safeGo.transform.SetParent(canvasGo.transform, false);
            var safeRect = (RectTransform)safeGo.transform;
            safeRect.anchorMin = Vector2.zero;
            safeRect.anchorMax = Vector2.one;
            safeRect.offsetMin = Vector2.zero;
            safeRect.offsetMax = Vector2.zero;

            var panelGo = new GameObject("Panel", typeof(RectTransform), typeof(Image));
            panelGo.transform.SetParent(safeGo.transform, false);
            var panelRect = (RectTransform)panelGo.transform;
            panelRect.anchorMin = new Vector2(0.5f, 0.5f);
            panelRect.anchorMax = new Vector2(0.5f, 0.5f);
            panelRect.sizeDelta = new Vector2(1380f, 680f);
            DarkFantasyTheme.FramePanel(panelGo.GetComponent<Image>(), new Color(0.95f, 0.95f, 0.98f, 0.98f));

            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            var titleGo = new GameObject("Title", typeof(RectTransform), typeof(Text));
            titleGo.transform.SetParent(panelGo.transform, false);
            var titleRect = (RectTransform)titleGo.transform;
            titleRect.anchorMin = new Vector2(0.5f, 1f);
            titleRect.anchorMax = new Vector2(0.5f, 1f);
            titleRect.pivot = new Vector2(0.5f, 1f);
            titleRect.anchoredPosition = new Vector2(0f, -38f);
            titleRect.sizeDelta = new Vector2(1000f, 70f);
            _titleText = titleGo.GetComponent<Text>();
            _titleText.font = font;
            _titleText.fontSize = 46;
            _titleText.fontStyle = FontStyle.Bold;
            _titleText.alignment = TextAnchor.MiddleCenter;
            _titleText.color = DarkFantasyTheme.Gold;
            _titleText.raycastTarget = false;

            var rowGo = new GameObject("CardRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            rowGo.transform.SetParent(panelGo.transform, false);
            _cardRow = (RectTransform)rowGo.transform;
            _cardRow.anchorMin = new Vector2(0.5f, 0.5f);
            _cardRow.anchorMax = new Vector2(0.5f, 0.5f);
            _cardRow.anchoredPosition = new Vector2(0f, 12f);
            _cardRow.sizeDelta = new Vector2(1260f, 380f);
            var hlg = rowGo.GetComponent<HorizontalLayoutGroup>();
            hlg.spacing = 36f;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlWidth = false;
            hlg.childControlHeight = false;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;

            var skipGo = new GameObject("SkipButton", typeof(RectTransform), typeof(Image), typeof(Button));
            skipGo.transform.SetParent(panelGo.transform, false);
            var skipRect = (RectTransform)skipGo.transform;
            skipRect.anchorMin = new Vector2(0.5f, 0f);
            skipRect.anchorMax = new Vector2(0.5f, 0f);
            skipRect.pivot = new Vector2(0.5f, 0f);
            skipRect.anchoredPosition = new Vector2(0f, 40f);
            skipRect.sizeDelta = new Vector2(280f, 72f);
            var skipBtn = skipGo.GetComponent<Button>();
            DarkFantasyTheme.FrameButton(skipBtn, DarkFantasyTheme.Slot);
            skipBtn.onClick.AddListener(HandleSkip);

            var skipLabelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            skipLabelGo.transform.SetParent(skipGo.transform, false);
            var skipLabelRect = (RectTransform)skipLabelGo.transform;
            skipLabelRect.anchorMin = Vector2.zero;
            skipLabelRect.anchorMax = Vector2.one;
            skipLabelRect.offsetMin = Vector2.zero;
            skipLabelRect.offsetMax = Vector2.zero;
            _skipLabel = skipLabelGo.GetComponent<Text>();
            _skipLabel.font = font;
            _skipLabel.fontSize = 28;
            _skipLabel.alignment = TextAnchor.MiddleCenter;
            _skipLabel.color = DarkFantasyTheme.Ivory;
            _skipLabel.raycastTarget = false;

            _canvas.gameObject.SetActive(false);
        }

        private Button BuildCard(CursedPactDefinition def, Font font)
        {
            var cardGo = new GameObject("PactCard_" + def.Id, typeof(RectTransform), typeof(Image), typeof(Button));
            cardGo.transform.SetParent(_cardRow, false);
            var rect = (RectTransform)cardGo.transform;
            rect.sizeDelta = new Vector2(380f, 360f);

            var bg = cardGo.GetComponent<Image>();
            DarkFantasyTheme.FrameSlot(bg, new Color(0.14f, 0.16f, 0.22f, 0.98f));

            var button = cardGo.GetComponent<Button>();
            DarkFantasyTheme.FrameButton(button, new Color(0.18f, 0.20f, 0.28f, 0.98f));
            CursedPactId pickedId = def.Id;
            button.onClick.AddListener(() => HandlePick(pickedId));

            var accentGo = new GameObject("AccentBar", typeof(RectTransform), typeof(Image));
            accentGo.transform.SetParent(cardGo.transform, false);
            var accentRect = (RectTransform)accentGo.transform;
            accentRect.anchorMin = new Vector2(0f, 1f);
            accentRect.anchorMax = new Vector2(1f, 1f);
            accentRect.pivot = new Vector2(0.5f, 1f);
            accentRect.offsetMin = new Vector2(16f, -18f);
            accentRect.offsetMax = new Vector2(-16f, -10f);
            var accentImg = accentGo.GetComponent<Image>();
            accentImg.color = def.Accent;
            accentImg.raycastTarget = false;

            CreateCardText(cardGo.transform, "Title", def.GetLocalizedTitle(), font, 30, FontStyle.Bold, def.Accent,
                new Vector2(0.08f, 0.64f), new Vector2(0.92f, 0.90f));

            CreateCardText(cardGo.transform, "Boon", "+ " + def.GetLocalizedBoon(), font, 24, FontStyle.Normal,
                new Color(0.46f, 0.92f, 0.64f, 1f), new Vector2(0.08f, 0.36f), new Vector2(0.92f, 0.62f));

            CreateCardText(cardGo.transform, "Curse", "- " + def.GetLocalizedCurse(), font, 24, FontStyle.Normal,
                new Color(0.95f, 0.44f, 0.42f, 1f), new Vector2(0.08f, 0.10f), new Vector2(0.92f, 0.36f));

            return button;
        }

        private static void CreateCardText(
            Transform parent,
            string name,
            string content,
            Font font,
            int fontSize,
            FontStyle style,
            Color color,
            Vector2 anchorMin,
            Vector2 anchorMax)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            var text = go.GetComponent<Text>();
            text.font = font;
            text.fontSize = fontSize;
            text.fontStyle = style;
            text.color = color;
            text.alignment = TextAnchor.MiddleCenter;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            text.text = content;
            text.raycastTarget = false;
        }
    }
}
