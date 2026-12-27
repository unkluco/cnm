using System;
using System.Collections.Generic;
using UnityEngine;

namespace LightSouls.Combat.Runes
{
    public enum SigilEnrollmentStatus
    {
        Success = 0,
        InvalidSampleCount = 1,
        InvalidEmbedding = 2,
        InconsistentSamples = 3,
        CollidesWithCanonicalGlyph = 4
    }

    public readonly struct SigilEnrollmentResult
    {
        public readonly SigilEnrollmentStatus Status;
        public readonly PersonalSigilRecord Record;
        public readonly float MinPairwiseCosine;
        public readonly float MeanCentroidCosine;
        public readonly float MaxCanonicalCosine;
        public readonly RuneGlyph CollidingGlyph;
        public readonly string ErrorMessage;

        public bool Succeeded => Status == SigilEnrollmentStatus.Success;

        public SigilEnrollmentResult(
            SigilEnrollmentStatus status,
            PersonalSigilRecord record,
            float minPairwiseCosine,
            float meanCentroidCosine,
            float maxCanonicalCosine,
            RuneGlyph collidingGlyph,
            string errorMessage)
        {
            Status = status;
            Record = record;
            MinPairwiseCosine = minPairwiseCosine;
            MeanCentroidCosine = meanCentroidCosine;
            MaxCanonicalCosine = maxCanonicalCosine;
            CollidingGlyph = collidingGlyph;
            ErrorMessage = errorMessage ?? string.Empty;
        }
    }

    /// <summary>
    /// Few-shot prototype enrollment on frozen 192-dim L2-normalized embeddings.
    /// Uses double L2 normalization (normalize each sample -> average -> renormalize centroid),
    /// pairwise minimum cosine gating so one outlier cannot pass, and an OOD canonical collision guard.
    /// </summary>
    public static class PersonalSigilEnrollment
    {
        public const int RequiredSamples = 3;
        public const float MinIntraCosine = 0.85f;
        public const float MaxCanonicalCosine = 0.82f;
        public const float RuntimeMatchThreshold = 0.88f;
        public const double NormEpsilonSq = 1e-12;

        public static SigilEnrollmentResult EnrollFromEmbeddings(
            IReadOnlyList<float[]> rawEmbeddings,
            RuneReferenceBank canonicalBank,
            string sigilName = "Personal Sigil",
            string encoderHash = "",
            int formIndex = 0,
            int elementIndex = 0,
            int bonusIndex = 0)
        {
            if (rawEmbeddings == null || rawEmbeddings.Count != RequiredSamples)
            {
                return new SigilEnrollmentResult(
                    SigilEnrollmentStatus.InvalidSampleCount,
                    null,
                    0f,
                    0f,
                    0f,
                    default,
                    "Exactly 3 samples are required.");
            }

            var unitSamples = new float[RequiredSamples][];
            for (int i = 0; i < RequiredSamples; i++)
            {
                if (!RuneReferenceBank.TryNormalize(rawEmbeddings[i], out float[] unit))
                {
                    return new SigilEnrollmentResult(
                        SigilEnrollmentStatus.InvalidEmbedding,
                        null,
                        0f,
                        0f,
                        0f,
                        default,
                        "One or more embeddings are invalid or zero-norm.");
                }
                unitSamples[i] = unit;
            }

            // Pairwise minimum cosine ensures a single outlier drawing cannot be masked by the mean.
            float minPairwise = float.MaxValue;
            for (int i = 0; i < RequiredSamples; i++)
            {
                for (int j = i + 1; j < RequiredSamples; j++)
                {
                    float sim = RuneReferenceBank.CosineNormalized(unitSamples[i], unitSamples[j]);
                    if (sim < minPairwise)
                    {
                        minPairwise = sim;
                    }
                }
            }

            var meanDouble = new double[RuneReferenceBank.Dimension];
            double invCount = 1.0 / RequiredSamples;
            for (int i = 0; i < RequiredSamples; i++)
            {
                float[] s = unitSamples[i];
                for (int d = 0; d < RuneReferenceBank.Dimension; d++)
                {
                    meanDouble[d] += s[d] * invCount;
                }
            }

            var rawCentroid = new float[RuneReferenceBank.Dimension];
            for (int d = 0; d < RuneReferenceBank.Dimension; d++)
            {
                rawCentroid[d] = (float)meanDouble[d];
            }

            if (!RuneReferenceBank.TryNormalize(rawCentroid, out float[] centroid))
            {
                return new SigilEnrollmentResult(
                    SigilEnrollmentStatus.InvalidEmbedding,
                    null,
                    minPairwise,
                    0f,
                    0f,
                    default,
                    "Centroid collapsed to zero norm.");
            }

            float meanCentroidCosine = 0f;
            for (int i = 0; i < RequiredSamples; i++)
            {
                meanCentroidCosine += RuneReferenceBank.CosineNormalized(unitSamples[i], centroid);
            }
            meanCentroidCosine /= RequiredSamples;

            if (minPairwise < MinIntraCosine)
            {
                return new SigilEnrollmentResult(
                    SigilEnrollmentStatus.InconsistentSamples,
                    null,
                    minPairwise,
                    meanCentroidCosine,
                    0f,
                    default,
                    "Drawings are not consistent enough (min pairwise cosine below 0.85).");
            }

            float maxCanonical = 0f;
            RuneGlyph closestGlyph = default;
            if (canonicalBank != null)
            {
                maxCanonical = canonicalBank.MaxSimilarity(centroid, out closestGlyph);
                if (maxCanonical >= MaxCanonicalCosine)
                {
                    return new SigilEnrollmentResult(
                        SigilEnrollmentStatus.CollidesWithCanonicalGlyph,
                        null,
                        minPairwise,
                        meanCentroidCosine,
                        maxCanonical,
                        closestGlyph,
                        "Sigil is too similar to canonical rune: " + RuneGlyphs.Name(closestGlyph));
                }
            }

            string cleanName = string.IsNullOrWhiteSpace(sigilName) ? "Personal Sigil" : sigilName.Trim();
            var record = new PersonalSigilRecord
            {
                schemaVersion = PersonalSigilStore.CurrentSchemaVersion,
                sigilId = Guid.NewGuid().ToString("N"),
                sigilName = cleanName,
                encoderHash = encoderHash ?? string.Empty,
                dimension = RuneReferenceBank.Dimension,
                centroid = centroid,
                intraCosine = minPairwise,
                maxCanonicalCosine = maxCanonical,
                formIndex = Mathf.Clamp(formIndex, 0, 2),
                elementIndex = Mathf.Clamp(elementIndex, 0, 3),
                bonusIndex = Mathf.Clamp(bonusIndex, 0, 2),
                createdUtc = DateTime.UtcNow.ToString("O")
            };

            return new SigilEnrollmentResult(
                SigilEnrollmentStatus.Success,
                record,
                minPairwise,
                meanCentroidCosine,
                maxCanonical,
                closestGlyph,
                string.Empty);
        }

