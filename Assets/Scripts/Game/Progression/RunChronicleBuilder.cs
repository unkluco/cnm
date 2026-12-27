using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using LightSouls.Common.Localization;
using UnityEngine;

namespace LightSouls.Game.Progression
{
    public struct RunChronicleInput
    {
        public int Seed;
        public string UtcDay;
        public bool IsDailyRun;
        public bool Victory;
        public string DungeonId;
        public int TotalRuneCasts;
        public int PerfectInkCasts;
        public int RuneClashSuccesses;
        public int RuneClashAttempts;
        public string BestFusionId;
        public int BestFusionCount;
        public List<string> DefeatedBossIds;
        public List<string> CovenantIds;
        public int Score;
        public int DurationSeconds;
    }

    [Serializable]
    public sealed class RunChronicleData
    {
        public int schemaVersion = 1;
        public int seed;
        public string utcDay = string.Empty;
        public bool isDailyRun;
        public bool victory;
        public string dungeonId = string.Empty;
        public string calligraphyGrade = "C";
        public int gradeScore;
        public int totalRuneCasts;
        public int perfectInkCasts;
        public int perfectInkPercent;
        public int runeClashSuccesses;
        public int runeClashAttempts;
        public string bestFusionId = string.Empty;
        public int bestFusionCount;
        public List<string> defeatedBossIds = new List<string>();
        public List<string> covenantIds = new List<string>();
        public int score;
        public int durationSeconds;
        public string shareCode = string.Empty;
    }

    /// <summary>
    /// Deterministic Run Chronicle builder, S/A/B/C Calligraphy Grade scorer,
    /// and shareable code/JSON serializer.
    /// </summary>
    public static class RunChronicleBuilder
    {
        public const int MaxShareJsonBytes = 8192;

        public static string EvaluateCalligraphyGrade(
            int totalRuneCasts,
            int perfectInkCasts,
            int runeClashSuccesses,
            int runeClashAttempts,
            int bossesDefeated,
            int bestFusionCount,
            int covenantCount,
            out int numericScore)
        {
            float perfectRatio = totalRuneCasts > 0
                ? Mathf.Clamp01((float)Math.Max(0, perfectInkCasts) / totalRuneCasts)
                : 0f;
            float perfectPts = perfectRatio * 50f;

            float clashPts;
            if (runeClashAttempts > 0)
            {
                float clashRatio = Mathf.Clamp01((float)Math.Max(0, runeClashSuccesses) / runeClashAttempts);
                clashPts = clashRatio * 24f + Mathf.Min(6f, Math.Max(0, runeClashSuccesses) * 2f);
            }
            else
            {
                clashPts = Mathf.Min(30f, Math.Max(0, runeClashSuccesses) * 10f);
            }

            float bossPts = Mathf.Min(12f, Math.Max(0, bossesDefeated) * 6f);
            float fusionPts = Mathf.Min(8f, Math.Max(0, bestFusionCount) * 2f);
            float pactPts = Mathf.Min(6f, Math.Max(0, covenantCount) * 2f);

            numericScore = Mathf.Clamp(Mathf.RoundToInt(perfectPts + clashPts + bossPts + fusionPts + pactPts), 0, 100);
            if (numericScore >= 85) return "S";
            if (numericScore >= 68) return "A";
            if (numericScore >= 48) return "B";
            return "C";
        }

        public static RunChronicleData Build(RunChronicleInput input)
        {
            var bosses = input.DefeatedBossIds != null ? new List<string>(input.DefeatedBossIds) : new List<string>();
            var covenants = input.CovenantIds != null ? new List<string>(input.CovenantIds) : new List<string>();
            int totalCasts = Math.Max(0, input.TotalRuneCasts);
            int perfectCasts = Mathf.Clamp(input.PerfectInkCasts, 0, totalCasts);
            int perfectPct = totalCasts > 0 ? Mathf.RoundToInt((perfectCasts * 100f) / totalCasts) : 0;

            string grade = EvaluateCalligraphyGrade(
                totalCasts,
                perfectCasts,
                input.RuneClashSuccesses,
                input.RuneClashAttempts,
                bosses.Count,
                input.BestFusionCount,
                covenants.Count,
                out int numericScore);

            var data = new RunChronicleData
            {
                schemaVersion = 1,
                seed = input.Seed,
                utcDay = input.UtcDay ?? string.Empty,
                isDailyRun = input.IsDailyRun,
                victory = input.Victory,
                dungeonId = input.DungeonId ?? string.Empty,
                calligraphyGrade = grade,
                gradeScore = numericScore,
                totalRuneCasts = totalCasts,
                perfectInkCasts = perfectCasts,
                perfectInkPercent = perfectPct,
                runeClashSuccesses = Math.Max(0, input.RuneClashSuccesses),
                runeClashAttempts = Math.Max(input.RuneClashSuccesses, input.RuneClashAttempts),
                bestFusionId = string.IsNullOrEmpty(input.BestFusionId) ? string.Empty : SanitizeToken(input.BestFusionId, 32),
                bestFusionCount = Math.Max(0, input.BestFusionCount),
                defeatedBossIds = bosses,
                covenantIds = covenants,
                score = Math.Max(0, input.Score),
                durationSeconds = Math.Max(0, input.DurationSeconds)
            };

            data.shareCode = ToShareCode(data);
            return data;
        }

