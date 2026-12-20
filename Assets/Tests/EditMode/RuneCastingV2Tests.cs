using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LightSouls.Combat.Runes;
using NUnit.Framework;
using UnityEngine;

namespace LightSouls.MapGeneration.Tests
{
    public class RuneCastingV2Tests
    {
        [Test]
        public void GeometricPrefilterMatchesAllTwelveCanonicalSingleStrokes()
        {
            for (int i = 0; i < RuneGlyphs.Count; i++)
            {
                RuneGlyph glyph = (RuneGlyph)i;
                Vector2[] points = RuneGlyphs.Example(glyph);
                GeometricRuneCandidate candidate = RuneGeometricPrefilter.Evaluate(points, 0.10f);
                Assert.IsTrue(candidate.Passed, glyph.ToString());
                Assert.AreEqual(glyph, candidate.BestGlyph, glyph.ToString());
                Assert.Less(candidate.BestDistance, 1e-3f, glyph.ToString());
                Assert.Greater(candidate.Margin, 0.01f, glyph.ToString());
            }
        }

        [Test]
        public void GeometricPrefilterPreservesOrientationBetweenSlashThrustAndDiagonal()
        {
            GeometricRuneCandidate slash = RuneGeometricPrefilter.Evaluate(RuneGlyphs.Example(RuneGlyph.Slash));
            GeometricRuneCandidate thrust = RuneGeometricPrefilter.Evaluate(RuneGlyphs.Example(RuneGlyph.Thrust));
            GeometricRuneCandidate diagonal = RuneGeometricPrefilter.Evaluate(RuneGlyphs.Example(RuneGlyph.Diagonal));

            Assert.AreEqual(RuneGlyph.Slash, slash.BestGlyph);
            Assert.AreEqual(RuneGlyph.Thrust, thrust.BestGlyph);
            Assert.AreEqual(RuneGlyph.Diagonal, diagonal.BestGlyph);

            // Reversed stroke order must still match the same orientation.
            Vector2[] slashSrc = RuneGlyphs.Example(RuneGlyph.Slash);
            var reversed = new Vector2[slashSrc.Length];
            for (int i = 0; i < slashSrc.Length; i++)
            {
                reversed[i] = slashSrc[slashSrc.Length - 1 - i];
            }

            GeometricRuneCandidate revResult = RuneGeometricPrefilter.Evaluate(reversed, 0.05f);
            Assert.IsTrue(revResult.Passed);
            Assert.AreEqual(RuneGlyph.Slash, revResult.BestGlyph);
            Assert.Less(revResult.BestDistance, 1e-3f);
            Assert.Greater(slash.SecondDistance, 0.10f);
            Assert.Greater(thrust.SecondDistance, 0.10f);
        }

        [Test]
        public void GeometricPrefilterSupportsMultiStrokeShapes()
        {
            var wallStrokes = new List<IReadOnlyList<Vector2>>
            {
                new[] { new Vector2(0.18f, 0.18f), new Vector2(0.82f, 0.18f) },
                new[] { new Vector2(0.82f, 0.18f), new Vector2(0.82f, 0.82f) },
                new[] { new Vector2(0.82f, 0.82f), new Vector2(0.18f, 0.82f) },
                new[] { new Vector2(0.18f, 0.82f), new Vector2(0.18f, 0.18f) }
            };

            GeometricRuneCandidate wall = RuneGeometricPrefilter.Evaluate(wallStrokes, 0.10f);
            Assert.IsTrue(wall.Passed);
            Assert.AreEqual(RuneGlyph.Wall, wall.BestGlyph);
            Assert.Less(wall.BestDistance, 0.05f);

            var wardStrokes = new List<IReadOnlyList<Vector2>>
            {
                new[] { new Vector2(0.50f, 0.13f), new Vector2(0.87f, 0.82f) },
                new[] { new Vector2(0.87f, 0.82f), new Vector2(0.13f, 0.82f) },
                new[] { new Vector2(0.13f, 0.82f), new Vector2(0.50f, 0.13f) }
            };

            GeometricRuneCandidate ward = RuneGeometricPrefilter.Evaluate(wardStrokes, 0.10f);
            Assert.IsTrue(ward.Passed);
            Assert.AreEqual(RuneGlyph.Ward, ward.BestGlyph);
            Assert.Less(ward.BestDistance, 0.05f);
        }

