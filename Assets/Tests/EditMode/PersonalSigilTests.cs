using System;
using System.IO;
using LightSouls.Combat.Runes;
using LightSouls.Common;
using NUnit.Framework;
using UnityEngine;

namespace LightSouls.MapGeneration.Tests
{
    public sealed class PersonalSigilTests
    {
        private RuneReferenceBank _bank;
        private string _tempDir;

        [SetUp]
        public void SetUp()
        {
            var bankAsset = Resources.Load<TextAsset>("RuneCasting/RuneReferences");
            Assert.IsNotNull(bankAsset, "Expected RuneReferences asset in Resources.");
            _bank = new RuneReferenceBank(bankAsset.bytes);
            _tempDir = Path.Combine(Path.GetTempPath(), "LightSoulsSigilTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
            RunState.ClearCooldowns();
            PersonalSigilStore.ResetEventsForTests();
        }

        [TearDown]
        public void TearDown()
        {
            RunState.ClearCooldowns();
            PersonalSigilStore.ResetEventsForTests();
            if (!string.IsNullOrEmpty(_tempDir) && Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, true);
            }
        }

        private float[] FindLowCanonicalVector(int seed)
        {
            var rng = new System.Random(seed);
            float[] best = null;
            float bestMaxSim = float.MaxValue;

            for (int attempt = 0; attempt < 128; attempt++)
            {
                var v = new float[RuneReferenceBank.Dimension];
                for (int d = 0; d < v.Length; d++)
                {
                    v[d] = (float)(rng.NextDouble() * 2.0 - 1.0);
                }
                Assert.IsTrue(RuneReferenceBank.TryNormalize(v, out float[] unit));
                float maxSim = _bank.MaxSimilarity(unit, out _);
                if (maxSim < bestMaxSim)
                {
                    bestMaxSim = maxSim;
                    best = unit;
                }
                if (maxSim < 0.45f)
                {
                    return unit;
                }
            }

            Assert.Less(bestMaxSim, PersonalSigilEnrollment.MaxCanonicalCosine, "Failed to construct non-colliding vector.");
            return best;
        }

        private static float[] PerturbUnitVector(float[] baseUnit, float noiseScale, int seed)
        {
            var rng = new System.Random(seed);
            var v = new float[RuneReferenceBank.Dimension];
            for (int d = 0; d < v.Length; d++)
            {
                v[d] = baseUnit[d] + (float)(rng.NextDouble() * 2.0 - 1.0) * noiseScale;
            }
            Assert.IsTrue(RuneReferenceBank.TryNormalize(v, out float[] unit));
            return unit;
        }

        [Test]
        public void Enrollment_Accepts3ConsistentOrthogonalSamples_AndUnitNormalizesCentroid()
        {
            float[] anchor = FindLowCanonicalVector(42);
            var samples = new[]
            {
                PerturbUnitVector(anchor, 0.03f, 1),
                PerturbUnitVector(anchor, 0.03f, 2),
                PerturbUnitVector(anchor, 0.03f, 3)
            };

            SigilEnrollmentResult result = PersonalSigilEnrollment.EnrollFromEmbeddings(
                samples, _bank, "Astral Mark", "sha-test", formIndex: 1, elementIndex: 2, bonusIndex: 1);

            Assert.IsTrue(result.Succeeded, result.ErrorMessage);
            Assert.IsNotNull(result.Record);
            Assert.IsTrue(result.Record.IsValid);
            Assert.GreaterOrEqual(result.MinPairwiseCosine, PersonalSigilEnrollment.MinIntraCosine);
            Assert.Less(result.MaxCanonicalCosine, PersonalSigilEnrollment.MaxCanonicalCosine);
            Assert.AreEqual(1, result.Record.formIndex);
            Assert.AreEqual(2, result.Record.elementIndex);
            Assert.AreEqual(1, result.Record.bonusIndex);

            double sumSq = 0.0;
            for (int i = 0; i < result.Record.centroid.Length; i++)
            {
                sumSq += (double)result.Record.centroid[i] * result.Record.centroid[i];
            }
            Assert.AreEqual(1.0, sumSq, 1e-4);
        }

