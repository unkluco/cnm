using System;
using System.Collections.Generic;
using UnityEngine;

namespace LightSouls.Combat.Runes
{
    public readonly struct GeometricRuneCandidate
    {
        public readonly bool Passed;
        public readonly RuneGlyph BestGlyph;
        public readonly float BestDistance;
        public readonly float SecondDistance;
        public readonly float Margin;

        public GeometricRuneCandidate(
            bool passed,
            RuneGlyph bestGlyph,
            float bestDistance,
            float secondDistance,
            float margin)
        {
            Passed = passed;
            BestGlyph = bestGlyph;
            BestDistance = bestDistance;
            SecondDistance = secondDistance;
            Margin = margin;
        }
    }

    /// <summary>
    /// Opt-in 32-point $P point-cloud recognizer preserving aspect ratio and
    /// orientation so slash, thrust, and diagonal remain distinct.
    /// </summary>
    public static class RuneGeometricPrefilter
    {
        public const int PointCount = 32;
        private const float MinExtent = 0.075f;
        private const float MinLength = 0.09f;
        private static readonly Vector2[][] Templates = BuildTemplates();
        private static readonly int MatchStep = Math.Max(1, (int)Math.Floor(Math.Pow(PointCount, 0.5)));

        public static GeometricRuneCandidate Evaluate(IReadOnlyList<Vector2> points, float maxCloudDistance = 0.45f)
        {
            if (points == null || points.Count < 2 || !IsValidThreshold(maxCloudDistance))
            {
                return Rejected();
            }

            var candidate = new Vector2[PointCount];
            if (!TryNormalizeSingleStroke(points, candidate))
            {
                return Rejected();
            }

            return MatchTemplates(candidate, maxCloudDistance);
        }

        public static GeometricRuneCandidate Evaluate(
            IReadOnlyList<IReadOnlyList<Vector2>> strokes,
            float maxCloudDistance = 0.45f)
        {
            if (strokes == null || strokes.Count == 0 || !IsValidThreshold(maxCloudDistance))
            {
                return Rejected();
            }

            var candidate = new Vector2[PointCount];
            if (!TryNormalizeMultiStroke(strokes, candidate))
            {
                return Rejected();
            }

            return MatchTemplates(candidate, maxCloudDistance);
        }

        private static GeometricRuneCandidate MatchTemplates(Vector2[] candidate, float maxCloudDistance)
        {
            float best = float.PositiveInfinity;
            float second = float.PositiveInfinity;
            int bestIndex = 0;

            for (int i = 0; i < Templates.Length; i++)
            {
                float distance = GreedyCloudMatch(candidate, Templates[i]);
                if (distance < best)
                {
                    second = best;
                    best = distance;
                    bestIndex = i;
                }
                else if (distance < second)
                {
                    second = distance;
                }
            }

            float margin = second - best;
            bool passed = best <= maxCloudDistance;
            return new GeometricRuneCandidate(passed, (RuneGlyph)bestIndex, best, second, margin);
        }

        private static Vector2[][] BuildTemplates()
        {
            var templates = new Vector2[RuneGlyphs.Count][];
            for (int i = 0; i < RuneGlyphs.Count; i++)
            {
                var buffer = new Vector2[PointCount];
                if (!TryNormalizeSingleStroke(RuneGlyphs.Example((RuneGlyph)i), buffer))
                {
                    throw new InvalidOperationException("Failed to normalize canonical rune template: " + (RuneGlyph)i);
                }

                templates[i] = buffer;
            }

            return templates;
        }