        [Test]
        public void GeometricPrefilterRejectsShortMalformedAndNoisyScribbles()
        {
            Assert.IsFalse(RuneGeometricPrefilter.Evaluate((IReadOnlyList<Vector2>)null).Passed);
            Assert.IsFalse(RuneGeometricPrefilter.Evaluate(new[] { new Vector2(0.5f, 0.5f) }).Passed);
            Assert.IsFalse(RuneGeometricPrefilter.Evaluate(new[] { new Vector2(0.5f, 0.5f), new Vector2(0.52f, 0.51f) }).Passed);
            Assert.IsFalse(RuneGeometricPrefilter.Evaluate(new[] { Vector2.zero, new Vector2(float.NaN, 0.7f) }).Passed);
            Assert.IsFalse(RuneGeometricPrefilter.Evaluate(RuneGlyphs.Example(RuneGlyph.Slash), -0.1f).Passed);
            Assert.IsFalse(RuneGeometricPrefilter.Evaluate((IReadOnlyList<IReadOnlyList<Vector2>>)null).Passed);
            Assert.IsFalse(RuneGeometricPrefilter.Evaluate(Array.Empty<IReadOnlyList<Vector2>>()).Passed);
            Assert.IsFalse(RuneGeometricPrefilter.Evaluate(new IReadOnlyList<Vector2>[]
            {
                new[] { new Vector2(0.1f, 0.1f), new Vector2(0.9f, 0.9f) },
                new[] { new Vector2(float.PositiveInfinity, 0.2f), new Vector2(0.4f, 0.4f) }
            }).Passed);

            var scribble = new[]
            {
                new Vector2(0.12f, 0.15f), new Vector2(0.88f, 0.78f),
                new Vector2(0.22f, 0.85f), new Vector2(0.74f, 0.18f),
                new Vector2(0.15f, 0.55f), new Vector2(0.84f, 0.42f),
                new Vector2(0.46f, 0.90f), new Vector2(0.58f, 0.12f)
            };
            GeometricRuneCandidate canonical = RuneGeometricPrefilter.Evaluate(RuneGlyphs.Example(RuneGlyph.Cleave), 0.08f);
            GeometricRuneCandidate noisy = RuneGeometricPrefilter.Evaluate(scribble, 0.08f);
            Assert.IsTrue(canonical.Passed);
            Assert.IsFalse(noisy.Passed);
            Assert.Greater(noisy.BestDistance, canonical.BestDistance + 0.08f);
        }

