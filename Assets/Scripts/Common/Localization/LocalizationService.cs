using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace LightSouls.Common.Localization
{
    [Serializable]
    public sealed class LocalizationEntry
    {
        public string key = string.Empty;
        public string value = string.Empty;
    }

    [Serializable]
    public sealed class LocalizationTableFile
    {
        public List<LocalizationEntry> entries = new List<LocalizationEntry>();
    }

    /// <summary>
    /// Lightweight zero-package JSON localization service with VI default, instant runtime switching,
    /// PlayerPrefs persistence, fallback chain (active -> VI -> fallback/key), and safe formatting.
    /// </summary>
    public static class LocalizationService
    {
        public const string LanguagePrefKey = "settings.language";
        private const string ResourcePrefix = "Localization/strings_";

        private static readonly Dictionary<AppLanguage, Dictionary<string, string>> Cache =
            new Dictionary<AppLanguage, Dictionary<string, string>>();

        private static AppLanguage _current = AppLanguage.Vi;
        private static bool _initialized;

        public static AppLanguage CurrentLanguage
        {
            get
            {
                EnsureInitialized();
                return _current;
            }
        }

        public static event Action<AppLanguage> LanguageChanged;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnDomainReload()
        {
            LanguageChanged = null;
            Cache.Clear();
            _initialized = false;
            _current = AppLanguage.Vi;
        }

        public static void EnsureInitialized()
        {
            if (_initialized)
            {
                return;
            }

            _initialized = true;
            string saved = PlayerPrefs.GetString(LanguagePrefKey, "vi");
            _current = AppLanguageExtensions.TryParse(saved, out AppLanguage parsed) ? parsed : AppLanguage.Vi;
        }

        public static void SetLanguage(AppLanguage language, bool persist = true)
        {
            EnsureInitialized();
            if (_current == language)
            {
                if (persist)
                {
                    PlayerPrefs.SetString(LanguagePrefKey, language.Code());
                }
                return;
            }

            _current = language;
            if (persist)
            {
                PlayerPrefs.SetString(LanguagePrefKey, language.Code());
                PlayerPrefs.Save();
            }

            LanguageChanged?.Invoke(_current);
        }

        public static AppLanguage ToggleLanguage(bool persist = true)
        {
            AppLanguage next = CurrentLanguage == AppLanguage.Vi ? AppLanguage.En : AppLanguage.Vi;
            SetLanguage(next, persist);
            return next;
        }

        public static string Get(string key, string fallback = null)
        {
            if (string.IsNullOrEmpty(key))
            {
                return fallback ?? string.Empty;
            }

            EnsureInitialized();

            Dictionary<string, string> active = GetTable(_current);
            if (active.TryGetValue(key, out string value) && !string.IsNullOrEmpty(value))
            {
                return value;
            }

            if (_current != AppLanguage.Vi)
            {
                Dictionary<string, string> viTable = GetTable(AppLanguage.Vi);
                if (viTable.TryGetValue(key, out string viValue) && !string.IsNullOrEmpty(viValue))
                {
                    return viValue;
                }
            }

            return fallback ?? ("[" + key + "]");
        }

        public static string Format(string key, string fallbackTemplate, params object[] args)
        {
            string template = Get(key, fallbackTemplate);
            if (args == null || args.Length == 0)
            {
                return template;
            }

            try
            {
                return string.Format(CultureInfo.InvariantCulture, template, args);
            }
            catch (FormatException)
            {
                return template;
            }
        }

        public static void ResetForTests()
        {
            LanguageChanged = null;
            Cache.Clear();
            _current = AppLanguage.Vi;
            _initialized = true;
        }

        public static Dictionary<string, string> LoadTableRaw(AppLanguage language, out int duplicateCount)
        {
            duplicateCount = 0;
            var table = new Dictionary<string, string>(StringComparer.Ordinal);
            TextAsset asset = Resources.Load<TextAsset>(ResourcePrefix + language.Code());
            if (asset == null || string.IsNullOrWhiteSpace(asset.text))
            {
                return table;
            }

            LocalizationTableFile parsed = JsonUtility.FromJson<LocalizationTableFile>(asset.text);
            if (parsed == null || parsed.entries == null)
            {
                return table;
            }

            for (int i = 0; i < parsed.entries.Count; i++)
            {
                LocalizationEntry entry = parsed.entries[i];
                if (entry == null || string.IsNullOrWhiteSpace(entry.key))
                {
                    continue;
                }

                if (table.ContainsKey(entry.key))
                {
                    duplicateCount++;
                }
                table[entry.key] = entry.value ?? string.Empty;
            }

            return table;
        }

        private static Dictionary<string, string> GetTable(AppLanguage language)
        {
            if (Cache.TryGetValue(language, out Dictionary<string, string> cached))
            {
                return cached;
            }

            Dictionary<string, string> loaded = LoadTableRaw(language, out _);
            Cache[language] = loaded;
            return loaded;
        }
    }
}