        private static bool TryNormalizeSingleStroke(IReadOnlyList<Vector2> points, Vector2[] output)
        {
            if (!MeasureStroke(points, out float length, out Vector2 min, out Vector2 max))
            {
                return false;
            }

            float extent = Mathf.Max(max.x - min.x, max.y - min.y);
            if (extent < MinExtent || length < MinLength)
            {
                return false;
            }

            double interval = length / (double)(PointCount - 1);
            int written = 0;
            output[written++] = points[0];
            double carried = 0.0;
            Vector2 prev = points[0];

            for (int i = 1; i < points.Count && written < PointCount; i++)
            {
                Vector2 curr = points[i];
                double segLen = Vector2.Distance(prev, curr);
                if (segLen <= 1e-8)
                {
                    continue;
                }

                double dist = carried + segLen;
                while (dist >= interval && written < PointCount)
                {
                    double alpha = (interval - carried) / segLen;
                    Vector2 sample = Vector2.LerpUnclamped(prev, curr, (float)alpha);
                    output[written++] = sample;
                    prev = sample;
                    segLen = Vector2.Distance(prev, curr);
                    carried = 0.0;
                    dist = segLen;
                    if (segLen <= 1e-8)
                    {
                        break;
                    }
                }

                carried = dist;
                prev = curr;
            }

            Vector2 last = points[points.Count - 1];
            while (written < PointCount)
            {
                output[written++] = last;
            }

            NormalizeAspectAndCenter(output);
            return true;
        }

        private static bool TryNormalizeMultiStroke(IReadOnlyList<IReadOnlyList<Vector2>> strokes, Vector2[] output)
        {
            bool hasBounds = false;
            Vector2 min = Vector2.zero;
            Vector2 max = Vector2.zero;
            double totalLength = 0.0;
            int validStrokes = 0;
            Vector2 lastPoint = Vector2.zero;

            for (int s = 0; s < strokes.Count; s++)
            {
                IReadOnlyList<Vector2> stroke = strokes[s];
                if (stroke == null || stroke.Count == 0)
                {
                    continue;
                }

                for (int i = 0; i < stroke.Count; i++)
                {
                    if (!IsFinite(stroke[i]))
                    {
                        return false;
                    }
                }

                if (stroke.Count < 2)
                {
                    continue;
                }

                if (!MeasureStroke(stroke, out float strokeLen, out Vector2 sMin, out Vector2 sMax))
                {
                    return false;
                }

                if (strokeLen <= 1e-8f)
                {
                    continue;
                }

                if (!hasBounds)
                {
                    min = sMin;
                    max = sMax;
                    hasBounds = true;
                }
                else
                {
                    min = Vector2.Min(min, sMin);
                    max = Vector2.Max(max, sMax);
                }

                totalLength += strokeLen;
                validStrokes++;
                lastPoint = stroke[stroke.Count - 1];
            }

            if (!hasBounds || validStrokes == 0)
            {
                return false;
            }

            float extent = Mathf.Max(max.x - min.x, max.y - min.y);
            if (extent < MinExtent || totalLength < MinLength)
            {
                return false;
            }

            double interval = totalLength / (PointCount - 1);
            int written = 0;
            double carried = 0.0;

            for (int s = 0; s < strokes.Count && written < PointCount; s++)
            {
                IReadOnlyList<Vector2> stroke = strokes[s];
                if (stroke == null || stroke.Count < 2)
                {
                    continue;
                }

                Vector2 prev = stroke[0];
                if (written == 0)
                {
                    output[written++] = prev;
                }

                for (int i = 1; i < stroke.Count && written < PointCount; i++)
                {
                    Vector2 curr = stroke[i];
                    double segLen = Vector2.Distance(prev, curr);
                    if (segLen <= 1e-8)
                    {
                        continue;
                    }

                    double dist = carried + segLen;
                    while (dist >= interval && written < PointCount)
                    {
                        double alpha = (interval - carried) / segLen;
                        Vector2 sample = Vector2.LerpUnclamped(prev, curr, (float)alpha);
                        output[written++] = sample;
                        prev = sample;
                        segLen = Vector2.Distance(prev, curr);
                        carried = 0.0;
                        dist = segLen;
                        if (segLen <= 1e-8)
                        {
                            break;
                        }
                    }

                    carried = dist;
                    prev = curr;
                }
            }

            while (written < PointCount)
            {
                output[written++] = lastPoint;
            }

            NormalizeAspectAndCenter(output);
            return true;
        }

