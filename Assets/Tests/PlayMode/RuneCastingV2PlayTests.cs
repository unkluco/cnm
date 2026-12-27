using System;
using System.Collections;
using System.Diagnostics;
using LightSouls.Combat.Runes;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using Debug = UnityEngine.Debug;

namespace LightSouls.Stability.Tests
{
    public class RuneCastingV2PlayTests
    {
        private static IEnumerator WaitFor(Func<bool> predicate, string message, float seconds = 30f)
        {
            float end = Time.realtimeSinceStartup + seconds;
            while (!predicate() && Time.realtimeSinceStartup < end)
            {
                yield return null;
            }

            Assert.IsTrue(predicate(), message);
            yield return null;
        }

        [UnityTest, Timeout(180000)]
        public IEnumerator SentisFloat16MatchesFloat32ParityAndAsyncPrefilterWorks()
        {
            RuneClassifier fp32 = null;
            RuneClassifier fp16 = null;
            try
            {
                fp32 = new RuneClassifier(RuneBackend.Cpu, false);
                fp16 = new RuneClassifier(RuneBackend.Cpu, true);
                Assert.IsFalse(fp32.IsFloat16Quantized);
                Assert.IsTrue(fp16.IsFloat16Quantized);

                var raster = new RuneRasterizer();
                float[] warmA = RenderCopy(raster, RuneGlyphs.Example(RuneGlyph.Slash));
                float[] warmB = RenderCopy(raster, RuneGlyphs.Example(RuneGlyph.Ring));
                fp32.EncodeSync(warmA);
                fp32.EncodeSync(warmB);
                fp16.EncodeSync(warmA);
                fp16.EncodeSync(warmB);

                int count = RuneGlyphs.Count;
                var fp32Ms = new double[count];
                var fp16Ms = new double[count];
                double minCos = 1.0;
                double sumCos = 0.0;
                int fp32Hits = 0;
                int fp16Hits = 0;

                for (int i = 0; i < count; i++)
                {
                    RuneGlyph glyph = (RuneGlyph)i;
                    float[] input = RenderCopy(raster, RuneGlyphs.Example(glyph));

                    var sw32 = Stopwatch.StartNew();
                    float[] emb32 = fp32.EncodeSync(input);
                    fp32Ms[i] = sw32.Elapsed.TotalMilliseconds;

                    var sw16 = Stopwatch.StartNew();
                    float[] emb16 = fp16.EncodeSync(input);
                    fp16Ms[i] = sw16.Elapsed.TotalMilliseconds;

                    double cos = CosineSimilarity(emb32, emb16);
                    if (cos < minCos) minCos = cos;
                    sumCos += cos;

                    RuneMatch match32 = fp32.References.Match(emb32, RuneReferenceBank.AllMask, -2f, 0f);
                    RuneMatch match16 = fp16.References.Match(emb16, RuneReferenceBank.AllMask, -2f, 0f);
                    if (match32.Status != RuneRecognitionStatus.Unavailable && match32.Glyph == glyph) fp32Hits++;
                    if (match16.Status != RuneRecognitionStatus.Unavailable && match16.Glyph == glyph) fp16Hits++;
                }

                double meanCos = sumCos / count;
                double fp32P50 = Percentile(fp32Ms, 0.50);
                double fp32P95 = Percentile(fp32Ms, 0.95);
                double fp16P50 = Percentile(fp16Ms, 0.50);
                double fp16P95 = Percentile(fp16Ms, 0.95);

                Debug.Log($"[SENTIS_FP16_BENCH] minCos={minCos:F6} meanCos={meanCos:F6} fp32P50={fp32P50:F2}ms fp32P95={fp32P95:F2}ms fp16P50={fp16P50:F2}ms fp16P95={fp16P95:F2}ms fp32Top1={fp32Hits}/12 fp16Top1={fp16Hits}/12");

                Assert.GreaterOrEqual((float)minCos, 0.999f, $"FP16 cosine parity dropped below 0.999 (minCos={minCos:F6}).");
                Assert.AreEqual(12, fp32Hits, "FP32 must hit 12/12 canonical Top-1.");
                Assert.AreEqual(12, fp16Hits, "FP16 must hit 12/12 canonical Top-1.");

                // Threshold 0.08 rejects the synthetic scribble before Sentis while passing canonical glyphs.
                var options = new RuneV2RecognitionOptions(true, 0.08f, RuneOpenSetOptions.Default);

                bool canonicalDone = false;
                RuneMatch canonicalResult = default;
                async void RunCanonical()
                {
                    canonicalResult = await fp16.RecognizeAsyncWithPrefilter(
                        RuneGlyphs.Example(RuneGlyph.Slash),
                        RuneReferenceBank.AllMask,
                        options);
                    canonicalDone = true;
                }

                RunCanonical();
                yield return WaitFor(() => canonicalDone, "Async canonical prefilter inference timed out.");
                Assert.AreEqual(RuneRecognitionStatus.Accepted, canonicalResult.Status, canonicalResult.Score.ToString("F4"));
                Assert.AreEqual(RuneGlyph.Slash, canonicalResult.Glyph);

                var scribble = new[]
                {
                    new Vector2(0.12f, 0.15f), new Vector2(0.88f, 0.78f),
                    new Vector2(0.22f, 0.85f), new Vector2(0.74f, 0.18f),
                    new Vector2(0.15f, 0.55f), new Vector2(0.84f, 0.42f),
                    new Vector2(0.46f, 0.90f), new Vector2(0.58f, 0.12f)
                };

                bool scribbleDone = false;
                RuneMatch scribbleResult = default;
                async void RunScribble()
                {
                    scribbleResult = await fp16.RecognizeAsyncWithPrefilter(
                        scribble,
                        RuneReferenceBank.AllMask,
                        options);
                    scribbleDone = true;
                }

                RunScribble();
                yield return WaitFor(() => scribbleDone, "Async scribble prefilter check timed out.");
                Assert.AreEqual(RuneRecognitionStatus.BelowThreshold, scribbleResult.Status);
                Assert.AreEqual(0f, scribbleResult.Milliseconds, 1e-5f, "Prefilter must reject noisy scribble before Sentis.");
            }
            finally
            {
                if (fp32 != null) fp32.Dispose();
                if (fp16 != null) fp16.Dispose();
            }
        }

