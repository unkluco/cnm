using System;
using System.Collections.Generic;
using LightSouls.Common;
using LightSouls.Common.Localization;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace LightSouls.Combat.Runes
{
    /// <summary>Event-driven uGUI panel for enrolling a 3-stroke Personal Sigil and choosing its Ultimate traits.</summary>
    public sealed class PersonalSigilForgeUI : MonoBehaviour
    {
        private PersonalSigilEnrollmentSession _session = new PersonalSigilEnrollmentSession();
        private PersonalSigilStore _store;
        private RuneReferenceBank _canonicalBank;
        private GameObject _panelRoot;
        private Selectable _initialFocus;
        private Text _titleLabel;
        private Text _progressLabel;
        private Text _statusLabel;
        private Text _formLabel;
        private Text _elementLabel;
        private Text _bonusLabel;

        public int SelectedFormIndex { get; private set; }
        public int SelectedElementIndex { get; private set; }
        public int SelectedBonusIndex { get; private set; }
        public string SigilName { get; set; } = "Personal Sigil";
        public int SampleCount => _session.SampleCount;
        public bool IsOpen => _panelRoot != null && _panelRoot.activeSelf;
        public SigilEnrollmentResult LastResult { get; private set; }
        public string ProgressText => _progressLabel != null ? _progressLabel.text : string.Empty;
        public string StatusText => _statusLabel != null ? _statusLabel.text : string.Empty;

        public event Action<PersonalSigilRecord> SigilForged;

        public static PersonalSigilForgeUI Create(Transform parent, PersonalSigilStore store = null, RuneReferenceBank bank = null)
        {
            var host = new GameObject("PersonalSigilForgeUI", typeof(RectTransform), typeof(PersonalSigilForgeUI));
            if (parent != null)
            {
                host.transform.SetParent(parent, false);
            }

            var ui = host.GetComponent<PersonalSigilForgeUI>();
            ui.BuildLayout();
            ui.Configure(store, bank);
            return ui;
        }

        private void Awake()
        {
            if (_store == null)
            {
                _store = new PersonalSigilStore();
            }
            if (_panelRoot == null)
            {
                BuildLayout();
            }
        }

        public void Configure(PersonalSigilStore store, RuneReferenceBank bank)
        {
            _store = store != null ? store : new PersonalSigilStore();
            _canonicalBank = bank;
            RefreshLabels();
        }

        public void Open()
        {
            if (_panelRoot == null)
            {
                BuildLayout();
            }

            _panelRoot.SetActive(true);
            RefreshLabels();

            if (EventSystem.current != null && _initialFocus != null)
            {
                EventSystem.current.SetSelectedGameObject(_initialFocus.gameObject);
            }
        }

        public void Close()
        {
            if (_panelRoot != null)
            {
                _panelRoot.SetActive(false);
            }
        }

        public void SetTraits(int formIndex, int elementIndex, int bonusIndex)
        {
            SelectedFormIndex = Mathf.Clamp(formIndex, 0, 2);
            SelectedElementIndex = Mathf.Clamp(elementIndex, 0, 3);
            SelectedBonusIndex = Mathf.Clamp(bonusIndex, 0, 2);
            RefreshLabels();
        }

        public void ResetDraft()
        {
            _session.Reset();
            LastResult = default;
            SetStatus(LocalizationService.Get("sigil.forge.hint", "Draw your unique sigil 3 times consistently."));
            RefreshLabels();
        }

        public bool TrySubmitEmbedding(float[] rawEmbedding)
        {
            bool added = _session.TryAddEmbedding(rawEmbedding);
            if (!added)
            {
                SetStatus(LocalizationService.Get("sigil.forge.invalid_sample", "Invalid sample or already at 3/3."));
                return false;
            }

            RefreshLabels();
            if (_session.IsReady)
            {
                SetStatus(LocalizationService.Get("sigil.forge.ready", "3/3 samples captured. Ready to forge!"));
            }
            else
            {
                SetStatus(LocalizationService.Format("sigil.forge.progress", "Sample {0}/{1}", _session.SampleCount, PersonalSigilEnrollment.RequiredSamples));
            }
            return true;
        }

        public bool TrySubmitStroke(RuneClassifier classifier, IReadOnlyList<Vector2> stroke)
        {
            if (classifier == null || !classifier.TryExtractEmbeddingSync(stroke, out float[] emb, out _))
            {
                SetStatus(LocalizationService.Get("sigil.forge.invalid_sample", "Invalid sample or stroke too short."));
                return false;
            }

            return TrySubmitEmbedding(emb);
        }

        public bool ForgeAndSave(out SigilEnrollmentResult result)
        {
            if (_store == null)
            {
                _store = new PersonalSigilStore();
            }

            result = _session.TryFinalize(
                _canonicalBank,
                SigilName,
                string.Empty,
                SelectedFormIndex,
                SelectedElementIndex,
                SelectedBonusIndex);
            LastResult = result;

            if (!result.Succeeded)
            {
                string key = result.Status == SigilEnrollmentStatus.CollidesWithCanonicalGlyph
                    ? "sigil.forge.collision"
                    : result.Status == SigilEnrollmentStatus.InconsistentSamples
                        ? "sigil.forge.inconsistent"
                        : "sigil.forge.invalid_sample";
                SetStatus(LocalizationService.Get(key, result.ErrorMessage));
                return false;
            }

            _store.SaveAtomic(result.Record);
            SetStatus(LocalizationService.Get("sigil.forge.success", "Personal Sigil forged and saved!"));
            RefreshLabels();
            SigilForged?.Invoke(result.Record);
            return true;
        }

        private void BuildLayout()
        {
            var hostRect = transform as RectTransform;
            if (hostRect != null)
            {
                hostRect.anchorMin = Vector2.zero;
                hostRect.anchorMax = Vector2.one;
                hostRect.offsetMin = Vector2.zero;
                hostRect.offsetMax = Vector2.zero;
            }

            _panelRoot = new GameObject("ForgePanel", typeof(RectTransform), typeof(Image));
            _panelRoot.transform.SetParent(transform, false);
            var panelRect = (RectTransform)_panelRoot.transform;
            panelRect.anchorMin = new Vector2(0.5f, 0.5f);
            panelRect.anchorMax = new Vector2(0.5f, 0.5f);
            panelRect.pivot = new Vector2(0.5f, 0.5f);
            panelRect.sizeDelta = new Vector2(560f, 380f);
            var bg = _panelRoot.GetComponent<Image>();
            DarkFantasyTheme.FramePanel(bg, DarkFantasyTheme.Panel);

            _titleLabel = CreateLabel(_panelRoot.transform, "Title", new Vector2(0f, 150f), new Vector2(500f, 40f), 26, DarkFantasyTheme.Gold);
            _progressLabel = CreateLabel(_panelRoot.transform, "Progress", new Vector2(0f, 102f), new Vector2(500f, 32f), 20, DarkFantasyTheme.Ivory);
            _formLabel = CreateLabel(_panelRoot.transform, "FormLabel", new Vector2(-160f, 42f), new Vector2(155f, 32f), 18, DarkFantasyTheme.Ivory);
            _elementLabel = CreateLabel(_panelRoot.transform, "ElementLabel", new Vector2(0f, 42f), new Vector2(155f, 32f), 18, DarkFantasyTheme.Ivory);
            _bonusLabel = CreateLabel(_panelRoot.transform, "BonusLabel", new Vector2(160f, 42f), new Vector2(155f, 32f), 18, DarkFantasyTheme.Ivory);
            _statusLabel = CreateLabel(_panelRoot.transform, "Status", new Vector2(0f, -20f), new Vector2(500f, 52f), 18, DarkFantasyTheme.Muted);

            var forgeBtn = CreateButton(_panelRoot.transform, "ForgeButton", new Vector2(-95f, -118f), new Vector2(170f, 48f), DarkFantasyTheme.Action);
            forgeBtn.onClick.AddListener(() => ForgeAndSave(out _));
            _initialFocus = forgeBtn;

            var resetBtn = CreateButton(_panelRoot.transform, "ResetButton", new Vector2(95f, -118f), new Vector2(170f, 48f), DarkFantasyTheme.Slot);
            resetBtn.onClick.AddListener(ResetDraft);

            _panelRoot.SetActive(false);
            RefreshLabels();
        }

        private void RefreshLabels()
        {
            if (_titleLabel != null)
            {
                _titleLabel.text = LocalizationService.Get("sigil.forge.title", "Personal Sigil Forge");
            }
            if (_progressLabel != null)
            {
                _progressLabel.text = LocalizationService.Format(
                    "sigil.forge.progress",
                    "Sample {0}/{1}",
                    _session.SampleCount,
                    PersonalSigilEnrollment.RequiredSamples);
            }
            if (_formLabel != null)
            {
                _formLabel.text = GetFormName(SelectedFormIndex);
            }
            if (_elementLabel != null)
            {
                _elementLabel.text = GetElementName(SelectedElementIndex);
            }
            if (_bonusLabel != null)
            {
                _bonusLabel.text = GetBonusName(SelectedBonusIndex);
            }
        }

        private void SetStatus(string text)
        {
            if (_statusLabel != null)
            {
                _statusLabel.text = text;
            }
        }

        private static string GetFormName(int index)
        {
            switch (index)
            {
                case 0: return LocalizationService.Get("ultimate.form.nova", "Nova");
                case 1: return LocalizationService.Get("ultimate.form.meteor", "Meteor");
                default: return LocalizationService.Get("ultimate.form.vortex", "Vortex");
            }
        }

        private static string GetElementName(int index)
        {
            switch (index)
            {
                case 0: return LocalizationService.Get("ultimate.element.ember", "Ember");
                case 1: return LocalizationService.Get("ultimate.element.frost", "Frost");
                case 2: return LocalizationService.Get("ultimate.element.storm", "Storm");
                default: return LocalizationService.Get("ultimate.element.void", "Void");
            }
        }

        private static string GetBonusName(int index)
        {
            switch (index)
            {
                case 0: return LocalizationService.Get("ultimate.bonus.leech", "Leech");
                case 1: return LocalizationService.Get("ultimate.bonus.expose", "Expose");
                default: return LocalizationService.Get("ultimate.bonus.chain", "Chain");
            }
        }

        private static Text CreateLabel(Transform parent, string name, Vector2 pos, Vector2 size, int fontSize, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            var text = go.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = fontSize;
            text.color = color;
            text.alignment = TextAnchor.MiddleCenter;
            text.raycastTarget = false;
            return text;
        }

        private static Button CreateButton(Transform parent, string name, Vector2 pos, Vector2 size, Color tint)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;
            var img = go.GetComponent<Image>();
            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            DarkFantasyTheme.FrameButton(btn, tint);
            return btn;
        }
    }
}
