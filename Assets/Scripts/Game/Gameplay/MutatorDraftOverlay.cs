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
    /// Full-screen uGUI overlay offering a 1-of-2 Heat Mutator choice between Endless Ascension floors
    /// or extracting back to Lobby with earned rewards. Participates cleanly in BackButtonStack.
    /// </summary>
    public sealed class MutatorDraftOverlay : MonoBehaviour
    {
        private Canvas _canvas;
        private Text _titleText;
        private Text _statsText;
        private RectTransform _cardRow;
        private Text _extractLabel;
        private Button _firstButton;
        private readonly List<AscensionMutatorId> _displayedIds = new List<AscensionMutatorId>(2);
        private Action<AscensionMutatorId> _onPicked;
        private Action _onExtract;
        private bool _isOpen;
        private float _timeScaleBeforeOpen = 1f;
        private bool _hasCapturedTimeScale;

        public bool IsOpen => _isOpen;
        public int RenderedCardCount => _displayedIds.Count;

        public static MutatorDraftOverlay CreateOrFind()
        {
            MutatorDraftOverlay existing = FindAnyObjectByType<MutatorDraftOverlay>(FindObjectsInactive.Include);
            if (existing != null)
            {
                return existing;
            }
            var go = new GameObject("MutatorDraftOverlay");
            return go.AddComponent<MutatorDraftOverlay>();
        }

        public void Open(
            int clearedFloor,
            int currentHeat,
            float scoreMultiplier,
            float materialMultiplier,
            IReadOnlyList<AscensionMutatorDefinition> choices,
            Action<AscensionMutatorId> onPicked,
            Action onExtract)
        {
            EnsureBuilt();
            _onPicked = onPicked;
            _onExtract = onExtract;
            _displayedIds.Clear();

            _titleText.text = string.Format(
                LocalizationService.Get("ascension.draft.title", "Tầng {0} Hoàn Thành · Chọn 1 Biến Dị"),
                clearedFloor);
            _statsText.text = string.Format(
                "{0}: {1}   ·   {2}: x{3:0.00}   ·   {4}: x{5:0.00}",
                LocalizationService.Get("ascension.heat_label", "Nhiệt Độ"),
                currentHeat,
                LocalizationService.Get("ascension.score_mult", "Điểm"),
                scoreMultiplier,
                LocalizationService.Get("ascension.mat_mult", "Nguyên liệu"),
                materialMultiplier);
            _extractLabel.text = LocalizationService.Get("ascension.draft.extract", "Rút lui về Sảnh");

            ClearCards();
            _firstButton = null;
            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            int count = choices != null ? choices.Count : 0;
            for (int i = 0; i < count; i++)
            {
                AscensionMutatorDefinition def = choices[i];
                if (def == null) continue;
                _displayedIds.Add(def.Id);
                Button btn = BuildCard(def, font);
                if (_firstButton == null) _firstButton = btn;
            }

            if (!_isOpen)
            {
                _timeScaleBeforeOpen = Time.timeScale;
                _hasCapturedTimeScale = true;
                Time.timeScale = 0f;
            }

            _canvas.gameObject.SetActive(true);
            _isOpen = true;
            BackButtonStack.Push(this, HandleExtract);

            if (_firstButton != null && EventSystem.current != null)
            {
                EventSystem.current.SetSelectedGameObject(_firstButton.gameObject);
            }
        }

        public bool SimulatePickIndex(int index)
        {
            if (!_isOpen || index < 0 || index >= _displayedIds.Count) return false;
            HandlePick(_displayedIds[index]);
            return true;
        }

        public void Close()
        {
            if (!_isOpen) return;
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
            _onPicked = null;
            _onExtract = null;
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

        private void HandlePick(AscensionMutatorId id)
        {
            Action<AscensionMutatorId> cb = _onPicked;
            Close();
            cb?.Invoke(id);
        }

        private void HandleExtract()
        {
            Action cb = _onExtract;
            Close();
            cb?.Invoke();
        }

        private void ClearCards()
        {
            if (_cardRow == null) return;
            for (int i = _cardRow.childCount - 1; i >= 0; i--)
            {
                GameObject child = _cardRow.GetChild(i).gameObject;
                if (Application.isPlaying) Destroy(child);
                else DestroyImmediate(child);
            }
        }

        private void EnsureBuilt()
        {
            if (_canvas != null) return;

            var canvasGo = new GameObject("MutatorDraftCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            _canvas = canvasGo.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 1450;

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
            dimmerGo.GetComponent<Image>().color = new Color(0.03f, 0.04f, 0.07f, 0.86f);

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
            panelRect.sizeDelta = new Vector2(1160f, 700f);
            DarkFantasyTheme.FramePanel(panelGo.GetComponent<Image>(), new Color(0.96f, 0.96f, 0.99f, 0.98f));

            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            _titleText = CreateText(panelGo.transform, "Title", font, 40, FontStyle.Bold, DarkFantasyTheme.Gold,
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -58f), new Vector2(1040f, 64f));

            _statsText = CreateText(panelGo.transform, "Stats", font, 24, FontStyle.Normal, DarkFantasyTheme.Ivory,
                new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -114f), new Vector2(980f, 40f));

            var rowGo = new GameObject("CardRow", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            rowGo.transform.SetParent(panelGo.transform, false);
            _cardRow = (RectTransform)rowGo.transform;
            _cardRow.anchorMin = new Vector2(0.5f, 0.5f);
            _cardRow.anchorMax = new Vector2(0.5f, 0.5f);
            _cardRow.anchoredPosition = new Vector2(0f, -8f);
            _cardRow.sizeDelta = new Vector2(980f, 380f);
            var hlg = rowGo.GetComponent<HorizontalLayoutGroup>();
            hlg.spacing = 48f;
            hlg.childAlignment = TextAnchor.MiddleCenter;
            hlg.childControlWidth = false;
            hlg.childControlHeight = false;
            hlg.childForceExpandWidth = false;
            hlg.childForceExpandHeight = false;

            var extractGo = new GameObject("ExtractButton", typeof(RectTransform), typeof(Image), typeof(Button));
            extractGo.transform.SetParent(panelGo.transform, false);
            var extractRect = (RectTransform)extractGo.transform;
            extractRect.anchorMin = new Vector2(0.5f, 0f);
            extractRect.anchorMax = new Vector2(0.5f, 0f);
            extractRect.pivot = new Vector2(0.5f, 0f);
            extractRect.anchoredPosition = new Vector2(0f, 36f);
            extractRect.sizeDelta = new Vector2(340f, 68f);
            var extractBtn = extractGo.GetComponent<Button>();
            DarkFantasyTheme.FrameButton(extractBtn, DarkFantasyTheme.Slot);
            extractBtn.onClick.AddListener(HandleExtract);

            _extractLabel = CreateText(extractGo.transform, "Label", font, 26, FontStyle.Normal, DarkFantasyTheme.Ivory,
                Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);

            _canvas.gameObject.SetActive(false);
        }

        private Button BuildCard(AscensionMutatorDefinition def, Font font)
        {
            var cardGo = new GameObject("MutatorCard_" + def.Id, typeof(RectTransform), typeof(Image), typeof(Button));
            cardGo.transform.SetParent(_cardRow, false);
            var rect = (RectTransform)cardGo.transform;
            rect.sizeDelta = new Vector2(440f, 360f);

            DarkFantasyTheme.FrameSlot(cardGo.GetComponent<Image>(), new Color(0.14f, 0.16f, 0.22f, 0.98f));
            var btn = cardGo.GetComponent<Button>();
            DarkFantasyTheme.FrameButton(btn, new Color(0.18f, 0.20f, 0.28f, 0.98f));
            AscensionMutatorId picked = def.Id;
            btn.onClick.AddListener(() => HandlePick(picked));

            var barGo = new GameObject("AccentBar", typeof(RectTransform), typeof(Image));
            barGo.transform.SetParent(cardGo.transform, false);
            var barRect = (RectTransform)barGo.transform;
            barRect.anchorMin = new Vector2(0f, 1f);
            barRect.anchorMax = new Vector2(1f, 1f);
            barRect.pivot = new Vector2(0.5f, 1f);
            barRect.offsetMin = new Vector2(18f, -18f);
            barRect.offsetMax = new Vector2(-18f, -10f);
            var barImg = barGo.GetComponent<Image>();
            barImg.color = def.AccentColor;
            barImg.raycastTarget = false;

            CreateCardText(cardGo.transform, "Title", def.GetLocalizedTitle(), font, 30, FontStyle.Bold, def.AccentColor,
                new Vector2(0.08f, 0.66f), new Vector2(0.92f, 0.90f));
            CreateCardText(cardGo.transform, "Desc", def.GetLocalizedDesc(), font, 22, FontStyle.Normal, DarkFantasyTheme.Ivory,
                new Vector2(0.08f, 0.34f), new Vector2(0.92f, 0.66f));
            string bonus = string.Format("+{0} Heat  ·  +{1:0}% {2}  ·  +{3:0}% {4}",
                def.HeatValue,
                def.ScoreBonus * 100f,
                LocalizationService.Get("ascension.score_mult", "Điểm"),
                def.MaterialBonus * 100f,
                LocalizationService.Get("ascension.mat_mult", "Nguyên liệu"));
            CreateCardText(cardGo.transform, "Bonus", bonus, font, 20, FontStyle.Bold, new Color(0.50f, 0.92f, 0.66f, 1f),
                new Vector2(0.08f, 0.10f), new Vector2(0.92f, 0.32f));

            return btn;
        }

        private static Text CreateText(
            Transform parent,
            string name,
            Font font,
            int size,
            FontStyle style,
            Color color,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 anchoredPos,
            Vector2 sizeDelta)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.anchoredPosition = anchoredPos;
            rect.sizeDelta = sizeDelta;
            var txt = go.GetComponent<Text>();
            txt.font = font;
            txt.fontSize = size;
            txt.fontStyle = style;
            txt.alignment = TextAnchor.MiddleCenter;
            txt.color = color;
            txt.raycastTarget = false;
            return txt;
        }

        private static void CreateCardText(
            Transform parent,
            string name,
            string content,
            Font font,
            int size,
            FontStyle style,
            Color color,
            Vector2 anchorMin,
            Vector2 anchorMax)
        {
            var txt = CreateText(parent, name, font, size, style, color, anchorMin, anchorMax, Vector2.zero, Vector2.zero);
            txt.horizontalOverflow = HorizontalWrapMode.Wrap;
            txt.verticalOverflow = VerticalWrapMode.Truncate;
            txt.text = content;
        }
    }
}