        private static void NormalizeAspectAndCenter(Vector2[] points)
        {
            Vector2 min = points[0];
            Vector2 max = points[0];
            for (int i = 1; i < PointCount; i++)
            {
                min = Vector2.Min(min, points[i]);
                max = Vector2.Max(max, points[i]);
            }

            float size = Mathf.Max(max.x - min.x, max.y - min.y);
            float invSize = size > 1e-6f ? 1f / size : 1f;
            float cx = 0f;
            float cy = 0f;
            for (int i = 0; i < PointCount; i++)
            {
                float x = (points[i].x - min.x) * invSize;
                float y = (points[i].y - min.y) * invSize;
                points[i] = new Vector2(x, y);
                cx += x;
                cy += y;
            }

            cx /= PointCount;
            cy /= PointCount;
            for (int i = 0; i < PointCount; i++)
            {
                points[i] = new Vector2(points[i].x - cx, points[i].y - cy);
            }
        }

        private static float GreedyCloudMatch(Vector2[] a, Vector2[] b)
        {
            float best = float.PositiveInfinity;
            for (int start = 0; start < PointCount; start += MatchStep)
            {
                float d1 = CloudDistance(a, b, start);
                float d2 = CloudDistance(b, a, start);
                if (d1 < best) best = d1;
                if (d2 < best) best = d2;
            }

            return best;
        }

        // shortcut: weight-normalized [0,1]-scale distance keeps default threshold readable; tune (~0.14-0.18) on dev split for real scribbles.
        private static float CloudDistance(Vector2[] pts1, Vector2[] pts2, int start)
        {
            uint matchedMask = 0u;
            double sum = 0.0;
            double weightSum = 0.0;

            for (int k = 0; k < PointCount; k++)
            {
                int i = (start + k) % PointCount;
                Vector2 p = pts1[i];
                float minDistSq = float.PositiveInfinity;
                int bestIndex = 0;

                for (int j = 0; j < PointCount; j++)
                {
                    if ((matchedMask & (1u << j)) != 0u)
                    {
                        continue;
                    }

                    float dx = p.x - pts2[j].x;
                    float dy = p.y - pts2[j].y;
                    float distSq = dx * dx + dy * dy;
                    if (distSq < minDistSq)
                    {
                        minDistSq = distSq;
                        bestIndex = j;
                    }
                }

                matchedMask |= 1u << bestIndex;
                double weight = 1.0 - (k / (double)PointCount);
                sum += weight * Math.Sqrt(minDistSq);
                weightSum += weight;
            }

            return (float)(sum / weightSum);
        }

        private static bool MeasureStroke(
            IReadOnlyList<Vector2> points,
            out float length,
            out Vector2 min,
            out Vector2 max)
        {
            length = 0f;
            min = Vector2.zero;
            max = Vector2.zero;
            if (points == null || points.Count < 2 || !IsFinite(points[0]))
            {
                return false;
            }

            min = points[0];
            max = points[0];
            double acc = 0.0;
            for (int i = 1; i < points.Count; i++)
            {
                Vector2 p = points[i];
                if (!IsFinite(p))
                {
                    return false;
                }

                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
                acc += Vector2.Distance(points[i - 1], p);
            }

            length = (float)acc;
            return true;
        }

        private static bool IsFinite(Vector2 p)
        {
            return !float.IsNaN(p.x) && !float.IsInfinity(p.x) &&
                   !float.IsNaN(p.y) && !float.IsInfinity(p.y);
        }

        private static bool IsValidThreshold(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value) && value >= 0f;
        }

        private static GeometricRuneCandidate Rejected()
        {
            return new GeometricRuneCandidate(false, default, float.PositiveInfinity, float.PositiveInfinity, 0f);
        }
    }
}