        public static string ToShareCode(RunChronicleData data)
        {
            if (data == null)
            {
                return string.Empty;
            }

            string fusion = string.IsNullOrEmpty(data.bestFusionId) ? "none" : SanitizeToken(data.bestFusionId, 24);
            string bosses = data.defeatedBossIds != null ? data.defeatedBossIds.Count.ToString(CultureInfo.InvariantCulture) : "0";
            string pacts = data.covenantIds != null ? data.covenantIds.Count.ToString(CultureInfo.InvariantCulture) : "0";

            return string.Format(
                CultureInfo.InvariantCulture,
                "LS1|{0}|{1}|PI{2}|RC{3}|F{4}x{5}|B{6}|P{7}|S{8}",
                data.calligraphyGrade ?? "C",
                data.seed,
                data.perfectInkPercent,
                data.runeClashSuccesses,
                fusion,
                data.bestFusionCount,
                bosses,
                pacts,
                data.score);
        }

        public static bool TryParseShareCode(string code, out RunChronicleData summary)
        {
            summary = null;
            if (string.IsNullOrWhiteSpace(code))
            {
                return false;
            }

            string[] parts = code.Trim().Split('|');
            if (parts.Length != 9 || parts[0] != "LS1")
            {
                return false;
            }

            string grade = parts[1];
            if (grade != "S" && grade != "A" && grade != "B" && grade != "C")
            {
                return false;
            }

            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seed))
            {
                return false;
            }
            if (!parts[3].StartsWith("PI", StringComparison.Ordinal) ||
                !int.TryParse(parts[3].Substring(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int piPct))
            {
                return false;
            }
            if (!parts[4].StartsWith("RC", StringComparison.Ordinal) ||
                !int.TryParse(parts[4].Substring(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int rc))
            {
                return false;
            }
            if (!parts[5].StartsWith("F", StringComparison.Ordinal))
            {
                return false;
            }
            int xIdx = parts[5].LastIndexOf('x');
            if (xIdx <= 1 ||
                !int.TryParse(parts[5].Substring(xIdx + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int fusionCount))
            {
                return false;
            }
            string fusionId = parts[5].Substring(1, xIdx - 1);
            if (!parts[8].StartsWith("S", StringComparison.Ordinal) ||
                !int.TryParse(parts[8].Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int score))
            {
                return false;
            }

            summary = new RunChronicleData
            {
                schemaVersion = 1,
                calligraphyGrade = grade,
                seed = seed,
                perfectInkPercent = Mathf.Clamp(piPct, 0, 100),
                runeClashSuccesses = Math.Max(0, rc),
                bestFusionId = fusionId == "none" ? string.Empty : fusionId,
                bestFusionCount = Math.Max(0, fusionCount),
                score = Math.Max(0, score),
                shareCode = code.Trim()
            };
            return true;
        }

        public static string ToShareJson(RunChronicleData data)
        {
            if (data == null)
            {
                return string.Empty;
            }
            return JsonUtility.ToJson(data);
        }

        public static bool TryFromShareJson(string json, out RunChronicleData data, out string error)
        {
            data = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "Chronicle JSON is empty.";
                return false;
            }
            if (Encoding.UTF8.GetByteCount(json) > MaxShareJsonBytes)
            {
                error = "Chronicle JSON exceeds 8 KB limit.";
                return false;
            }

            try
            {
                RunChronicleData parsed = JsonUtility.FromJson<RunChronicleData>(json);
                if (parsed == null)
                {
                    error = "Chronicle JSON deserialized to null.";
                    return false;
                }
                if (parsed.defeatedBossIds == null) parsed.defeatedBossIds = new List<string>();
                if (parsed.covenantIds == null) parsed.covenantIds = new List<string>();
                if (string.IsNullOrEmpty(parsed.shareCode))
                {
                    parsed.shareCode = ToShareCode(parsed);
                }
                data = parsed;
                error = null;
                return true;
            }
            catch (Exception ex)
            {
                error = "Chronicle JSON parse failed: " + ex.Message;
                return false;
            }
        }

        public static string FormatLocalizedSummary(RunChronicleData data)
        {
            if (data == null)
            {
                return string.Empty;
            }

            string noneLabel = LocalizationService.Get("chronicle.none", "Không có");
            string fusionText = string.IsNullOrEmpty(data.bestFusionId) || data.bestFusionCount <= 0
                ? noneLabel
                : data.bestFusionId + " x" + data.bestFusionCount;
            string bossesText = data.defeatedBossIds != null && data.defeatedBossIds.Count > 0
                ? string.Join(", ", data.defeatedBossIds.ToArray())
                : noneLabel;
            string pactsText = data.covenantIds != null && data.covenantIds.Count > 0
                ? string.Join(", ", data.covenantIds.ToArray())
                : noneLabel;

            return string.Join("\n", new[]
            {
                LocalizationService.Format("chronicle.seed_fmt", "Seed: {0}", data.seed),
                LocalizationService.Format("chronicle.grade_fmt", "Hạng Thư Pháp: {0} ({1}/100)", data.calligraphyGrade, data.gradeScore),
                LocalizationService.Format("chronicle.perfect_ink_fmt", "Mực Hoàn Hảo: {0}% ({1}/{2})", data.perfectInkPercent, data.perfectInkCasts, data.totalRuneCasts),
                LocalizationService.Format("chronicle.rune_clash_fmt", "Phá Ấn: {0}/{1}", data.runeClashSuccesses, data.runeClashAttempts),
                LocalizationService.Format("chronicle.best_fusion_fmt", "Hợp Ấn Đỉnh Nhất: {0}", fusionText),
                LocalizationService.Format("chronicle.bosses_fmt", "Đại Thủ Vệ Hạ Gục: {0}", bossesText),
                LocalizationService.Format("chronicle.covenants_fmt", "Khế Ước Mang Theo: {0}", pactsText)
            });
        }

        private static string SanitizeToken(string value, int maxLen)
        {
            var sb = new StringBuilder(Math.Min(value.Length, maxLen));
            for (int i = 0; i < value.Length && sb.Length < maxLen; i++)
            {
                char c = value[i];
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-')
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }
    }
}