        public static SigilEnrollmentResult EnrollFromStrokesSync(
            RuneClassifier classifier,
            IReadOnlyList<IReadOnlyList<Vector2>> strokes,
            string sigilName = "Personal Sigil",
            int formIndex = 0,
            int elementIndex = 0,
            int bonusIndex = 0)
        {
            if (classifier == null)
            {
                return new SigilEnrollmentResult(
                    SigilEnrollmentStatus.InvalidEmbedding,
                    null,
                    0f,
                    0f,
                    0f,
                    default,
                    "Classifier is unavailable.");
            }

            if (strokes == null || strokes.Count != RequiredSamples)
            {
                return new SigilEnrollmentResult(
                    SigilEnrollmentStatus.InvalidSampleCount,
                    null,
                    0f,
                    0f,
                    0f,
                    default,
                    "Exactly 3 strokes are required.");
            }

            var embeddings = new float[RequiredSamples][];
            for (int i = 0; i < RequiredSamples; i++)
            {
                if (!classifier.TryExtractEmbeddingSync(strokes[i], out float[] emb, out _))
                {
                    return new SigilEnrollmentResult(
                        SigilEnrollmentStatus.InvalidEmbedding,
                        null,
                        0f,
                        0f,
                        0f,
                        default,
                        "Failed to extract embedding for stroke " + (i + 1) + ".");
                }
                embeddings[i] = emb;
            }

            string encoderHash = classifier.Info != null ? classifier.Info.onnxSha256 : string.Empty;
            return EnrollFromEmbeddings(
                embeddings,
                classifier.References,
                sigilName,
                encoderHash,
                formIndex,
                elementIndex,
                bonusIndex);
        }
    }

    /// <summary>Stateful 3-sample enrollment buffer used by the Personal Sigil Forge UI and tests.</summary>
    public sealed class PersonalSigilEnrollmentSession
    {
        private readonly List<float[]> _samples = new List<float[]>(PersonalSigilEnrollment.RequiredSamples);

        public int SampleCount => _samples.Count;
        public bool IsReady => _samples.Count == PersonalSigilEnrollment.RequiredSamples;

        public void Reset()
        {
            _samples.Clear();
        }

        public bool TryAddEmbedding(float[] rawEmbedding)
        {
            if (_samples.Count >= PersonalSigilEnrollment.RequiredSamples)
            {
                return false;
            }

            if (!RuneReferenceBank.TryNormalize(rawEmbedding, out float[] unit))
            {
                return false;
            }

            _samples.Add(unit);
            return true;
        }

        public SigilEnrollmentResult TryFinalize(
            RuneReferenceBank canonicalBank,
            string sigilName = "Personal Sigil",
            string encoderHash = "",
            int formIndex = 0,
            int elementIndex = 0,
            int bonusIndex = 0)
        {
            return PersonalSigilEnrollment.EnrollFromEmbeddings(
                _samples,
                canonicalBank,
                sigilName,
                encoderHash,
                formIndex,
                elementIndex,
                bonusIndex);
        }
    }
}
