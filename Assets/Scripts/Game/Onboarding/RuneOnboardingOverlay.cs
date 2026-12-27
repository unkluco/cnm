using LightSouls.Combat.Runes;
using UnityEngine;
using UnityEngine.UI;

namespace LightSouls.Game.Onboarding
{
    /// <summary>
    /// Non-blocking top-center onboarding banner displaying current step guidance and glyph preview.
    /// Only the small Skip button accepts raycasts; gameplay input is never blocked.
    /// </summary>
    public sealed class RuneOnboardingOverlay : MonoBehaviour
    {
        private RuneOnboardingController _controller;
        private Canvas _canvas;
        private Text _titleText;
        private Text _instructionText;
        private RawImage _glyphPreview;
        private Button _skipButton;

        public bool IsVisible => _canvas != null && _canvas.enabled;
        public string CurrentTitleText => _titleText != null ? _titleText.text : string.Empty;
        public string CurrentInstructionText => _instructionText != null ? _instructionText.text : string.Empty;

        public void Bind(RuneOnboardingController controller)
        {
            Unbind();
            _controller = controller;
            if (_controller == null)
            {
                SetCanvasVisible(false);
                return;
            }

            EnsureUiBuilt();
            _controller.StateMachine.StepChanged += HandleStepChanged;
            Refresh();
        }

        private void OnDestroy()
        {
            Unbind();
        }

        private void Unbind()
        {
            if (_controller != null)
            {
                _controller.StateMachine.StepChanged -= HandleStepChanged;
                _controller = null;
            }
        }

        private void HandleStepChanged(OnboardingStep step)
        {
            Refresh();
        }

        public void Refresh()
        {
            if (_controller == null)
            {
                SetCanvasVisible(false);
                return;
            }

            if (_controller.IsCompleted)
            {
                SetCanvasVisible(false);
                return;
            }

            EnsureUiBuilt();
            OnboardingPrompt prompt = _controller.GetCurrentPrompt();
            _titleText.text = prompt.Title;
            _instructionText.text = prompt.Instruction;

            if (prompt.GlyphHint.HasValue)
            {
                _glyphPreview.texture = RuneGlyphs.Icon(prompt.GlyphHint.Value);
                _glyphPreview.enabled = _glyphPreview.texture != null;
            }
            else
            {
                _glyphPreview.texture = null;
                _glyphPreview.enabled = false;
            }

            SetCanvasVisible(true);
        }

        private void SetCanvasVisible(bool visible)
        {
            if (_canvas != null)
            {
                _canvas.enabled = visible;
            }
        }

        private void EnsureUiBuilt()
        {
            if (_canvas != null)
            {
                return;
            }

            var canvasGo = new GameObject("OnboardingCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            _canvas = canvasGo.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 1200;

            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);

            var bannerGo = new GameObject("OnboardingBanner", typeof(RectTransform), typeof(Image));
            bannerGo.transform.SetParent(canvasGo.transform, false);
            var bannerRect = (RectTransform)bannerGo.transform;
            bannerRect.anchorMin = new Vector2(0.5f, 1f);
            bannerRect.anchorMax = new Vector2(0.5f, 1f);
            bannerRect.pivot = new Vector2(0.5f, 1f);
            bannerRect.anchoredPosition = new Vector2(0f, -18f);
            bannerRect.sizeDelta = new Vector2(680f, 104f);

            var bg = bannerGo.GetComponent<Image>();
            bg.color = new Color(0.06f, 0.09f, 0.13f, 0.88f);
            bg.raycastTarget = false;

            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");

            var glyphGo = new GameObject("GlyphPreview", typeof(RectTransform), typeof(RawImage));
            glyphGo.transform.SetParent(bannerGo.transform, false);
            var glyphRect = (RectTransform)glyphGo.transform;
            glyphRect.anchorMin = new Vector2(0f, 0.5f);
            glyphRect.anchorMax = new Vector2(0f, 0.5f);
            glyphRect.pivot = new Vector2(0f, 0.5f);
            glyphRect.anchoredPosition = new Vector2(18f, 0f);
            glyphRect.sizeDelta = new Vector2(64f, 64f);
            _glyphPreview = glyphGo.GetComponent<RawImage>();
            _glyphPreview.raycastTarget = false;

            var titleGo = new GameObject("Title", typeof(RectTransform), typeof(Text));
            titleGo.transform.SetParent(bannerGo.transform, false);
            var titleRect = (RectTransform)titleGo.transform;
            titleRect.anchorMin = new Vector2(0f, 0.5f);
            titleRect.anchorMax = new Vector2(1f, 1f);
            titleRect.offsetMin = new Vector2(96f, 4f);
            titleRect.offsetMax = new Vector2(-116f, -10f);
            _titleText = titleGo.GetComponent<Text>();
            _titleText.font = font;
            _titleText.fontSize = 22;
            _titleText.fontStyle = FontStyle.Bold;
            _titleText.color = new Color32(236, 198, 120, 255);
            _titleText.alignment = TextAnchor.MiddleLeft;
            _titleText.raycastTarget = false;

            var instrGo = new GameObject("Instruction", typeof(RectTransform), typeof(Text));
            instrGo.transform.SetParent(bannerGo.transform, false);
            var instrRect = (RectTransform)instrGo.transform;
            instrRect.anchorMin = new Vector2(0f, 0f);
            instrRect.anchorMax = new Vector2(1f, 0.55f);
            instrRect.offsetMin = new Vector2(96f, 10f);
            instrRect.offsetMax = new Vector2(-116f, -2f);
            _instructionText = instrGo.GetComponent<Text>();
            _instructionText.font = font;
            _instructionText.fontSize = 18;
            _instructionText.color = new Color32(226, 236, 240, 255);
            _instructionText.alignment = TextAnchor.MiddleLeft;
            _instructionText.raycastTarget = false;

            var skipGo = new GameObject("SkipButton", typeof(RectTransform), typeof(Image), typeof(Button));
            skipGo.transform.SetParent(bannerGo.transform, false);
            var skipRect = (RectTransform)skipGo.transform;
            skipRect.anchorMin = new Vector2(1f, 0.5f);
            skipRect.anchorMax = new Vector2(1f, 0.5f);
            skipRect.pivot = new Vector2(1f, 0.5f);
            skipRect.anchoredPosition = new Vector2(-14f, 0f);
            skipRect.sizeDelta = new Vector2(88f, 38f);
            var skipImg = skipGo.GetComponent<Image>();
            skipImg.color = new Color(0.24f, 0.30f, 0.38f, 0.95f);
            _skipButton = skipGo.GetComponent<Button>();
            _skipButton.targetGraphic = skipImg;
            _skipButton.onClick.AddListener(() =>
            {
                if (_controller != null)
                {
                    _controller.SkipOnboarding();
                }
            });

            var skipLabelGo = new GameObject("Label", typeof(RectTransform), typeof(Text));
            skipLabelGo.transform.SetParent(skipGo.transform, false);
            var skipLabelRect = (RectTransform)skipLabelGo.transform;
            skipLabelRect.anchorMin = Vector2.zero;
            skipLabelRect.anchorMax = Vector2.one;
            skipLabelRect.offsetMin = Vector2.zero;
            skipLabelRect.offsetMax = Vector2.zero;
            var skipText = skipLabelGo.GetComponent<Text>();
            skipText.font = font;
            skipText.fontSize = 16;
            skipText.text = "Bỏ qua";
            skipText.color = Color.white;
            skipText.alignment = TextAnchor.MiddleCenter;
            skipText.raycastTarget = false;
        }
    }
}
