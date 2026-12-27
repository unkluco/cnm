using System;
using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Combat.UI
{
    public enum RuneInkSkinId
    {
        AshInk = 0,
        FlameScript = 1,
        FrostCrystal = 2,
        StormSigil = 3,
        VoidRift = 4
    }

    public readonly struct RuneInkSkinDefinition
    {
        public readonly RuneInkSkinId Id;
        public readonly string SkinKey;
        public readonly string NameLocKey;
        public readonly string FallbackName;
        public readonly string RequiredAchievementId;
        public readonly Color PrimaryColor;
        public readonly Color GlowColor;
        public readonly Color PerfectAccentColor;
        public readonly float WidthMultiplier;

        public RuneInkSkinDefinition(
            RuneInkSkinId id,
            string skinKey,
            string nameLocKey,
            string fallbackName,
            string requiredAchievementId,
            Color primaryColor,
            Color glowColor,
            Color perfectAccentColor,
            float widthMultiplier)
        {
            Id = id;
            SkinKey = skinKey;
            NameLocKey = nameLocKey;
            FallbackName = fallbackName;
            RequiredAchievementId = requiredAchievementId;
            PrimaryColor = primaryColor;
            GlowColor = glowColor;
            PerfectAccentColor = perfectAccentColor;
            WidthMultiplier = widthMultiplier;
        }
    }

    /// <summary>Catalog of 5 achievement-unlocked Rune Ink Trail skins persisted via PlayerPrefs.</summary>
    public static class RuneInkSkinCatalog
    {
        public const int SkinCount = 5;
        public const string SelectedSkinPrefKey = "lightsouls.rune.ink_skin";

        public static readonly RuneInkSkinDefinition[] All =
        {
            new RuneInkSkinDefinition(
                RuneInkSkinId.AshInk,
                "ash_ink",
                "inkskin.ash_ink.name",
                "Mực Tro",
                null,
                new Color32(215, 224, 228, 255),
                new Color32(117, 232, 217, 255),
                new Color32(236, 188, 101, 255),
                1.00f),
            new RuneInkSkinDefinition(
                RuneInkSkinId.FlameScript,
                "flame_script",
                "inkskin.flame_script.name",
                "Hỏa Văn",
                "rune_apprentice",
                new Color32(255, 146, 72, 255),
                new Color32(255, 78, 36, 255),
                new Color32(255, 232, 130, 255),
                1.08f),
            new RuneInkSkinDefinition(
                RuneInkSkinId.FrostCrystal,
                "frost_crystal",
                "inkskin.frost_crystal.name",
                "Hàn Tinh",
                "dash_dancer",
                new Color32(158, 228, 255, 255),
                new Color32(82, 174, 255, 255),
                new Color32(236, 250, 255, 255),
                1.04f),
            new RuneInkSkinDefinition(
                RuneInkSkinId.StormSigil,
                "storm_sigil",
                "inkskin.storm_sigil.name",
                "Lôi Ấn",
                "dungeon_conqueror",
                new Color32(250, 236, 128, 255),
                new Color32(124, 198, 255, 255),
                new Color32(255, 255, 220, 255),
                1.10f),
            new RuneInkSkinDefinition(
                RuneInkSkinId.VoidRift,
                "void_rift",
                "inkskin.void_rift.name",
                "Hư Không",
                "boss_slayer",
                new Color32(194, 132, 255, 255),
                new Color32(118, 56, 220, 255),
                new Color32(255, 168, 240, 255),
                1.12f)
        };

        private static RuneInkSkinId _selectedSkin = RuneInkSkinId.AshInk;
        private static bool _loaded;
        private static string _loadedPlayerId = string.Empty;

        public static event Action<RuneInkSkinDefinition> SkinChanged;

        public static RuneInkSkinId SelectedSkin
        {
            get
            {
                EnsureLoaded();
                return _selectedSkin;
            }
        }

        public static RuneInkSkinDefinition ActiveDefinition => Get(SelectedSkin);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            SkinChanged = null;
            _loaded = false;
            _loadedPlayerId = string.Empty;
            _selectedSkin = RuneInkSkinId.AshInk;
        }

        public static void ResetForTests()
        {
            SkinChanged = null;
            _selectedSkin = RuneInkSkinId.AshInk;
            _loadedPlayerId = AccountStorageScope.SanitizePlayerId(AccountStorageScope.ActivePlayerId);
            _loaded = true;
        }

        public static RuneInkSkinDefinition Get(RuneInkSkinId id)
        {
            int idx = (int)id;
            if (idx >= 0 && idx < All.Length)
            {
                return All[idx];
            }
            return All[0];
        }

        public static bool IsUnlocked(RuneInkSkinId id, Func<string, bool> hasAchievement)
        {
            RuneInkSkinDefinition def = Get(id);
            if (string.IsNullOrEmpty(def.RequiredAchievementId))
            {
                return true;
            }
            return hasAchievement != null && hasAchievement(def.RequiredAchievementId);
        }

        public static bool TrySelectSkin(RuneInkSkinId id, Func<string, bool> hasAchievement, bool persist = true)
        {
            if (!IsUnlocked(id, hasAchievement))
            {
                return false;
            }

            _selectedSkin = id;
            _loadedPlayerId = AccountStorageScope.SanitizePlayerId(AccountStorageScope.ActivePlayerId);
            _loaded = true;
            if (persist && !AccountStorageScope.IsLocalAdmin)
            {
                PlayerPrefs.SetInt(AccountStorageScope.GetAccountPrefKey(SelectedSkinPrefKey), (int)id);
            }

            SkinChanged?.Invoke(Get(id));
            return true;
        }

        private static void EnsureLoaded()
        {
            string currentScope = AccountStorageScope.SanitizePlayerId(AccountStorageScope.ActivePlayerId);
            if (_loaded && string.Equals(_loadedPlayerId, currentScope, StringComparison.Ordinal))
            {
                return;
            }
            _loaded = true;
            _loadedPlayerId = currentScope;
            int raw = AccountStorageScope.IsLocalAdmin
                ? 0
                : PlayerPrefs.GetInt(AccountStorageScope.GetAccountPrefKey(SelectedSkinPrefKey), 0);
            _selectedSkin = (raw >= 0 && raw < SkinCount) ? (RuneInkSkinId)raw : RuneInkSkinId.AshInk;
        }
    }
}
