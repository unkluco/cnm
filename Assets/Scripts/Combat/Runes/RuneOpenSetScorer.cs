using System;
using UnityEngine;

namespace LightSouls.Combat.Runes
{
    [Serializable]
    public struct RuneOpenSetOptions
    {
        public float CosineThreshold;
        public float CosineMargin;
        public float Temperature;
        public float MinEnergy;
        public float MinRmdsScore;
        public bool EnableEnergyGate;
        public bool EnableRmdsGate;

        public static RuneOpenSetOptions Default => new RuneOpenSetOptions
        {
            CosineThreshold = RuneRecognitionDefaults.GameplayThreshold,
            CosineMargin = RuneRecognitionDefaults.Margin,
            Temperature = 0.05f,
            MinEnergy = 0f,
            MinRmdsScore = 0f,
            EnableEnergyGate = false,
            EnableRmdsGate = false
        };
    }

    [Serializable]
    public sealed class RuneOpenSetProfile
    {
        public const int ClassCount = RuneGlyphs.Count;
        public const int Dimension = RuneReferenceBank.Dimension;
        public const int ClassTensorLength = ClassCount * Dimension;

        public float[] ClassMeans;
        public float[] ClassInvDiagVar;
        public float[] BackgroundMean;
        public float[] BackgroundInvDiagVar;

        public RuneOpenSetProfile()
        {
        }

        public RuneOpenSetProfile(
            float[] classMeans,
            float[] classInvDiagVar,
            float[] backgroundMean,
            float[] backgroundInvDiagVar)
        {
            ClassMeans = classMeans;
            ClassInvDiagVar = classInvDiagVar;
            BackgroundMean = backgroundMean;
            BackgroundInvDiagVar = backgroundInvDiagVar;
        }

        public bool IsValid =>
            ClassMeans != null && ClassMeans.Length == ClassTensorLength &&
            ClassInvDiagVar != null && ClassInvDiagVar.Length == ClassTensorLength &&
            BackgroundMean != null && BackgroundMean.Length == Dimension &&
            BackgroundInvDiagVar != null && BackgroundInvDiagVar.Length == Dimension &&
            AllFinite(ClassMeans, false) &&
            AllFinite(ClassInvDiagVar, true) &&
            AllFinite(BackgroundMean, false) &&
            AllFinite(BackgroundInvDiagVar, true);

        private static bool AllFinite(float[] values, bool requireNonNegative)
        {
            for (int i = 0; i < values.Length; i++)
            {
                float v = values[i];
                if (float.IsNaN(v) || float.IsInfinity(v))
                {
                    return false;
                }

                if (requireNonNegative && v < 0f)
                {
                    return false;
                }
            }

            return true;
        }
    }

    public static class RuneOpenSetScorer
    {
        public static float ComputeEnergy(float[] classScores, float temperature)
        {
            if (classScores == null || classScores.Length == 0)
            {
                return float.NaN;
            }

            return ComputeEnergySpan(classScores, temperature);
        }

        public static float ComputeRmds(float[] normalizedEmbedding, RuneOpenSetProfile profile, out int bestClass)
        {
            bestClass = -1;
            if (normalizedEmbedding == null || normalizedEmbedding.Length != RuneReferenceBank.Dimension)
            {
                return float.NaN;
            }

            if (profile == null || !profile.IsValid)
            {
                return float.NaN;
            }

            double normSq = 0.0;
            for (int d = 0; d < RuneReferenceBank.Dimension; d++)
            {
                float v = normalizedEmbedding[d];
                if (float.IsNaN(v) || float.IsInfinity(v))
                {
                    return float.NaN;
                }

                normSq += (double)v * v;
            }

            if (normSq <= 1e-12)
            {
                return float.NaN;
            }

            return ComputeRmdsSpan(normalizedEmbedding, profile, out bestClass);
        }

