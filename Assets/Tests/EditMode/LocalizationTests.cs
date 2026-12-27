using System.Collections.Generic;
using System.Text.RegularExpressions;
using LightSouls.Combat.Runes;
using LightSouls.Common.Localization;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace LightSouls.MapGeneration.Tests
{
    public sealed class LocalizationTests
    {
        private static readonly Regex PlaceholderPattern = new Regex(@"\{(\d+)\}", RegexOptions.Compiled);
        private string _prevLangPref;
        private bool _hadLangPref;

        [SetUp]
        public void SetUp()
        {
            _hadLangPref = PlayerPrefs.HasKey(LocalizationService.LanguagePrefKey);
            _prevLangPref = PlayerPrefs.GetString(LocalizationService.LanguagePrefKey, "vi");
            LocalizationService.ResetForTests();
        }

        [TearDown]
        public void TearDown()
        {
            LocalizationService.ResetForTests();
            if (_hadLangPref)
            {
                PlayerPrefs.SetString(LocalizationService.LanguagePrefKey, _prevLangPref);
            }
            else
            {
                PlayerPrefs.DeleteKey(LocalizationService.LanguagePrefKey);
            }
        }

        [Test]
        public void StringTables_HaveExactKeyParity_NoDuplicates_NoEmpties_AndMatchingPlaceholders()
        {
            Dictionary<string, string> vi = LocalizationService.LoadTableRaw(AppLanguage.Vi, out int viDups);
            Dictionary<string, string> en = LocalizationService.LoadTableRaw(AppLanguage.En, out int enDups);

            Assert.GreaterOrEqual(vi.Count, 40, "Expected comprehensive VI localization table.");
            Assert.AreEqual(0, viDups, "Duplicate keys found in strings_vi.json.");
            Assert.AreEqual(0, enDups, "Duplicate keys found in strings_en.json.");
            Assert.AreEqual(vi.Count, en.Count, "VI and EN key counts must match exactly.");

            foreach (var kvp in vi)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(kvp.Value), $"Empty VI value for key: {kvp.Key}");
                Assert.IsTrue(en.ContainsKey(kvp.Key), $"Missing EN translation for key: {kvp.Key}");
                Assert.IsFalse(string.IsNullOrWhiteSpace(en[kvp.Key]), $"Empty EN value for key: {kvp.Key}");

                HashSet<string> viPlaceholders = ExtractPlaceholders(kvp.Value);
                HashSet<string> enPlaceholders = ExtractPlaceholders(en[kvp.Key]);
                Assert.IsTrue(
                    viPlaceholders.SetEquals(enPlaceholders),
                    $"Placeholder mismatch for key '{kvp.Key}': VI=[{string.Join(",", viPlaceholders)}] EN=[{string.Join(",", enPlaceholders)}]");
            }
        }

        [Test]
        public void LocalizationService_SwitchesInstantly_FallsBackSafely_AndHandlesBadFormatArgs()
        {
            int changes = 0;
            AppLanguage last = AppLanguage.Vi;
            LocalizationService.LanguageChanged += lang => { changes++; last = lang; };

            Assert.AreEqual("Chơi ngay", LocalizationService.Get("menu.play"));

            LocalizationService.SetLanguage(AppLanguage.En, persist: false);
            Assert.AreEqual(1, changes);
            Assert.AreEqual(AppLanguage.En, last);
            Assert.AreEqual("Play", LocalizationService.Get("menu.play"));

            Assert.AreEqual("[does.not.exist]", LocalizationService.Get("does.not.exist"));
            Assert.AreEqual("fallback-text", LocalizationService.Get("does.not.exist", "fallback-text"));

            // Format with fewer args than placeholders must not throw FormatException.
            string safe = LocalizationService.Format("daily.offline_pending", "Offline ({0} queued)");
            Assert.IsNotEmpty(safe);
            string mismatched = LocalizationService.Format("telemetry.fps_label", "FPS: {0} ({1} ms)", "60.0");
            Assert.AreEqual("FPS: {0} ({1} ms)", mismatched);
        }

        [Test]
        public void RuneFeedbackFormatter_LocalizesAcrossViAndEn()
        {
            LocalizationService.SetLanguage(AppLanguage.Vi, persist: false);
            RuneFeedbackMessage vi = RuneFeedbackFormatter.FormatMatch(new RuneMatch(RuneRecognitionStatus.TooShort));
            Assert.AreEqual("Nét quá ngắn", vi.Title);

            LocalizationService.SetLanguage(AppLanguage.En, persist: false);
            RuneFeedbackMessage en = RuneFeedbackFormatter.FormatMatch(new RuneMatch(RuneRecognitionStatus.TooShort));
            Assert.AreEqual("Stroke too short", en.Title);
            Assert.IsTrue(en.IsError);
        }

        [Test]
        public void LocalizedTextBinder_UpdatesUiTextOnLanguageSwitch()
        {
            var go = new GameObject("LocalizedLabelTest", typeof(Text), typeof(LocalizedTextBinder));
            var onEnable = typeof(LocalizedTextBinder).GetMethod("OnEnable", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var onDisable = typeof(LocalizedTextBinder).GetMethod("OnDisable", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            try
            {
                var label = go.GetComponent<Text>();
                var binder = go.GetComponent<LocalizedTextBinder>();
                onEnable.Invoke(binder, null);
                binder.SetKey("menu.settings");

                Assert.AreEqual("Cài đặt", label.text);
                LocalizationService.SetLanguage(AppLanguage.En, persist: false);
                Assert.AreEqual("Settings", label.text);
                LocalizationService.SetLanguage(AppLanguage.Vi, persist: false);
                Assert.AreEqual("Cài đặt", label.text);
            }
            finally
            {
                if (onDisable != null) onDisable.Invoke(go.GetComponent<LocalizedTextBinder>(), null);
                Object.DestroyImmediate(go);
            }
        }

        private static HashSet<string> ExtractPlaceholders(string text)
        {
            var result = new HashSet<string>();
            MatchCollection matches = PlaceholderPattern.Matches(text ?? string.Empty);
            for (int i = 0; i < matches.Count; i++)
            {
                result.Add(matches[i].Groups[1].Value);
            }
            return result;
        }
    }
}
