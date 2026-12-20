using System;
using System.Collections.Generic;
using LightSouls.Combat.Runes;

namespace LightSouls.Game.Progression
{
    public readonly struct AchievementDefinition
    {
        public readonly string Id;
        public readonly string Title;
        public readonly string Description;

        public AchievementDefinition(string id, string title, string description)
        {
            Id = id;
            Title = title;
            Description = description;
        }
    }

    public static class AchievementCatalog
    {
        public const string RuneApprenticeId = "rune_apprentice";
        public const string DashDancerId = "dash_dancer";
        public const string DungeonConquerorId = "dungeon_conqueror";
        public const string BossSlayerId = "boss_slayer";
        public const string DailyWarriorId = "daily_warrior";

        public static readonly AchievementDefinition[] All =
        {
            new AchievementDefinition(RuneApprenticeId, "Học Đồ Cổ Ngữ", "Thi triển thành công 10 cổ ngữ bất kỳ."),
            new AchievementDefinition(DashDancerId, "Vũ Điệu Lướt Né", "Dùng cổ ngữ Lướt Né (/) thành công 5 lần."),
            new AchievementDefinition(DungeonConquerorId, "Chinh Phục Hầm Ngục", "Dọn sạch 5 phòng chiến đấu."),
            new AchievementDefinition(BossSlayerId, "Thợ Săn Boss", "Hạ gục Boss đầu tiên trong hầm ngục."),
            new AchievementDefinition(DailyWarriorId, "Chiến Binh Hằng Ngày", "Hoàn thành 1 lượt Daily Run.")
        };

        public static List<string> EvaluateUnlocks(PlayerProgressionState state)
        {
            var newlyUnlocked = new List<string>();
            if (state == null)
            {
                return newlyUnlocked;
            }

            TryUnlock(state, RuneApprenticeId, state.GetTotalRuneCasts() >= 10, newlyUnlocked);
            TryUnlock(state, DashDancerId, state.GetCastCount(RuneGlyphs.Id(RuneGlyph.Diagonal)) >= 5, newlyUnlocked);
            TryUnlock(state, DungeonConquerorId, state.roomsCleared >= 5, newlyUnlocked);
            TryUnlock(state, BossSlayerId, state.bossesDefeated >= 1, newlyUnlocked);
            TryUnlock(state, DailyWarriorId, state.dailyRunsCompleted >= 1, newlyUnlocked);

            return newlyUnlocked;
        }

        public static bool TryFind(string id, out AchievementDefinition definition)
        {
            for (int i = 0; i < All.Length; i++)
            {
                if (string.Equals(All[i].Id, id, StringComparison.Ordinal))
                {
                    definition = All[i];
                    return true;
                }
            }
            definition = default;
            return false;
        }

        private static void TryUnlock(
            PlayerProgressionState state,
            string id,
            bool condition,
            List<string> newlyUnlocked)
        {
            if (condition && state.AddAchievement(id))
            {
                newlyUnlocked.Add(id);
            }
        }
    }
}