        [Test]
        public void Enrollment_RejectsInconsistentSamples_Below085()
        {
            float[] a = FindLowCanonicalVector(10);
            float[] b = FindLowCanonicalVector(20);
            float[] c = FindLowCanonicalVector(30);

            SigilEnrollmentResult result = PersonalSigilEnrollment.EnrollFromEmbeddings(new[] { a, b, c }, _bank);
            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(SigilEnrollmentStatus.InconsistentSamples, result.Status);
            Assert.IsNull(result.Record);
        }

        [Test]
        public void Enrollment_RejectsCanonicalGlyphCollision_AtOrAbove082()
        {
            using var classifier = new RuneClassifier(RuneBackend.Cpu);
            Assert.IsTrue(classifier.TryExtractEmbeddingSync(RuneGlyphs.Example(RuneGlyph.Slash), out float[] canonicalEmb, out _));

            SigilEnrollmentResult result = PersonalSigilEnrollment.EnrollFromEmbeddings(
                new[] { canonicalEmb, canonicalEmb, canonicalEmb },
                classifier.References);

            Assert.IsFalse(result.Succeeded);
            Assert.AreEqual(SigilEnrollmentStatus.CollidesWithCanonicalGlyph, result.Status);
            Assert.GreaterOrEqual(result.MaxCanonicalCosine, PersonalSigilEnrollment.MaxCanonicalCosine);
            Assert.AreEqual(RuneGlyph.Slash, result.CollidingGlyph);
        }

        [Test]
        public void Store_SavesAndLoadsAtomically_AndRejectsCorruptOrOversizedFiles()
        {
            string path = Path.Combine(_tempDir, "personal_sigil.json");
            var store = new PersonalSigilStore(path);

            float[] anchor = FindLowCanonicalVector(77);
            var enroll = PersonalSigilEnrollment.EnrollFromEmbeddings(
                new[] { PerturbUnitVector(anchor, 0.02f, 11), PerturbUnitVector(anchor, 0.02f, 12), PerturbUnitVector(anchor, 0.02f, 13) },
                _bank,
                "Shadow Seal",
                "abc123");
            Assert.IsTrue(enroll.Succeeded);

            store.SaveAtomic(enroll.Record);
            Assert.IsTrue(File.Exists(path));
            Assert.IsFalse(File.Exists(path + ".tmp"));

            Assert.IsTrue(store.TryLoad(out PersonalSigilRecord loaded, out string err), err);
            Assert.AreEqual("Shadow Seal", loaded.sigilName);
            Assert.AreEqual("abc123", loaded.encoderHash);
            Assert.AreEqual(RuneReferenceBank.Dimension, loaded.centroid.Length);
            Assert.Greater(RuneReferenceBank.CosineNormalized(enroll.Record.centroid, loaded.centroid), 0.9999f);

            // Corrupt JSON
            File.WriteAllText(path, "{bad json");
            Assert.IsFalse(store.TryLoad(out _, out _));

            // Oversized file
            File.WriteAllText(path, new string('x', PersonalSigilStore.MaxFileBytes + 16));
            Assert.IsFalse(store.TryLoad(out _, out _));
        }

