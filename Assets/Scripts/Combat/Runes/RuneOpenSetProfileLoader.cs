using System;
using System.IO;
using UnityEngine;

namespace LightSouls.Combat.Runes
{
    public readonly struct LoadedOpenSetProfile
    {
        public readonly RuneOpenSetProfile Profile;
        public readonly RuneV2RecognitionOptions RecommendedOptions;
        public readonly float EnergyTemperature;
        public readonly float MinEnergy;
        public readonly float MinRmds;
        public readonly float MaxGeometricDistance;
        public readonly float Shrinkage;
        public readonly uint Crc32;

        public bool IsValid => Profile != null && Profile.IsValid;

        public LoadedOpenSetProfile(
            RuneOpenSetProfile profile,
            RuneV2RecognitionOptions recommendedOptions,
            float energyTemperature,
            float minEnergy,
            float minRmds,
            float maxGeometricDistance,
            float shrinkage,
            uint crc32)
        {
            Profile = profile;
            RecommendedOptions = recommendedOptions;
            EnergyTemperature = energyTemperature;
            MinEnergy = minEnergy;
            MinRmds = minRmds;
            MaxGeometricDistance = maxGeometricDistance;
            Shrinkage = shrinkage;
            Crc32 = crc32;
        }
    }

    /// <summary>
    /// Strict little-endian loader for LSOO v1 RMDS open-set binary profiles.
    /// Verifies IEEE 802.3 CRC-32 before decoding payload floats.
    /// </summary>
    public static class RuneOpenSetProfileLoader
    {
        public const string DefaultResourcePath = "RuneCasting/RuneOpenSetProfile";
        public const int HeaderSize = 48;
        public const int MaxFileBytes = 65536;
        public const uint FormatVersion = 1u;
        public const int ExpectedPayloadBytes =
            (RuneOpenSetProfile.ClassTensorLength * 2 + RuneOpenSetProfile.Dimension * 2) * sizeof(float);
        public const int ExpectedTotalBytes = HeaderSize + ExpectedPayloadBytes;

        private const uint Crc32Polynomial = 0xEDB88320u;
        private static readonly uint[] CrcTable = BuildCrc32Table();

        private static uint[] BuildCrc32Table()
        {
            var table = new uint[256];
            for (uint i = 0; i < 256u; i++)
            {
                uint c = i;
                for (int bit = 0; bit < 8; bit++)
                {
                    c = (c & 1u) != 0u ? (Crc32Polynomial ^ (c >> 1)) : (c >> 1);
                }

                table[i] = c;
            }

            return table;
        }

        public static uint ComputeCrc32(byte[] data, int offset, int count)
        {
            if (data == null)
            {
                throw new ArgumentNullException(nameof(data));
            }

            if (offset < 0 || count < 0 || offset > data.Length - count)
            {
                throw new ArgumentOutOfRangeException(nameof(count), "CRC-32 range is out of bounds.");
            }

            uint crc = 0xFFFFFFFFu;
            int end = offset + count;
            for (int i = offset; i < end; i++)
            {
                crc = CrcTable[(crc ^ data[i]) & 0xFFu] ^ (crc >> 8);
            }

            return crc ^ 0xFFFFFFFFu;
        }

