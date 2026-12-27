using System;
using System.IO;
using LightSouls.Combat.Runes;
using NUnit.Framework;
using UnityEngine;

namespace LightSouls.MapGeneration.Tests
{
    public class RuneCastingV3Tests
    {
        [Test]
        public void OpenSetProfileLoaderLoadsRealResourceAndValidatesCrc32()
        {
            TextAsset asset = Resources.Load<TextAsset>(RuneOpenSetProfileLoader.DefaultResourcePath);
            Assert.IsNotNull(asset, "Missing Assets/Resources/RuneCasting/RuneOpenSetProfile.bytes");

            byte[] bytes = asset.bytes;
            Assert.AreEqual(RuneOpenSetProfileLoader.ExpectedTotalBytes, bytes.Length);

            bool ok = RuneOpenSetProfileLoader.TryLoadFromResources(out LoadedOpenSetProfile loaded, out string error);
            Assert.IsTrue(ok, error);
            Assert.IsNull(error);
            Assert.IsTrue(loaded.IsValid);
            Assert.AreEqual(RuneOpenSetProfile.ClassTensorLength, loaded.Profile.ClassMeans.Length);
            Assert.AreEqual(RuneOpenSetProfile.ClassTensorLength, loaded.Profile.ClassInvDiagVar.Length);
            Assert.AreEqual(RuneOpenSetProfile.Dimension, loaded.Profile.BackgroundMean.Length);
            Assert.AreEqual(RuneOpenSetProfile.Dimension, loaded.Profile.BackgroundInvDiagVar.Length);
            Assert.Greater(loaded.EnergyTemperature, 0f);
            Assert.GreaterOrEqual(loaded.MaxGeometricDistance, 0f);
            Assert.GreaterOrEqual(loaded.Shrinkage, 0f);
            Assert.LessOrEqual(loaded.Shrinkage, 1f);
            Assert.AreEqual(
                RuneOpenSetProfileLoader.ComputeCrc32(bytes, RuneOpenSetProfileLoader.HeaderSize, RuneOpenSetProfileLoader.ExpectedPayloadBytes),
                loaded.Crc32);
            Assert.AreEqual(0x824D7031u, loaded.Crc32);
            Assert.IsTrue(loaded.RecommendedOptions.EnableGeometricPrefilter);
            Assert.IsTrue(loaded.RecommendedOptions.OpenSet.EnableRmdsGate);
            Assert.IsFalse(loaded.RecommendedOptions.OpenSet.EnableEnergyGate);

            // Bit-level parity check against Python export_ood_profile.py on LSRU ref[0,0] (slash).
            TextAsset refsAsset = Resources.Load<TextAsset>("RuneCasting/RuneReferences");
            Assert.IsNotNull(refsAsset, "Missing Assets/Resources/RuneCasting/RuneReferences.bytes");
            byte[] refBytes = refsAsset.bytes;
            Assert.GreaterOrEqual(refBytes.Length, 20 + RuneOpenSetProfile.Dimension * sizeof(float));
            var slashRef0 = new float[RuneOpenSetProfile.Dimension];
            using (var ms = new MemoryStream(refBytes, 20, RuneOpenSetProfile.Dimension * sizeof(float), false))
            using (var reader = new BinaryReader(ms))
            {
                for (int d = 0; d < slashRef0.Length; d++)
                {
                    slashRef0[d] = reader.ReadSingle();
                }
            }

            float rmds = RuneOpenSetScorer.ComputeRmds(slashRef0, loaded.Profile, out int bestClass);
            Assert.AreEqual(0, bestClass);
            Assert.AreEqual(32.331407f, rmds, 1e-3f);
        }