        [Test]
        public void RuntimeMatching_PreservesCanonicalGlyphs_TriggersPersonalSigilAbove088_AndEnforces14sCooldown()
        {
            using var classifier = new RuneClassifier(RuneBackend.Cpu);
            float[] anchor = FindLowCanonicalVector(123);
            var enroll = PersonalSigilEnrollment.EnrollFromEmbeddings(
                new[] { PerturbUnitVector(anchor, 0.01f, 21), PerturbUnitVector(anchor, 0.01f, 22), PerturbUnitVector(anchor, 0.01f, 23) },
                classifier.References,
                "Moon Sigil");
            Assert.IsTrue(enroll.Succeeded);

            // Canonical stroke must still win as canonical glyph, never hijacked by personal sigil.
            Assert.IsTrue(classifier.TryExtractEmbeddingSync(RuneGlyphs.Example(RuneGlyph.Ring), out float[] ringEmb, out _));
            PersonalSigilMatchResult canonicalRes = classifier.MatchOrPersonalSigil(
                ringEmb, RuneReferenceBank.AllMask, RuneRecognitionDefaults.GameplayThreshold, RuneRecognitionDefaults.Margin, enroll.Record);
            Assert.IsTrue(canonicalRes.CanonicalMatch.Accepted);
            Assert.IsFalse(canonicalRes.IsPersonalSigil);
            Assert.AreEqual(RuneGlyph.Ring, canonicalRes.CanonicalMatch.Glyph);

            // Matching non-canonical personal vector triggers Personal Sigil.
            PersonalSigilMatchResult personalRes = classifier.MatchOrPersonalSigil(
                enroll.Record.centroid, RuneReferenceBank.AllMask, RuneRecognitionDefaults.GameplayThreshold, RuneRecognitionDefaults.Margin, enroll.Record);
            Assert.IsFalse(personalRes.CanonicalMatch.Accepted);
            Assert.IsTrue(personalRes.IsPersonalSigil);
            Assert.GreaterOrEqual(personalRes.PersonalScore, PersonalSigilEnrollment.RuntimeMatchThreshold);

            int triggered = 0;
            PersonalSigilStore.PersonalSigilTriggered += _ => triggered++;

            Assert.IsTrue(PersonalSigilStore.TryTriggerPersonalSigil(null, enroll.Record, 0.91f, out _));
            Assert.AreEqual(1, triggered);
            Assert.Greater(PersonalSigilStore.CooldownRemaining(), 13f);

            // Second trigger within 14s cooldown must be blocked.
            Assert.IsFalse(PersonalSigilStore.TryTriggerPersonalSigil(null, enroll.Record, 0.95f, out float rem));
            Assert.Greater(rem, 13f);
            Assert.AreEqual(1, triggered);

            // Below threshold must be blocked even off cooldown.
            RunState.ClearCooldowns();
            Assert.IsFalse(PersonalSigilStore.TryTriggerPersonalSigil(null, enroll.Record, 0.85f, out _));
            Assert.AreEqual(1, triggered);
        }

        [Test, Timeout(120000)]
        public void Classifier_TryExtractEmbeddingSync_ReturnsUnit192Vector_WithoutBreakingCanonical12Glyphs()
        {
            using var classifier = new RuneClassifier(RuneBackend.Cpu);
            for (int i = 0; i < RuneGlyphs.Count; i++)
            {
                RuneGlyph glyph = (RuneGlyph)i;
                Assert.IsTrue(classifier.TryExtractEmbeddingSync(RuneGlyphs.Example(glyph), out float[] unit, out float ms), glyph.ToString());
                Assert.AreEqual(RuneReferenceBank.Dimension, unit.Length);
                Assert.GreaterOrEqual(ms, 0f);
                double sumSq = 0.0;
                for (int d = 0; d < unit.Length; d++) sumSq += (double)unit[d] * unit[d];
                Assert.AreEqual(1.0, sumSq, 1e-4);

                RuneMatch match = classifier.References.Match(
                    unit, RuneReferenceBank.AllMask, RuneRecognitionDefaults.GameplayThreshold, RuneRecognitionDefaults.Margin);
                Assert.AreEqual(glyph, match.Glyph, glyph.ToString());
                Assert.GreaterOrEqual(match.Score, RuneRecognitionDefaults.GameplayThreshold, glyph.ToString());
            }
        }
    }
}
