using System.Collections.Generic;
using LightSouls.Common.Localization;
using UnityEngine;

namespace LightSouls.Combat.Runes
{
    public readonly struct RuneFeedbackMessage
    {
        public readonly string Title;
        public readonly string Hint;
        public readonly bool IsError;

        public RuneFeedbackMessage(string title, string hint, bool isError)
        {
            Title = title ?? string.Empty;
            Hint = hint ?? string.Empty;
            IsError = isError;
        }
    }

    /// <summary>
    /// Formats concise Vietnamese UX feedback for rune recognition results
    /// and live $P drawing hints without any LINQ allocations.
    /// </summary>
    public static class RuneFeedbackFormatter
    {
        private static readonly RuneFeedbackMessage Empty = new RuneFeedbackMessage(string.Empty, string.Empty, false);

        public static RuneFeedbackMessage FormatMatch(RuneMatch match)
        {
            switch (match.Status)
            {
                case RuneRecognitionStatus.Accepted:
                {
                    string name = IsValidGlyph(match.Glyph)
                        ? RuneGlyphs.Name(match.Glyph)
                        : LocalizationService.Get("rune.feedback.default_name", "Cổ ngữ");
                    int pct = Mathf.RoundToInt(Mathf.Clamp01(match.Score) * 100f);
                    return new RuneFeedbackMessage(
                        name,
                        LocalizationService.Format("rune.feedback.accepted_hint", "{0}% tương đồng", pct),
                        false);
                }
                case RuneRecognitionStatus.TooShort:
                    return new RuneFeedbackMessage(
                        LocalizationService.Get("rune.feedback.too_short_title", "Nét quá ngắn"),
                        LocalizationService.Get("rune.feedback.too_short_hint", "Vẽ nét dài và rõ hơn trong ô cổ ngữ."),
                        true);
                case RuneRecognitionStatus.BelowThreshold:
                    return new RuneFeedbackMessage(
                        LocalizationService.Get("rune.feedback.below_title", "Chưa khớp cổ ngữ"),
                        LocalizationService.Get("rune.feedback.below_hint", "Vẽ liền mạch theo đúng dáng mẫu."),
                        true);
                case RuneRecognitionStatus.Ambiguous:
                    return new RuneFeedbackMessage(
                        LocalizationService.Get("rune.feedback.ambiguous_title", "Nét chưa rõ"),
                        LocalizationService.Get("rune.feedback.ambiguous_hint", "Nét gần giống hai mẫu, hãy vẽ tách biệt hơn."),
                        true);
                case RuneRecognitionStatus.Unsupported:
                {
                    string hint = IsValidGlyph(match.Glyph)
                        ? LocalizationService.Format(
                            "rune.feedback.unsupported_hint_named",
                            "\"{0}\" chưa có trong bộ chiêu hiện tại.",
                            RuneGlyphs.Name(match.Glyph))
                        : LocalizationService.Get(
                            "rune.feedback.unsupported_hint_generic",
                            "Ký hiệu này chưa có trong bộ chiêu hiện tại.");
                    return new RuneFeedbackMessage(
                        LocalizationService.Get("rune.feedback.unsupported_title", "Chưa trang bị cổ ngữ"),
                        hint,
                        true);
                }
                case RuneRecognitionStatus.Busy:
                    return new RuneFeedbackMessage(
                        LocalizationService.Get("rune.feedback.busy_title", "Đang nhận dạng..."),
                        LocalizationService.Get("rune.feedback.busy_hint", "Chờ một nhịp rồi vẽ nét tiếp theo."),
                        false);
                case RuneRecognitionStatus.Unavailable:
                default:
                    return new RuneFeedbackMessage(
                        LocalizationService.Get("rune.feedback.unavailable_title", "Không thể nhận dạng"),
                        LocalizationService.Get("rune.feedback.unavailable_hint", "Bộ nhận dạng tạm thời chưa sẵn sàng."),
                        true);
            }
        }

        public static RuneFeedbackMessage FormatLiveStrokeHint(
            IReadOnlyList<Vector2> partialStroke,
            int allowedMask,
            float maxDistance = 0.16f)
        {
            if (partialStroke == null || partialStroke.Count < 2 || allowedMask == 0)
            {
                return Empty;
            }

            if (float.IsNaN(maxDistance) || float.IsInfinity(maxDistance) || maxDistance < 0f)
            {
                return Empty;
            }

            GeometricRuneCandidate candidate = RuneGeometricPrefilter.Evaluate(partialStroke, maxDistance);
            if (!candidate.Passed || !IsValidGlyph(candidate.BestGlyph))
            {
                return Empty;
            }

            int bit = 1 << (int)candidate.BestGlyph;
            if ((allowedMask & bit) == 0)
            {
                return Empty;
            }

            return new RuneFeedbackMessage(
                RuneGlyphs.Name(candidate.BestGlyph),
                LocalizationService.Get("rune.feedback.live_hint", "Gợi ý nét đang vẽ"),
                false);
        }

        private static bool IsValidGlyph(RuneGlyph glyph)
        {
            int index = (int)glyph;
            return index >= 0 && index < RuneGlyphs.Count;
        }
    }
}