        [Test]
        public void OpenSetProfileLoaderRejectsCorruptedAndMalformedBuffers()
        {
            TextAsset asset = Resources.Load<TextAsset>(RuneOpenSetProfileLoader.DefaultResourcePath);
            Assert.IsNotNull(asset);
            byte[] valid = asset.bytes;

            Assert.IsFalse(RuneOpenSetProfileLoader.LoadFromBytes(null, out _, out string errNull));
            Assert.IsNotEmpty(errNull);

            Assert.IsFalse(RuneOpenSetProfileLoader.LoadFromBytes(new byte[16], out _, out string errShort));
            Assert.IsNotEmpty(errShort);

            Assert.IsFalse(RuneOpenSetProfileLoader.LoadFromBytes(new byte[RuneOpenSetProfileLoader.MaxFileBytes + 1], out _, out string errLarge));
            Assert.IsNotEmpty(errLarge);

            byte[] badMagic = (byte[])valid.Clone();
            badMagic[0] = (byte)'X';
            Assert.IsFalse(RuneOpenSetProfileLoader.LoadFromBytes(badMagic, out _, out string errMagic));
            StringAssert.Contains("magic", errMagic);

            byte[] badVersion = (byte[])valid.Clone();
            badVersion[4] = 2;
            Assert.IsFalse(RuneOpenSetProfileLoader.LoadFromBytes(badVersion, out _, out string errVersion));
            StringAssert.Contains("version", errVersion);

            byte[] badPayload = (byte[])valid.Clone();
            badPayload[RuneOpenSetProfileLoader.HeaderSize + 10] ^= 0x40;
            Assert.IsFalse(RuneOpenSetProfileLoader.LoadFromBytes(badPayload, out _, out string errCrc));
            StringAssert.Contains("CRC-32", errCrc);

            byte[] truncated = new byte[valid.Length - 4];
            Buffer.BlockCopy(valid, 0, truncated, 0, truncated.Length);
            Assert.IsFalse(RuneOpenSetProfileLoader.LoadFromBytes(truncated, out _, out string errSize));
            Assert.IsNotEmpty(errSize);

            Assert.IsFalse(RuneOpenSetProfileLoader.TryLoadFromResources(out _, out string errMissing, "RuneCasting/DoesNotExist"));
            Assert.IsNotEmpty(errMissing);
        }

        [Test, Timeout(180000)]
        public void ClassifierWithLoadedLsooProfileAcceptsCanonicalSlash()
        {
            Assert.IsTrue(RuneOpenSetProfileLoader.TryLoadFromResources(out LoadedOpenSetProfile loaded, out string error), error);

            RuneClassifier classifier = null;
            try
            {
                classifier = new RuneClassifier(RuneBackend.Cpu, false);
                RuneMatch match = classifier.RecognizeSyncWithPrefilter(
                    RuneGlyphs.Example(RuneGlyph.Slash),
                    RuneReferenceBank.AllMask,
                    loaded.RecommendedOptions,
                    loaded.Profile);

                Assert.AreEqual(RuneRecognitionStatus.Accepted, match.Status,
                    $"score={match.Score:F4}, gap={match.Gap:F4}, minRmds={loaded.MinRmds:F4}");
                Assert.AreEqual(RuneGlyph.Slash, match.Glyph);
                Assert.GreaterOrEqual(match.Score, RuneRecognitionDefaults.GameplayThreshold);
            }
            finally
            {
                if (classifier != null)
                {
                    classifier.Dispose();
                }
            }
        }