        [Test]
        public void OpenSetScorerHandlesEnergyAndRmdsOodRejectionAndInvalidInputs()
        {
            Assert.IsTrue(float.IsNaN(RuneOpenSetScorer.ComputeEnergy(null, 0.1f)));
            Assert.IsTrue(float.IsNaN(RuneOpenSetScorer.ComputeEnergy(Array.Empty<float>(), 0.1f)));
            Assert.IsTrue(float.IsNaN(RuneOpenSetScorer.ComputeEnergy(new[] { 0.5f }, 0f)));
            Assert.IsTrue(float.IsNaN(RuneOpenSetScorer.ComputeEnergy(new[] { 0.5f, float.NaN }, 0.1f)));

            float sharpEnergy = RuneOpenSetScorer.ComputeEnergy(new[] { 0.95f, 0.2f, 0.1f }, 0.1f);
            float flatEnergy = RuneOpenSetScorer.ComputeEnergy(new[] { 0.35f, 0.34f, 0.33f }, 0.1f);
            Assert.Greater(sharpEnergy, flatEnergy);

            // Large inputs must stay finite thanks to max-shifted log-sum-exp.
            float shifted = RuneOpenSetScorer.ComputeEnergy(new[] { 1000f, 999f }, 1.0f);
            Assert.IsFalse(float.IsNaN(shifted) || float.IsInfinity(shifted));
            Assert.AreEqual(1000f + Mathf.Log(1f + Mathf.Exp(-1f)), shifted, 1e-3f);

            RuneReferenceBank bank = CreateOrthogonalReferenceBank();
            RuneOpenSetProfile profile = CreateOrthogonalProfile();
            Assert.IsTrue(profile.IsValid);

            var badProfile = new RuneOpenSetProfile(new float[4], profile.ClassInvDiagVar, profile.BackgroundMean, profile.BackgroundInvDiagVar);
            Assert.IsFalse(badProfile.IsValid);
            Assert.IsTrue(float.IsNaN(RuneOpenSetScorer.ComputeRmds(BasisVector(0), badProfile, out int badClass)));
            Assert.AreEqual(-1, badClass);

            // Safety checks on Evaluate
            RuneOpenSetOptions defaultOptions = RuneOpenSetOptions.Default;
            Assert.AreEqual(RuneRecognitionStatus.Unavailable, RuneOpenSetScorer.Evaluate(null, BasisVector(0), RuneReferenceBank.AllMask, defaultOptions).Status);
            Assert.AreEqual(RuneRecognitionStatus.Unavailable, RuneOpenSetScorer.Evaluate(bank, null, RuneReferenceBank.AllMask, defaultOptions).Status);
            Assert.AreEqual(RuneRecognitionStatus.Unavailable, RuneOpenSetScorer.Evaluate(bank, new float[10], RuneReferenceBank.AllMask, defaultOptions).Status);
            Assert.AreEqual(RuneRecognitionStatus.Unavailable, RuneOpenSetScorer.Evaluate(bank, new float[RuneReferenceBank.Dimension], RuneReferenceBank.AllMask, defaultOptions).Status);

            var nanVec = BasisVector(0);
            nanVec[5] = float.NaN;
            Assert.AreEqual(RuneRecognitionStatus.Unavailable, RuneOpenSetScorer.Evaluate(bank, nanVec, RuneReferenceBank.AllMask, defaultOptions).Status);

            // In-distribution vs OOD RMDS separation
            float[] inDist = BasisVector(3);
            float[] ood = BasisVector(50);
            float inRmds = RuneOpenSetScorer.ComputeRmds(inDist, profile, out int inClass);
            float oodRmds = RuneOpenSetScorer.ComputeRmds(ood, profile, out _);
            Assert.AreEqual(3, inClass);
            Assert.Greater(inRmds, oodRmds);

            // Missing profile when gates enabled fails safely as Unavailable
            var gatedOptions = new RuneOpenSetOptions
            {
                CosineThreshold = 0.80f,
                CosineMargin = 0.05f,
                Temperature = 0.1f,
                MinEnergy = 0.90f,
                MinRmdsScore = 0.0f,
                EnableEnergyGate = true,
                EnableRmdsGate = true
            };
            Assert.AreEqual(RuneRecognitionStatus.Unavailable,
                RuneOpenSetScorer.Evaluate(bank, inDist, RuneReferenceBank.AllMask, gatedOptions, null).Status);

            RuneMatch accepted = RuneOpenSetScorer.Evaluate(bank, inDist, RuneReferenceBank.AllMask, gatedOptions, profile, 1.5f);
            Assert.AreEqual(RuneRecognitionStatus.Accepted, accepted.Status);
            Assert.AreEqual((RuneGlyph)3, accepted.Glyph);
            Assert.AreEqual(1.5f, accepted.Milliseconds, 1e-4f);

            // High cosine match that fails Energy gate -> BelowThreshold
            var strictEnergy = gatedOptions;
            strictEnergy.EnableRmdsGate = false;
            strictEnergy.MinEnergy = 1.5f;
            RuneMatch energyRejected = RuneOpenSetScorer.Evaluate(bank, inDist, RuneReferenceBank.AllMask, strictEnergy, profile);
            Assert.AreEqual(RuneRecognitionStatus.BelowThreshold, energyRejected.Status);

            // High cosine match that fails RMDS gate -> BelowThreshold
            var strictRmds = gatedOptions;
            strictRmds.EnableEnergyGate = false;
            strictRmds.MinRmdsScore = inRmds + 1.0f;
            RuneMatch rmdsRejected = RuneOpenSetScorer.Evaluate(bank, inDist, RuneReferenceBank.AllMask, strictRmds, profile);
            Assert.AreEqual(RuneRecognitionStatus.BelowThreshold, rmdsRejected.Status);
        }

        [Test]
        public void RuneV2RecognitionOptionsDefaultsAndCustomValues()
        {
            RuneV2RecognitionOptions defaults = RuneV2RecognitionOptions.Default;
            Assert.IsFalse(defaults.EnableGeometricPrefilter);
            Assert.AreEqual(0.135f, defaults.MaxGeometricDistance, 1e-5f);
            Assert.AreEqual(RuneRecognitionDefaults.GameplayThreshold, defaults.OpenSet.CosineThreshold, 1e-5f);
            Assert.AreEqual(RuneRecognitionDefaults.Margin, defaults.OpenSet.CosineMargin, 1e-5f);

            var openSet = RuneOpenSetOptions.Default;
            openSet.CosineThreshold = 0.85f;
            var custom = new RuneV2RecognitionOptions(true, 0.14f, openSet);
            Assert.IsTrue(custom.EnableGeometricPrefilter);
            Assert.AreEqual(0.14f, custom.MaxGeometricDistance, 1e-5f);
            Assert.AreEqual(0.85f, custom.OpenSet.CosineThreshold, 1e-5f);
        }