        private static float[] RenderCopy(RuneRasterizer raster, Vector2[] points)
        {
            Assert.IsTrue(raster.TryRender(points, out float[] input), "Failed to rasterize canonical rune.");
            var copy = new float[input.Length];
            Array.Copy(input, copy, input.Length);
            return copy;
        }

        private static double CosineSimilarity(float[] a, float[] b)
        {
            Assert.AreEqual(a.Length, b.Length);
            double dot = 0.0;
            double normA = 0.0;
            double normB = 0.0;
            for (int i = 0; i < a.Length; i++)
            {
                double x = a[i];
                double y = b[i];
                dot += x * y;
                normA += x * x;
                normB += y * y;
            }

            double denom = Math.Sqrt(normA * normB);
            Assert.Greater(denom, 1e-12, "Embedding norm must be non-zero.");
            return Math.Max(-1.0, Math.Min(1.0, dot / denom));
        }

        private static double Percentile(double[] values, double q)
        {
            var sorted = new double[values.Length];
            Array.Copy(values, sorted, values.Length);
            Array.Sort(sorted);
            double pos = q * (sorted.Length - 1);
            int lo = (int)Math.Floor(pos);
            int hi = (int)Math.Ceiling(pos);
            if (lo == hi) return sorted[lo];
            double frac = pos - lo;
            return sorted[lo] * (1.0 - frac) + sorted[hi] * frac;
        }
    }
}
