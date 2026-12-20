using System;
using System.Collections.Generic;
using LightSouls.Combat.Runes;

namespace LightSouls.Game.Progression
{
    [Serializable]
    public sealed class RuneMasteryRecord
    {
        public string glyphId = string.Empty;
        public int castCount;
    }

    [Serializable]
    public sealed class PlayerProgressionState
    {
        public const int CurrentSchemaVersion = 1;
        public const int MaxMasteryLevel = 5;

        public int schemaVersion = CurrentSchemaVersion;
        public int progressionVersion;
        public int roomsCleared;
        public int bossesDefeated;
        public int dailyRunsCompleted;
        public List<RuneMasteryRecord> runeMastery = new List<RuneMasteryRecord>();
        public List<string> unlockedAchievementIds = new List<string>();
        public string updatedAtUtc = string.Empty;

        public static int ComputeMasteryLevel(int castCount)
        {
            if (castCount >= 75) return 5;
            if (castCount >= 35) return 4;
            if (castCount >= 15) return 3;
            if (castCount >= 5) return 2;
            if (castCount >= 1) return 1;
            return 0;
        }

        public int GetCastCount(string glyphId)
        {
            if (string.IsNullOrEmpty(glyphId) || runeMastery == null)
            {
                return 0;
            }

            for (int i = 0; i < runeMastery.Count; i++)
            {
                RuneMasteryRecord rec = runeMastery[i];
                if (rec != null && string.Equals(rec.glyphId, glyphId, StringComparison.OrdinalIgnoreCase))
                {
                    return Math.Max(0, rec.castCount);
                }
            }

            return 0;
        }

        public int GetTotalRuneCasts()
        {
            if (runeMastery == null)
            {
                return 0;
            }

            int total = 0;
            for (int i = 0; i < runeMastery.Count; i++)
            {
                RuneMasteryRecord rec = runeMastery[i];
                if (rec != null && rec.castCount > 0)
                {
                    total += rec.castCount;
                }
            }
            return total;
        }

        public void SetCastCount(string glyphId, int count)
        {
            if (string.IsNullOrWhiteSpace(glyphId))
            {
                return;
            }

            string normalized = glyphId.Trim().ToLowerInvariant();
            int safe = Math.Max(0, count);
            if (runeMastery == null)
            {
                runeMastery = new List<RuneMasteryRecord>();
            }

            for (int i = 0; i < runeMastery.Count; i++)
            {
                RuneMasteryRecord rec = runeMastery[i];
                if (rec != null && string.Equals(rec.glyphId, normalized, StringComparison.OrdinalIgnoreCase))
                {
                    rec.glyphId = normalized;
                    rec.castCount = safe;
                    return;
                }
            }

            runeMastery.Add(new RuneMasteryRecord { glyphId = normalized, castCount = safe });
        }

        public int IncrementRuneCast(RuneGlyph glyph)
        {
            string id = RuneGlyphs.Id(glyph);
            int next = GetCastCount(id) + 1;
            SetCastCount(id, next);
            return next;
        }

        public bool HasAchievement(string id)
        {
            if (string.IsNullOrEmpty(id) || unlockedAchievementIds == null)
            {
                return false;
            }

            for (int i = 0; i < unlockedAchievementIds.Count; i++)
            {
                if (string.Equals(unlockedAchievementIds[i], id, StringComparison.Ordinal))
                {
                    return true;
                }
            }
            return false;
        }

        public bool AddAchievement(string id)
        {
            if (string.IsNullOrWhiteSpace(id) || HasAchievement(id))
            {
                return false;
            }

            if (unlockedAchievementIds == null)
            {
                unlockedAchievementIds = new List<string>();
            }
            unlockedAchievementIds.Add(id.Trim());
            return true;
        }

        public PlayerProgressionState Clone()
        {
            var copy = new PlayerProgressionState
            {
                schemaVersion = schemaVersion,
                progressionVersion = progressionVersion,
                roomsCleared = Math.Max(0, roomsCleared),
                bossesDefeated = Math.Max(0, bossesDefeated),
                dailyRunsCompleted = Math.Max(0, dailyRunsCompleted),
                updatedAtUtc = updatedAtUtc ?? string.Empty
            };

            if (runeMastery != null)
            {
                for (int i = 0; i < runeMastery.Count; i++)
                {
                    RuneMasteryRecord rec = runeMastery[i];
                    if (rec != null && !string.IsNullOrWhiteSpace(rec.glyphId))
                    {
                        copy.runeMastery.Add(new RuneMasteryRecord
                        {
                            glyphId = rec.glyphId.Trim().ToLowerInvariant(),
                            castCount = Math.Max(0, rec.castCount)
                        });
                    }
                }
            }

            if (unlockedAchievementIds != null)
            {
                for (int i = 0; i < unlockedAchievementIds.Count; i++)
                {
                    copy.AddAchievement(unlockedAchievementIds[i]);
                }
            }

            return copy;
        }

        /// <summary>
        /// Monotonic max-merge ensuring multi-device sync never loses rune casts, clears, or unlocked achievements.
        /// </summary>
        public static PlayerProgressionState MergeMonotonic(PlayerProgressionState a, PlayerProgressionState b)
        {
            var merged = new PlayerProgressionState
            {
                schemaVersion = CurrentSchemaVersion,
                progressionVersion = Math.Max(a != null ? a.progressionVersion : 0, b != null ? b.progressionVersion : 0),
                roomsCleared = Math.Max(a != null ? Math.Max(0, a.roomsCleared) : 0, b != null ? Math.Max(0, b.roomsCleared) : 0),
                bossesDefeated = Math.Max(a != null ? Math.Max(0, a.bossesDefeated) : 0, b != null ? Math.Max(0, b.bossesDefeated) : 0),
                dailyRunsCompleted = Math.Max(a != null ? Math.Max(0, a.dailyRunsCompleted) : 0, b != null ? Math.Max(0, b.dailyRunsCompleted) : 0),
                updatedAtUtc = DateTime.UtcNow.ToString("O")
            };

            if (a != null && a.runeMastery != null)
            {
                for (int i = 0; i < a.runeMastery.Count; i++)
                {
                    RuneMasteryRecord rec = a.runeMastery[i];
                    if (rec != null && !string.IsNullOrWhiteSpace(rec.glyphId))
                    {
                        merged.SetCastCount(rec.glyphId, Math.Max(merged.GetCastCount(rec.glyphId), rec.castCount));
                    }
                }
            }

            if (b != null && b.runeMastery != null)
            {
                for (int i = 0; i < b.runeMastery.Count; i++)
                {
                    RuneMasteryRecord rec = b.runeMastery[i];
                    if (rec != null && !string.IsNullOrWhiteSpace(rec.glyphId))
                    {
                        merged.SetCastCount(rec.glyphId, Math.Max(merged.GetCastCount(rec.glyphId), rec.castCount));
                    }
                }
            }

            if (a != null && a.unlockedAchievementIds != null)
            {
                for (int i = 0; i < a.unlockedAchievementIds.Count; i++)
                {
                    merged.AddAchievement(a.unlockedAchievementIds[i]);
                }
            }

            if (b != null && b.unlockedAchievementIds != null)
            {
                for (int i = 0; i < b.unlockedAchievementIds.Count; i++)
                {
                    merged.AddAchievement(b.unlockedAchievementIds[i]);
                }
            }

            return merged;
        }
    }
}
