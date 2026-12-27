using System;
using System.IO;
using System.Text;
using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Combat.Runes
{
    [Serializable]
    public sealed class PersonalSigilRecord
    {
        public int schemaVersion = PersonalSigilStore.CurrentSchemaVersion;
        public string ownerPlayerId = string.Empty;
        public string sigilId;
        public string sigilName;
        public string encoderHash;
        public int dimension = RuneReferenceBank.Dimension;
        public float[] centroid;
        public float intraCosine;
        public float maxCanonicalCosine;
        public int formIndex;
        public int elementIndex;
        public int bonusIndex;
        public string createdUtc;

        public bool IsValid
        {
            get
            {
                if (schemaVersion != PersonalSigilStore.CurrentSchemaVersion ||
                    dimension != RuneReferenceBank.Dimension ||
                    centroid == null ||
                    centroid.Length != RuneReferenceBank.Dimension)
                {
                    return false;
                }

                double sumSq = 0.0;
                for (int i = 0; i < centroid.Length; i++)
                {
                    float v = centroid[i];
                    if (float.IsNaN(v) || float.IsInfinity(v))
                    {
                        return false;
                    }
                    sumSq += (double)v * v;
                }

                return Math.Abs(sumSq - 1.0) <= 0.02;
            }
        }
    }

    public readonly struct PersonalSigilMatchResult
    {
        public readonly RuneMatch CanonicalMatch;
        public readonly bool IsPersonalSigil;
        public readonly float PersonalScore;
        public readonly PersonalSigilRecord Record;

        public PersonalSigilMatchResult(
            RuneMatch canonicalMatch,
            bool isPersonalSigil,
            float personalScore,
            PersonalSigilRecord record)
        {
            CanonicalMatch = canonicalMatch;
            IsPersonalSigil = isPersonalSigil;
            PersonalScore = personalScore;
            Record = record;
        }
    }

    public readonly struct PersonalSigilActivationEvent
    {
        public readonly GameObject Owner;
        public readonly PersonalSigilRecord Record;
        public readonly float SimilarityScore;

        public PersonalSigilActivationEvent(GameObject owner, PersonalSigilRecord record, float similarityScore)
        {
            Owner = owner;
            Record = record;
            SimilarityScore = similarityScore;
        }
    }

    /// <summary>Atomic JSON store and runtime cooldown dispatcher for the player's enrolled Personal Sigil.</summary>
    public sealed class PersonalSigilStore
    {
        public const int CurrentSchemaVersion = 1;
        public const int MaxFileBytes = 32768;
        public const string DefaultFileName = "personal_sigil.json";
        public const float PersonalSigilCooldownSeconds = 14f;
        public const string CooldownKey = "combat.rune.personal_sigil";

        private readonly string _storagePath;
        private readonly bool _usesDefaultPath;

        public string StoragePath => _storagePath;
        public string OwnerPlayerId { get; }

        public static event Action<PersonalSigilActivationEvent> PersonalSigilTriggered;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            PersonalSigilTriggered = null;
        }

        public static void ResetEventsForTests()
        {
            PersonalSigilTriggered = null;
        }

        public PersonalSigilStore(string storagePath = null, string ownerPlayerId = null)
        {
            _usesDefaultPath = string.IsNullOrWhiteSpace(storagePath);
            OwnerPlayerId = !string.IsNullOrWhiteSpace(ownerPlayerId)
                ? ownerPlayerId.Trim()
                : (_usesDefaultPath ? AccountStorageScope.ActivePlayerId : string.Empty);
            _storagePath = _usesDefaultPath
                ? AccountStorageScope.GetAccountFilePath(DefaultFileName, OwnerPlayerId)
                : storagePath;
        }

        public bool TryLoad(out PersonalSigilRecord record, out string error)
        {
            record = null;
            error = string.Empty;

            if (_usesDefaultPath && AccountStorageScope.IsLocalAdmin)
            {
                error = "Personal sigil persistence is disabled in local admin sandbox.";
                return false;
            }

            if (!File.Exists(_storagePath))
            {
                error = "Personal sigil file does not exist.";
                return false;
            }

            try
            {
                var info = new FileInfo(_storagePath);
                if (info.Length <= 0 || info.Length > MaxFileBytes)
                {
                    error = "Personal sigil file size is out of bounds.";
                    return false;
                }

                string json = File.ReadAllText(_storagePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    error = "Personal sigil file is empty.";
                    return false;
                }

                PersonalSigilRecord parsed = JsonUtility.FromJson<PersonalSigilRecord>(json);
                if (parsed == null || !parsed.IsValid)
                {
                    error = "Personal sigil record failed schema or normalization validation.";
                    return false;
                }

                record = parsed;
                return true;
            }
            catch (Exception ex)
            {
                error = "Failed to load personal sigil: " + ex.Message;
                return false;
            }
        }

        public void SaveAtomic(PersonalSigilRecord record)
        {
            if (record == null || !record.IsValid)
            {
                throw new ArgumentException("Cannot save an invalid PersonalSigilRecord.", nameof(record));
            }

            if (_usesDefaultPath && AccountStorageScope.IsLocalAdmin)
            {
                return;
            }

            if (string.IsNullOrEmpty(record.ownerPlayerId) && !string.IsNullOrEmpty(OwnerPlayerId))
            {
                record.ownerPlayerId = OwnerPlayerId;
            }

            string dir = Path.GetDirectoryName(_storagePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonUtility.ToJson(record);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            if (bytes.Length > MaxFileBytes)
            {
                throw new InvalidDataException("Serialized PersonalSigilRecord exceeds maximum allowed size.");
            }

            string tmpPath = _storagePath + ".tmp";
            try
            {
                using (var fs = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }

                if (File.Exists(_storagePath))
                {
                    try
                    {
                        File.Replace(tmpPath, _storagePath, null, true);
                    }
                    catch (Exception)
                    {
                        File.Delete(_storagePath);
                        File.Move(tmpPath, _storagePath);
                    }
                }
                else
                {
                    File.Move(tmpPath, _storagePath);
                }
            }
            catch
            {
                try
                {
                    if (File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch (Exception)
                {
                    // Best-effort temp cleanup.
                }
                throw;
            }
        }

        public void Delete()
        {
            if (File.Exists(_storagePath))
            {
                File.Delete(_storagePath);
            }
        }

        public static float CooldownRemaining()
        {
            return RunState.CooldownRemaining(CooldownKey);
        }

        public static bool TryTriggerPersonalSigil(
            GameObject owner,
            PersonalSigilRecord record,
            float similarityScore,
            out float cooldownRemaining)
        {
            cooldownRemaining = CooldownRemaining();
            if (record == null || !record.IsValid)
            {
                return false;
            }

            if (float.IsNaN(similarityScore) || float.IsInfinity(similarityScore) ||
                similarityScore < PersonalSigilEnrollment.RuntimeMatchThreshold)
            {
                return false;
            }

            if (cooldownRemaining > 0.025f)
            {
                return false;
            }

            RunState.StartCooldown(CooldownKey, PersonalSigilCooldownSeconds);
            cooldownRemaining = 0f;
            PersonalSigilTriggered?.Invoke(new PersonalSigilActivationEvent(owner, record, similarityScore));
            return true;
        }
    }
}