        [Test]
        public void FeedbackFormatterCoversAllStatusesAndLiveHints()
        {
            RuneFeedbackMessage accepted = RuneFeedbackFormatter.FormatMatch(
                new RuneMatch(RuneRecognitionStatus.Accepted, RuneGlyph.Slash, 0.91f, 0.2f, 12f));
            Assert.IsFalse(accepted.IsError);
            StringAssert.Contains(RuneGlyphs.Name(RuneGlyph.Slash), accepted.Title);
            StringAssert.Contains("91%", accepted.Hint);

            RuneFeedbackMessage tooShort = RuneFeedbackFormatter.FormatMatch(new RuneMatch(RuneRecognitionStatus.TooShort));
            Assert.IsTrue(tooShort.IsError);
            Assert.IsNotEmpty(tooShort.Title);
            Assert.IsNotEmpty(tooShort.Hint);

            RuneFeedbackMessage below = RuneFeedbackFormatter.FormatMatch(new RuneMatch(RuneRecognitionStatus.BelowThreshold));
            Assert.IsTrue(below.IsError);
            Assert.IsNotEmpty(below.Title);

            RuneFeedbackMessage ambiguous = RuneFeedbackFormatter.FormatMatch(new RuneMatch(RuneRecognitionStatus.Ambiguous));
            Assert.IsTrue(ambiguous.IsError);
            Assert.IsNotEmpty(ambiguous.Title);

            RuneFeedbackMessage unsupported = RuneFeedbackFormatter.FormatMatch(
                new RuneMatch(RuneRecognitionStatus.Unsupported, RuneGlyph.Vortex, 0.88f, 0.1f, 10f));
            Assert.IsTrue(unsupported.IsError);
            StringAssert.Contains(RuneGlyphs.Name(RuneGlyph.Vortex), unsupported.Hint);

            RuneFeedbackMessage unsupportedInvalid = RuneFeedbackFormatter.FormatMatch(
                new RuneMatch(RuneRecognitionStatus.Unsupported, (RuneGlyph)99, 0.88f, 0.1f, 10f));
            Assert.IsTrue(unsupportedInvalid.IsError);
            Assert.IsNotEmpty(unsupportedInvalid.Hint);

            RuneFeedbackMessage busy = RuneFeedbackFormatter.FormatMatch(new RuneMatch(RuneRecognitionStatus.Busy));
            Assert.IsFalse(busy.IsError);
            Assert.IsNotEmpty(busy.Title);

            RuneFeedbackMessage unavailable = RuneFeedbackFormatter.FormatMatch(new RuneMatch(RuneRecognitionStatus.Unavailable));
            Assert.IsTrue(unavailable.IsError);
            Assert.IsNotEmpty(unavailable.Title);

            // Live hints: allowed canonical matches, unequipped/short/malformed return empty.
            Vector2[] slash = RuneGlyphs.Example(RuneGlyph.Slash);
            RuneFeedbackMessage liveAllowed = RuneFeedbackFormatter.FormatLiveStrokeHint(slash, 1 << (int)RuneGlyph.Slash);
            Assert.IsFalse(liveAllowed.IsError);
            Assert.AreEqual(RuneGlyphs.Name(RuneGlyph.Slash), liveAllowed.Title);
            Assert.IsNotEmpty(liveAllowed.Hint);

            RuneFeedbackMessage liveDisallowed = RuneFeedbackFormatter.FormatLiveStrokeHint(slash, 1 << (int)RuneGlyph.Ring);
            Assert.AreEqual(string.Empty, liveDisallowed.Title);
            Assert.AreEqual(string.Empty, liveDisallowed.Hint);

            RuneFeedbackMessage liveShort = RuneFeedbackFormatter.FormatLiveStrokeHint(new[] { new Vector2(0.5f, 0.5f) }, RuneReferenceBank.AllMask);
            Assert.AreEqual(string.Empty, liveShort.Title);

            RuneFeedbackMessage liveNull = RuneFeedbackFormatter.FormatLiveStrokeHint(null, RuneReferenceBank.AllMask);
            Assert.AreEqual(string.Empty, liveNull.Title);

            RuneFeedbackMessage liveNan = RuneFeedbackFormatter.FormatLiveStrokeHint(
                new[] { Vector2.zero, new Vector2(float.NaN, 0.8f) },
                RuneReferenceBank.AllMask);
            Assert.AreEqual(string.Empty, liveNan.Title);

            RuneFeedbackMessage liveBadDist = RuneFeedbackFormatter.FormatLiveStrokeHint(slash, RuneReferenceBank.AllMask, -0.5f);
            Assert.AreEqual(string.Empty, liveBadDist.Title);
        }
    }
}
