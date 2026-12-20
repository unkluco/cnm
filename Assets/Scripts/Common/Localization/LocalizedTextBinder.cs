using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LightSouls.Common.Localization
{
    /// <summary>
    /// Updates a TMP_Text or legacy UI Text immediately whenever LocalizationService.LanguageChanged fires.
    /// Safely guards event subscriptions across enable/disable/destroy lifecycles.
    /// </summary>
    public sealed class LocalizedTextBinder : MonoBehaviour
    {
        [SerializeField] private string localizationKey;
        [SerializeField] private TMP_Text tmpTarget;
        [SerializeField] private Text uiTextTarget;

        private bool _subscribed;

        public string LocalizationKey => localizationKey;

        private void Awake()
        {
            ResolveTargets();
        }

        private void OnEnable()
        {
            ResolveTargets();
            Subscribe();
            Refresh();
        }

        private void Start()
        {
            ResolveTargets();
            Subscribe();
            Refresh();
        }

        private void OnDisable()
        {
            Unsubscribe();
        }

        private void OnDestroy()
        {
            Unsubscribe();
        }

        public void SetKey(string key)
        {
            localizationKey = key;
            Refresh();
        }

        public void Refresh()
        {
            if (string.IsNullOrEmpty(localizationKey))
            {
                return;
            }

            ResolveTargets();
            string text = LocalizationService.Get(localizationKey);
            if (tmpTarget != null)
            {
                tmpTarget.text = text;
            }
            if (uiTextTarget != null)
            {
                uiTextTarget.text = text;
            }
        }

        private void ResolveTargets()
        {
            if (tmpTarget == null)
            {
                tmpTarget = GetComponent<TMP_Text>();
            }
            if (uiTextTarget == null)
            {
                uiTextTarget = GetComponent<Text>();
            }
        }

        private void Subscribe()
        {
            if (_subscribed)
            {
                return;
            }

            LocalizationService.LanguageChanged += HandleLanguageChanged;
            _subscribed = true;
        }

        private void Unsubscribe()
        {
            if (!_subscribed)
            {
                return;
            }

            LocalizationService.LanguageChanged -= HandleLanguageChanged;
            _subscribed = false;
        }

        private void HandleLanguageChanged(AppLanguage language)
        {
            Refresh();
        }
    }
}