        public static RuneMatch Evaluate(
            RuneReferenceBank bank,
            float[] embedding,
            int allowedMask,
            RuneOpenSetOptions options,
            RuneOpenSetProfile profile = null,
            float milliseconds = 0f)
        {
            if (bank == null || embedding == null || embedding.Length != RuneReferenceBank.Dimension)
            {
                return new RuneMatch(RuneRecognitionStatus.Unavailable);
            }

            double normSq = 0.0;
            for (int d = 0; d < RuneReferenceBank.Dimension; d++)
            {
                float v = embedding[d];
                if (float.IsNaN(v) || float.IsInfinity(v))
                {
                    return new RuneMatch(RuneRecognitionStatus.Unavailable);
                }

                normSq += (double)v * v;
            }

            if (normSq <= 1e-12)
            {
                return new RuneMatch(RuneRecognitionStatus.Unavailable);
            }

            RuneMatch baseMatch = bank.Match(
                embedding,
                allowedMask,
                options.CosineThreshold,
                options.CosineMargin,
                milliseconds);

            if (!baseMatch.Accepted || (!options.EnableEnergyGate && !options.EnableRmdsGate))
            {
                return baseMatch;
            }

            if (profile == null || !profile.IsValid)
            {
                return new RuneMatch(
                    RuneRecognitionStatus.Unavailable,
                    baseMatch.Glyph,
                    baseMatch.Score,
                    baseMatch.Gap,
                    milliseconds);
            }

            float invNorm = (float)(1.0 / Math.Sqrt(normSq));
            Span<float> normalized = stackalloc float[RuneReferenceBank.Dimension];
            for (int d = 0; d < RuneReferenceBank.Dimension; d++)
            {
                normalized[d] = embedding[d] * invNorm;
            }

            if (options.EnableEnergyGate)
            {
                // RuneReferenceBank keeps raw reference vectors private, so centroid cosines feed the Energy gate.
                Span<float> classScores = stackalloc float[RuneGlyphs.Count];
                ComputeCentroidCosines(normalized, profile.ClassMeans, classScores);
                float energy = ComputeEnergySpan(classScores, options.Temperature);
                if (float.IsNaN(energy) || energy < options.MinEnergy)
                {
                    return new RuneMatch(
                        RuneRecognitionStatus.BelowThreshold,
                        baseMatch.Glyph,
                        baseMatch.Score,
                        baseMatch.Gap,
                        milliseconds);
                }
            }

            if (options.EnableRmdsGate)
            {
                float rmds = ComputeRmdsSpan(normalized, profile, out _);
                if (float.IsNaN(rmds) || rmds < options.MinRmdsScore)
                {
                    return new RuneMatch(
                        RuneRecognitionStatus.BelowThreshold,
                        baseMatch.Glyph,
                        baseMatch.Score,
                        baseMatch.Gap,
                        milliseconds);
                }
            }

            return baseMatch;
        }

        private static float ComputeEnergySpan(ReadOnlySpan<float> classScores, float temperature)
        {
            if (classScores.Length == 0 || float.IsNaN(temperature) || float.IsInfinity(temperature) || temperature <= 0f)
            {
                return float.NaN;
            }

            double invT = 1.0 / temperature;
            double maxScaled = double.NegativeInfinity;
            for (int i = 0; i < classScores.Length; i++)
            {
                float score = classScores[i];
                if (float.IsNaN(score) || float.IsInfinity(score))
                {
                    return float.NaN;
                }

                double scaled = score * invT;
                if (scaled > maxScaled)
                {
                    maxScaled = scaled;
                }
            }

            double sumExp = 0.0;
            for (int i = 0; i < classScores.Length; i++)
            {
                sumExp += Math.Exp(classScores[i] * invT - maxScaled);
            }

            return (float)(temperature * (maxScaled + Math.Log(sumExp)));
        }

        private static float ComputeRmdsSpan(
            ReadOnlySpan<float> normalizedEmbedding,
            RuneOpenSetProfile profile,
            out int bestClass)
        {
            int dim = RuneReferenceBank.Dimension;
            double bgLogProb = 0.0;
            for (int d = 0; d < dim; d++)
            {
                double diff = (double)normalizedEmbedding[d] - profile.BackgroundMean[d];
                bgLogProb += diff * diff * profile.BackgroundInvDiagVar[d];
            }

            bgLogProb *= -0.5;

            double bestClassLogProb = double.NegativeInfinity;
            bestClass = -1;
            for (int c = 0; c < RuneGlyphs.Count; c++)
            {
                int offset = c * dim;
                double distSq = 0.0;
                for (int d = 0; d < dim; d++)
                {
                    double diff = (double)normalizedEmbedding[d] - profile.ClassMeans[offset + d];
                    distSq += diff * diff * profile.ClassInvDiagVar[offset + d];
                }

                double classLogProb = -0.5 * distSq;
                if (classLogProb > bestClassLogProb)
                {
                    bestClassLogProb = classLogProb;
                    bestClass = c;
                }
            }

            return (float)(bestClassLogProb - bgLogProb);
        }

        private static void ComputeCentroidCosines(
            ReadOnlySpan<float> normalizedEmbedding,
            float[] classMeans,
            Span<float> classScores)
        {
            int dim = RuneReferenceBank.Dimension;
            for (int c = 0; c < RuneGlyphs.Count; c++)
            {
                int offset = c * dim;
                double dot = 0.0;
                double meanNormSq = 0.0;
                for (int d = 0; d < dim; d++)
                {
                    float m = classMeans[offset + d];
                    dot += (double)normalizedEmbedding[d] * m;
                    meanNormSq += (double)m * m;
                }

                classScores[c] = meanNormSq > 1e-12
                    ? Mathf.Clamp((float)(dot / Math.Sqrt(meanNormSq)), -1f, 1f)
                    : 0f;
            }
        }
    }
}
