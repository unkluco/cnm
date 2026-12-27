using System;

namespace LightSouls.Common.Localization
{
    public enum AppLanguage
    {
        Vi = 0,
        En = 1
    }

    public static class AppLanguageExtensions
    {
        public static string Code(this AppLanguage language)
        {
            return language == AppLanguage.En ? "en" : "vi";
        }

        public static string DisplayName(this AppLanguage language)
        {
            return language == AppLanguage.En ? "English" : "Tiếng Việt";
        }

        public static bool TryParse(string code, out AppLanguage language)
        {
            if (string.Equals(code, "en", StringComparison.OrdinalIgnoreCase))
            {
                language = AppLanguage.En;
                return true;
            }
            if (string.Equals(code, "vi", StringComparison.OrdinalIgnoreCase))
            {
                language = AppLanguage.Vi;
                return true;
            }
            language = AppLanguage.Vi;
            return false;
        }
    }
}
