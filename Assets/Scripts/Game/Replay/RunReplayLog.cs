using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace LightSouls.Game.Replay
{
    public enum ReplayEventKind
    {
        RunStart = 0,
        RoomEntered = 1,
        RuneCast = 2,
        EnemyDefeated = 3,
        RoomCleared = 4,
        BossDefeated = 5,
        DamageTaken = 6,
        RunEnded = 7
    }

    [Serializable]
    public struct ReplayEvent
    {
        public int tick;
        public int kind;
        public int arg0;
        public int arg1;
    }

    [Serializable]
    public struct RoomCheckpoint
    {
        public int tick;
        public int roomIndex;
        public int hp;
        public int score;
        public int rngCursor;
        public string rollingHash;
    }

    [Serializable]
    public sealed class RunReplayLog
    {
        public const int CurrentFormatVersion = 1;
        public const int MaxPayloadBytes = 65536;
        public const int MaxEvents = 2048;
        public const int MaxCheckpoints = 128;

        private const int Sha256HexLength = 64;
        private static readonly char[] HexDigits = "0123456789abcdef".ToCharArray();

        public int formatVersion = CurrentFormatVersion;
        public string gameVersion = string.Empty;
        public int saveVersion;
        public string utcDay = string.Empty;
        public int seed;
        public bool isDailyRun;
        public List<ReplayEvent> events = new List<ReplayEvent>();
        public List<RoomCheckpoint> checkpoints = new List<RoomCheckpoint>();
        public string finalDigest = string.Empty;

        public static string ComputeGenesisHash(int formatVersion, string utcDay, int seed)
        {
            return ComputeSha256Hex(FormattableString.Invariant($"genesis|{formatVersion}|{utcDay ?? string.Empty}|{seed}"));
        }

        public static string ComputeCheckpointHash(
            string previousHash,
            int tick,
            int roomIndex,
            int hp,
            int score,
            int rngCursor)
        {
            return ComputeSha256Hex(FormattableString.Invariant(
                $"{previousHash ?? string.Empty}|{tick}|{roomIndex}|{hp}|{score}|{rngCursor}"));
        }

        public static string ComputeFinalDigest(string lastHash, int eventCount, int lastEventTick)
        {
            return ComputeSha256Hex(FormattableString.Invariant(
                $"final|{lastHash ?? string.Empty}|{eventCount}|{lastEventTick}"));
        }

        public static bool IsValidEventKind(int kind)
        {
            return kind >= (int)ReplayEventKind.RunStart && kind <= (int)ReplayEventKind.RunEnded;
        }

        public static bool FixedTimeEquals(string a, string b)
        {
            if (a == null || b == null)
                return false;
            if (a.Length != b.Length)
                return false;

            int diff = 0;
            for (int i = 0; i < a.Length; i++)
            {
                diff |= a[i] ^ b[i];
            }

            return diff == 0;
        }

        public string ToJson()
        {
            return JsonUtility.ToJson(this);
        }

        public static bool TryFromJson(string json, out RunReplayLog log, out string error)
        {
            log = null;
            if (string.IsNullOrEmpty(json))
            {
                error = "Replay JSON is empty.";
                return false;
            }

            if (Encoding.UTF8.GetByteCount(json) > MaxPayloadBytes)
            {
                error = "Replay payload exceeds maximum byte size.";
                return false;
            }

            RunReplayLog parsed;
            try
            {
                parsed = JsonUtility.FromJson<RunReplayLog>(json);
            }
            catch (Exception ex)
            {
                error = "Replay JSON could not be parsed: " + ex.Message;
                return false;
            }

            if (parsed == null)
            {
                error = "Replay JSON deserialized to null.";
                return false;
            }

            if (parsed.events == null)
                parsed.events = new List<ReplayEvent>();
            if (parsed.checkpoints == null)
                parsed.checkpoints = new List<RoomCheckpoint>();

            if (!parsed.VerifyIntegrity(out error))
                return false;

            log = parsed;
            error = null;
            return true;
        }

        public bool VerifyIntegrity(out string reason)
        {
            if (formatVersion != CurrentFormatVersion)
            {
                reason = "Unsupported replay format version.";
                return false;
            }

            if (saveVersion < 0)
            {
                reason = "Save version must be non-negative.";
                return false;
            }

            if (!DailySeedProvider.IsValidUtcDay(utcDay))
            {
                reason = "Invalid utcDay format.";
                return false;
            }

            if (seed <= 0)
            {
                reason = "Seed must be a positive 31-bit integer.";
                return false;
            }

            if (isDailyRun && seed != DailySeedProvider.DeriveDailySeed(utcDay))
            {
                reason = "Daily run seed does not match utcDay.";
                return false;
            }

            if (events == null || events.Count > MaxEvents)
            {
                reason = "Replay event count exceeds limit.";
                return false;
            }

            if (checkpoints == null || checkpoints.Count > MaxCheckpoints)
            {
                reason = "Replay checkpoint count exceeds limit.";
                return false;
            }

            int lastEventTick = 0;
            for (int i = 0; i < events.Count; i++)
            {
                ReplayEvent ev = events[i];
                if (ev.tick < 0 || (i > 0 && ev.tick < lastEventTick))
                {
                    reason = "Event ticks must be non-negative and monotonic.";
                    return false;
                }

                if (!IsValidEventKind(ev.kind))
                {
                    reason = "Unknown replay event kind.";
                    return false;
                }

                lastEventTick = ev.tick;
            }

            string prevHash = ComputeGenesisHash(formatVersion, utcDay, seed);
            int lastCheckpointTick = 0;
            for (int i = 0; i < checkpoints.Count; i++)
            {
                RoomCheckpoint cp = checkpoints[i];
                if (cp.tick < 0 || (i > 0 && cp.tick < lastCheckpointTick))
                {
                    reason = "Checkpoint ticks must be non-negative and monotonic.";
                    return false;
                }

                if (cp.roomIndex < 0 || cp.hp < 0 || cp.score < 0)
                {
                    reason = "Checkpoint values must be non-negative.";
                    return false;
                }

                if (!IsLowerHexSha256(cp.rollingHash))
                {
                    reason = "Checkpoint rollingHash is malformed.";
                    return false;
                }

                string expectedHash = ComputeCheckpointHash(
                    prevHash,
                    cp.tick,
                    cp.roomIndex,
                    cp.hp,
                    cp.score,
                    cp.rngCursor);

                if (!FixedTimeEquals(cp.rollingHash, expectedHash))
                {
                    reason = "Checkpoint rolling hash mismatch.";
                    return false;
                }

                prevHash = expectedHash;
                lastCheckpointTick = cp.tick;
            }

            if (!IsLowerHexSha256(finalDigest))
            {
                reason = "Final digest is malformed.";
                return false;
            }

            string expectedFinalDigest = ComputeFinalDigest(prevHash, events.Count, lastEventTick);
            if (!FixedTimeEquals(finalDigest, expectedFinalDigest))
            {
                reason = "Final digest mismatch.";
                return false;
            }

            reason = null;
            return true;
        }

        private static bool IsLowerHexSha256(string value)
        {
            if (value == null || value.Length != Sha256HexLength)
                return false;

            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool valid = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
                if (!valid)
                    return false;
            }

            return true;
        }

        private static string ComputeSha256Hex(string text)
        {
            byte[] input = Encoding.UTF8.GetBytes(text);
            byte[] hash;
            using (SHA256 sha = SHA256.Create())
            {
                hash = sha.ComputeHash(input);
            }

            char[] chars = new char[hash.Length * 2];
            for (int i = 0; i < hash.Length; i++)
            {
                byte b = hash[i];
                chars[i * 2] = HexDigits[b >> 4];
                chars[i * 2 + 1] = HexDigits[b & 0x0F];
            }

            return new string(chars);
        }
    }
}