        [Test, Timeout(180000)]
        public void Float16ClassifierInitializesAndPrefilterShortCircuitsScribble()
        {
            RuneClassifier fp16 = null;
            try
            {
                fp16 = new RuneClassifier(RuneBackend.Cpu, true);
                Assert.IsTrue(fp16.IsFloat16Quantized);
                Assert.AreEqual(RuneBackend.Cpu, fp16.Backend);

                // Threshold 0.08 rejects the synthetic scribble before Sentis while passing canonical glyphs.
                var options = new RuneV2RecognitionOptions(true, 0.08f, RuneOpenSetOptions.Default);

                var scribble = new[]
                {
                    new Vector2(0.12f, 0.15f), new Vector2(0.88f, 0.78f),
                    new Vector2(0.22f, 0.85f), new Vector2(0.74f, 0.18f),
                    new Vector2(0.15f, 0.55f), new Vector2(0.84f, 0.42f),
                    new Vector2(0.46f, 0.90f), new Vector2(0.58f, 0.12f)
                };
                RuneMatch rejected = fp16.RecognizeSyncWithPrefilter(scribble, RuneReferenceBank.AllMask, options);
                Assert.AreEqual(RuneRecognitionStatus.BelowThreshold, rejected.Status);
                Assert.AreEqual(0f, rejected.Milliseconds, 1e-5f, "Prefilter must skip Sentis inference.");

                RuneMatch tooShort = fp16.RecognizeSyncWithPrefilter(new[] { new Vector2(0.5f, 0.5f) }, RuneReferenceBank.AllMask, options);
                Assert.AreEqual(RuneRecognitionStatus.TooShort, tooShort.Status);

                RuneMatch accepted = fp16.RecognizeSyncWithPrefilter(RuneGlyphs.Example(RuneGlyph.Slash), RuneReferenceBank.AllMask, options);
                Assert.AreEqual(RuneRecognitionStatus.Accepted, accepted.Status, accepted.Score.ToString("F4"));
                Assert.AreEqual(RuneGlyph.Slash, accepted.Glyph);
                Assert.Greater(accepted.Milliseconds, 0f);
            }
            finally
            {
                if (fp16 != null) fp16.Dispose();
            }
        }

        [Test]
        public void RuneSkillCatalogRegressionKeepsOneHundredEightyWeaponActionsPlusDash()
        {
            Assert.AreEqual(45, RuneSkillCatalog.WeaponCount);
            Assert.AreEqual(180, RuneSkillCatalog.AuthoredWeaponSkillCount);
            Assert.AreEqual(225, RuneSkillCatalog.SkillCount);
            foreach (KeyValuePair<string, IReadOnlyList<RuneSkill>> entry in RuneSkillCatalog.All)
            {
                Assert.AreEqual(5, entry.Value.Count, entry.Key);
                Assert.AreSame(RuneSkillCatalog.DashSkill, entry.Value[4], entry.Key);
            }
        }

        private static float[] BasisVector(int axis)
        {
            var v = new float[RuneReferenceBank.Dimension];
            v[axis] = 1f;
            return v;
        }

        private static RuneReferenceBank CreateOrthogonalReferenceBank()
        {
            const int perGlyph = 10;
            const int dim = RuneReferenceBank.Dimension;
            using var ms = new MemoryStream(20 + RuneGlyphs.Count * perGlyph * dim * 4);
            using var writer = new BinaryWriter(ms, Encoding.ASCII);
            writer.Write(Encoding.ASCII.GetBytes("LSRU"));
            writer.Write(1);
            writer.Write(RuneGlyphs.Count);
            writer.Write(perGlyph);
            writer.Write(dim);

            for (int g = 0; g < RuneGlyphs.Count; g++)
            {
                for (int r = 0; r < perGlyph; r++)
                {
                    for (int d = 0; d < dim; d++)
                    {
                        writer.Write(d == g ? 1f : 0f);
                    }
                }
            }

            return new RuneReferenceBank(ms.ToArray());
        }

        private static RuneOpenSetProfile CreateOrthogonalProfile()
        {
            const int dim = RuneReferenceBank.Dimension;
            var classMeans = new float[RuneGlyphs.Count * dim];
            var classInvVar = new float[RuneGlyphs.Count * dim];
            var bgMean = new float[dim];
            var bgInvVar = new float[dim];

            for (int c = 0; c < RuneGlyphs.Count; c++)
            {
                for (int d = 0; d < dim; d++)
                {
                    classMeans[c * dim + d] = d == c ? 1f : 0f;
                    classInvVar[c * dim + d] = 10f;
                }
            }

            for (int d = 0; d < dim; d++)
            {
                bgMean[d] = 0f;
                bgInvVar[d] = 1f;
            }

            return new RuneOpenSetProfile(classMeans, classInvVar, bgMean, bgInvVar);
        }
    }
}