        public static bool LoadFromBytes(byte[] bytes, out LoadedOpenSetProfile result, out string error)
        {
            result = default;
            error = null;

            if (bytes == null)
            {
                error = "LSOO buffer is null.";
                return false;
            }

            if (bytes.Length > MaxFileBytes)
            {
                error = "LSOO buffer exceeds maximum allowed size.";
                return false;
            }

            if (bytes.Length < HeaderSize)
            {
                error = "LSOO buffer is shorter than the 48-byte header.";
                return false;
            }

            using var stream = new MemoryStream(bytes, false);
            using var reader = new BinaryReader(stream);

            byte m0 = reader.ReadByte();
            byte m1 = reader.ReadByte();
            byte m2 = reader.ReadByte();
            byte m3 = reader.ReadByte();
            if (m0 != (byte)'L' || m1 != (byte)'S' || m2 != (byte)'O' || m3 != (byte)'O')
            {
                error = "Invalid LSOO magic header.";
                return false;
            }

            uint version = reader.ReadUInt32();
            if (version != FormatVersion)
            {
                error = "Unsupported LSOO format version: " + version;
                return false;
            }

            uint numClasses = reader.ReadUInt32();
            uint embeddingDim = reader.ReadUInt32();
            if (numClasses != RuneOpenSetProfile.ClassCount || embeddingDim != RuneOpenSetProfile.Dimension)
            {
                error = "Unexpected LSOO dimensions.";
                return false;
            }

            uint payloadBytes = reader.ReadUInt32();
            if (payloadBytes != (uint)ExpectedPayloadBytes || bytes.Length != HeaderSize + (int)payloadBytes)
            {
                error = "LSOO payload size mismatch.";
                return false;
            }

            float energyTemperature = reader.ReadSingle();
            float minEnergy = reader.ReadSingle();
            float minRmds = reader.ReadSingle();
            float maxGeometricDistance = reader.ReadSingle();
            float shrinkage = reader.ReadSingle();
            uint expectedCrc = reader.ReadUInt32();
            reader.ReadUInt32(); // reserved

            // Verify CRC-32 BEFORE decoding any payload floats.
            uint actualCrc = ComputeCrc32(bytes, HeaderSize, (int)payloadBytes);
            if (actualCrc != expectedCrc)
            {
                error = "LSOO CRC-32 mismatch.";
                return false;
            }

            if (!IsFinite(energyTemperature) || energyTemperature <= 0f ||
                !IsFinite(minEnergy) ||
                !IsFinite(minRmds) ||
                !IsFinite(maxGeometricDistance) || maxGeometricDistance < 0f ||
                !IsFinite(shrinkage) || shrinkage < 0f || shrinkage > 1f)
            {
                error = "LSOO header contains invalid calibration scalars.";
                return false;
            }

            int classLen = RuneOpenSetProfile.ClassTensorLength;
            int dim = RuneOpenSetProfile.Dimension;
            var classMeans = ReadFloatArray(reader, classLen);
            var classInvDiagVar = ReadFloatArray(reader, classLen);
            var backgroundMean = ReadFloatArray(reader, dim);
            var backgroundInvDiagVar = ReadFloatArray(reader, dim);

            var profile = new RuneOpenSetProfile(
                classMeans,
                classInvDiagVar,
                backgroundMean,
                backgroundInvDiagVar);
            if (!profile.IsValid)
            {
                error = "LSOO payload contains non-finite values or negative inverse variance.";
                return false;
            }

            // Runtime Energy gate uses centroid cosines while offline Energy uses max-ref cosines, so enable $P + RMDS only.
            var openSetOptions = new RuneOpenSetOptions
            {
                CosineThreshold = RuneRecognitionDefaults.GameplayThreshold,
                CosineMargin = RuneRecognitionDefaults.Margin,
                Temperature = energyTemperature,
                MinEnergy = minEnergy,
                MinRmdsScore = minRmds,
                EnableEnergyGate = false,
                EnableRmdsGate = true
            };
            var recommended = new RuneV2RecognitionOptions(true, maxGeometricDistance, openSetOptions);

            result = new LoadedOpenSetProfile(
                profile,
                recommended,
                energyTemperature,
                minEnergy,
                minRmds,
                maxGeometricDistance,
                shrinkage,
                actualCrc);
            return true;
        }

        public static bool TryLoadFromResources(
            out LoadedOpenSetProfile result,
            out string error,
            string resourcePath = DefaultResourcePath)
        {
            result = default;
            if (string.IsNullOrWhiteSpace(resourcePath))
            {
                error = "LSOO resource path is empty.";
                return false;
            }

            TextAsset asset = Resources.Load<TextAsset>(resourcePath);
            if (asset == null)
            {
                error = "LSOO resource asset not found: " + resourcePath;
                return false;
            }

            return LoadFromBytes(asset.bytes, out result, out error);
        }

        private static float[] ReadFloatArray(BinaryReader reader, int count)
        {
            var values = new float[count];
            for (int i = 0; i < count; i++)
            {
                values[i] = reader.ReadSingle();
            }

            return values;
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }
    }
}
