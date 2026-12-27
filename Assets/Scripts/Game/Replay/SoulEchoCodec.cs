using System;
using System.Collections.Generic;
using UnityEngine;

namespace LightSouls.Game.Replay
{
    public enum SoulEchoEventKind : byte
    {
        RuneCast = 0,
        PerfectInkCast = 1,
        RuneClash = 2,
        Dash = 3,
        Death = 4
    }

    public struct SoulEchoKeyframe
    {
        public float TimeSeconds;
        public float X;
        public float Z;
        public float YawDeg;

        public SoulEchoKeyframe(float timeSeconds, float x, float z, float yawDeg)
        {
            TimeSeconds = timeSeconds;
            X = x;
            Z = z;
            YawDeg = yawDeg;
        }
    }

    public struct SoulEchoEvent
    {
        public float TimeSeconds;
        public SoulEchoEventKind Kind;
        public byte GlyphId;
        public byte Flags;

        public SoulEchoEvent(float timeSeconds, SoulEchoEventKind kind, byte glyphId, byte flags = 0)
        {
            TimeSeconds = timeSeconds;
            Kind = kind;
            GlyphId = glyphId;
            Flags = flags;
        }
    }

    /// <summary>
    /// Pre-allocated playback track supporting zero-GC monotonic cursor sampling,
    /// binary-search scrubbing, and parallel discrete event dequeuing.
    /// </summary>
    public sealed class SoulEchoTrack
    {
        public int Seed;
        public float TotalDurationSeconds;
        public SoulEchoKeyframe[] Keyframes;
        public int KeyframeCount;
        public SoulEchoEvent[] Events;
        public int EventCount;

        public SoulEchoTrack(int initialKeyframeCapacity = 64, int initialEventCapacity = 16)
        {
            Keyframes = new SoulEchoKeyframe[Math.Max(0, initialKeyframeCapacity)];
            Events = new SoulEchoEvent[Math.Max(0, initialEventCapacity)];
        }

        public void Clear()
        {
            Seed = 0;
            TotalDurationSeconds = 0f;
            KeyframeCount = 0;
            EventCount = 0;
        }

        internal void EnsureKeyframeCapacity(int required)
        {
            if (Keyframes == null)
            {
                Keyframes = new SoulEchoKeyframe[Math.Max(16, required)];
            }
            else if (Keyframes.Length < required)
            {
                Array.Resize(ref Keyframes, required);
            }
        }

        internal void EnsureEventCapacity(int required)
        {
            if (Events == null)
            {
                Events = new SoulEchoEvent[Math.Max(8, required)];
            }
            else if (Events.Length < required)
            {
                Array.Resize(ref Events, required);
            }
        }

        public bool SampleAt(float timeSeconds, ref int cursor, out Vector3 position, out float yawDeg)
        {
            if (KeyframeCount <= 0 || Keyframes == null)
            {
                position = Vector3.zero;
                yawDeg = 0f;
                return false;
            }

            if (KeyframeCount == 1 || timeSeconds <= Keyframes[0].TimeSeconds)
            {
                cursor = 0;
                ref SoulEchoKeyframe first = ref Keyframes[0];
                position = new Vector3(first.X, 0f, first.Z);
                yawDeg = first.YawDeg;
                return true;
            }

            int lastIdx = KeyframeCount - 1;
            if (timeSeconds >= Keyframes[lastIdx].TimeSeconds)
            {
                cursor = lastIdx;
                ref SoulEchoKeyframe last = ref Keyframes[lastIdx];
                position = new Vector3(last.X, 0f, last.Z);
                yawDeg = last.YawDeg;
                return true;
            }

            if (cursor < 0 || cursor >= lastIdx)
            {
                cursor = 0;
            }

            if (timeSeconds < Keyframes[cursor].TimeSeconds)
            {
                // Binary search when scrubbing backwards.
                int lo = 0;
                int hi = cursor;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) >> 1;
                    if (Keyframes[mid].TimeSeconds <= timeSeconds)
                    {
                        lo = mid;
                    }
                    else
                    {
                        hi = mid - 1;
                    }
                }
                cursor = lo;
            }
            else
            {
                // O(1) monotonic walk during steady-state forward playback.
                while (cursor + 1 < lastIdx && Keyframes[cursor + 1].TimeSeconds <= timeSeconds)
                {
                    cursor++;
                }
            }

            ref SoulEchoKeyframe a = ref Keyframes[cursor];
            ref SoulEchoKeyframe b = ref Keyframes[cursor + 1];
            float span = b.TimeSeconds - a.TimeSeconds;
            float t = span > 0.0001f ? Mathf.Clamp01((timeSeconds - a.TimeSeconds) / span) : 0f;

            position = new Vector3(
                a.X + (b.X - a.X) * t,
                0f,
                a.Z + (b.Z - a.Z) * t);
            yawDeg = Mathf.LerpAngle(a.YawDeg, b.YawDeg, t);
            return true;
        }

        public bool TryDequeueEvent(float currentTimeSeconds, ref int eventCursor, out SoulEchoEvent ev)
        {
            if (Events != null && eventCursor >= 0 && eventCursor < EventCount)
            {
                ref SoulEchoEvent candidate = ref Events[eventCursor];
                if (candidate.TimeSeconds <= currentTimeSeconds)
                {
                    ev = candidate;
                    eventCursor++;
                    return true;
                }
            }

            ev = default;
            return false;
        }

        public int FindEventCursor(float timeSeconds)
        {
            if (Events == null || EventCount <= 0)
            {
                return 0;
            }

            int lo = 0;
            int hi = EventCount;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (Events[mid].TimeSeconds < timeSeconds)
                {
                    lo = mid + 1;
                }
                else
                {
                    hi = mid;
                }
            }
            return lo;
        }
    }

    /// <summary>
    /// Bounded recorder buffer applying dead-reckoning spatial/angle suppression and heartbeat keyframes.
    /// </summary>
    public sealed class SoulEchoRecorderBuffer
    {
        private readonly List<SoulEchoKeyframe> _keyframes = new List<SoulEchoKeyframe>(256);
        private readonly List<SoulEchoEvent> _events = new List<SoulEchoEvent>(64);
        private int _seed;
        private bool _hasKeyframe;
        private float _lastSampleTime;
        private float _lastX;
        private float _lastZ;
        private float _lastYaw;
        private float _lastEventTime;

        public int Seed => _seed;
        public int KeyframeCount => _keyframes.Count;
        public int EventCount => _events.Count;
        public IReadOnlyList<SoulEchoKeyframe> Keyframes => _keyframes;
        public IReadOnlyList<SoulEchoEvent> Events => _events;

        public void Reset(int seed)
        {
            _seed = seed;
            _keyframes.Clear();
            _events.Clear();
            _hasKeyframe = false;
            _lastSampleTime = 0f;
            _lastX = 0f;
            _lastZ = 0f;
            _lastYaw = 0f;
            _lastEventTime = 0f;
        }

        public bool RecordMotion(float timeSeconds, Vector3 position, float yawDeg)
        {
            if (float.IsNaN(timeSeconds) || float.IsInfinity(timeSeconds) || timeSeconds < 0f)
            {
                return false;
            }
            if (_keyframes.Count >= SoulEchoCodec.MaxKeyframes)
            {
                return false;
            }

            float normalizedYaw = NormalizeYaw(yawDeg);
            if (_hasKeyframe)
            {
                if (timeSeconds < _lastSampleTime)
                {
                    return false;
                }

                float dtMs = (timeSeconds - _lastSampleTime) * 1000f;
                if (dtMs < SoulEchoCodec.MinSampleIntervalMs)
                {
                    return false;
                }

                float dx = position.x - _lastX;
                float dz = position.z - _lastZ;
                float distSq = dx * dx + dz * dz;
                float yawDelta = Mathf.Abs(Mathf.DeltaAngle(_lastYaw, normalizedYaw));
                bool moved = distSq >= (SoulEchoCodec.MinMoveDeltaMeters * SoulEchoCodec.MinMoveDeltaMeters);
                bool turned = yawDelta >= SoulEchoCodec.MinYawDeltaDeg;
                bool heartbeat = dtMs >= SoulEchoCodec.IdleHeartbeatMs;
                if (!moved && !turned && !heartbeat)
                {
                    return false;
                }
            }

            _keyframes.Add(new SoulEchoKeyframe(timeSeconds, position.x, position.z, normalizedYaw));
            _hasKeyframe = true;
            _lastSampleTime = timeSeconds;
            _lastX = position.x;
            _lastZ = position.z;
            _lastYaw = normalizedYaw;
            return true;
        }

        public bool RecordEvent(float timeSeconds, SoulEchoEventKind kind, byte glyphId = 255, byte flags = 0)
        {
            if (float.IsNaN(timeSeconds) || float.IsInfinity(timeSeconds) || timeSeconds < 0f)
            {
                return false;
            }
            if (_events.Count >= SoulEchoCodec.MaxEvents)
            {
                return false;
            }
            if (_events.Count > 0 && timeSeconds < _lastEventTime)
            {
                return false;
            }

            _events.Add(new SoulEchoEvent(timeSeconds, kind, glyphId, flags));
            _lastEventTime = timeSeconds;
            return true;
        }

        public byte[] BuildPayload(int maxBytes = SoulEchoCodec.MaxBinaryBytes)
        {
            return SoulEchoCodec.Encode(_seed, _keyframes, _events, maxBytes);
        }

        private static float NormalizeYaw(float yawDeg)
        {
            float y = yawDeg % 360f;
            if (y < 0f)
            {
                y += 360f;
            }
            return y;
        }
    }

    /// <summary>
    /// Binary delta-compressed codec for Soul Echo ghosts (magic + version + CRC32, <= 16 KB wire budget).
    /// Layout:
    ///   Header (24 B): magic:u32, version:u16, flags:u16, seed:i32, durationMs:u32, kfCount:u16, evCount:u16, crc32:u32
    ///   Origin (9 B, if kfCount > 0): originXCm:i32, originZCm:i32, originYaw:u8
    ///   Delta frames ((kfCount - 1) * 7 B): dtMs:u16, dxCm:i16, dzCm:i16, yaw:u8
    ///   Events (evCount * 5 B): dtMs:u16, kind:u8, glyphId:u8, flags:u8
    /// </summary>
    public static class SoulEchoCodec
    {
        public const uint Magic = 0x4345534Cu; // "LSEC" little-endian
        public const ushort CurrentFormatVersion = 1;
        public const int HeaderSize = 24;
        public const int OriginSize = 9;
        public const int KeyframeDeltaSize = 7;
        public const int EventSize = 5;

        public const int MaxWireBytes = 16384;
        public const int MaxBinaryBytes = 12000; // Base64 <= 16000 bytes (< 16 KB wire cap)
        public const int MaxKeyframes = 8192;
        public const int MaxEvents = 512;

        public const int MinSampleIntervalMs = 100;
        public const float MinMoveDeltaMeters = 0.08f;
        public const float MinYawDeltaDeg = 5f;
        public const int IdleHeartbeatMs = 1000;

        private const int MaxAbsDeltaCm = 32767;
        private const int MaxDeltaMs = 65535;
        private const int CrcOffset = 20;

        private static readonly uint[] CrcTable = BuildCrc32Table();

        public static byte[] Encode(
            int seed,
            IReadOnlyList<SoulEchoKeyframe> keyframes,
            IReadOnlyList<SoulEchoEvent> events,
            int maxBytes = MaxBinaryBytes)
        {
            int clampedMaxBytes = Mathf.Clamp(maxBytes, HeaderSize, MaxWireBytes);
            int rawKfCount = keyframes != null ? keyframes.Count : 0;
            int rawEvCount = events != null ? events.Count : 0;

            int evCount = Math.Min(rawEvCount, Math.Min(MaxEvents, (clampedMaxBytes - HeaderSize) / EventSize));
            if (evCount < 0)
            {
                evCount = 0;
            }

            int eventBytes = evCount * EventSize;
            int kfBudgetBytes = clampedMaxBytes - HeaderSize - eventBytes;
            int maxFitKf = kfBudgetBytes >= OriginSize
                ? 1 + (kfBudgetBytes - OriginSize) / KeyframeDeltaSize
                : 0;
            int targetKfCount = Math.Min(rawKfCount, Math.Min(MaxKeyframes, maxFitKf));

            // Expand keyframes only if a huge spatial/time jump would exceed int16/uint16 delta limits,
            // respecting targetKfCount via deterministic downsampling when needed.
            var selectedKf = new List<SoulEchoKeyframe>(Math.Max(0, targetKfCount));
            if (targetKfCount > 0)
            {
                if (rawKfCount <= targetKfCount)
                {
                    for (int i = 0; i < rawKfCount; i++)
                    {
                        selectedKf.Add(keyframes[i]);
                    }
                }
                else if (targetKfCount == 1)
                {
                    selectedKf.Add(keyframes[0]);
                }
                else
                {
                    // Deterministic uniform downsampling always preserving first and last keyframe.
                    for (int i = 0; i < targetKfCount; i++)
                    {
                        int srcIdx = (int)((long)i * (rawKfCount - 1) / (targetKfCount - 1));
                        selectedKf.Add(keyframes[srcIdx]);
                    }
                }
            }

            int kfCount = selectedKf.Count;
            uint durationMs = 0;
            if (kfCount > 0)
            {
                durationMs = Math.Max(durationMs, ToMillis(selectedKf[kfCount - 1].TimeSeconds));
            }
            if (evCount > 0)
            {
                durationMs = Math.Max(durationMs, ToMillis(events[evCount - 1].TimeSeconds));
            }

            int kfBytes = kfCount > 0 ? OriginSize + (kfCount - 1) * KeyframeDeltaSize : 0;
            int totalBytes = HeaderSize + kfBytes + evCount * EventSize;
            byte[] buffer = new byte[totalBytes];

            int offset = 0;
            WriteU32(buffer, ref offset, Magic);
            WriteU16(buffer, ref offset, CurrentFormatVersion);
            WriteU16(buffer, ref offset, 0); // flags reserved
            WriteI32(buffer, ref offset, seed);
            WriteU32(buffer, ref offset, durationMs);
            WriteU16(buffer, ref offset, (ushort)kfCount);
            WriteU16(buffer, ref offset, (ushort)evCount);
            WriteU32(buffer, ref offset, 0u); // CRC placeholder

            if (kfCount > 0)
            {
                SoulEchoKeyframe origin = selectedKf[0];
                int prevXCm = ToCentimeters(origin.X);
                int prevZCm = ToCentimeters(origin.Z);
                uint prevMs = ToMillis(origin.TimeSeconds);

                WriteI32(buffer, ref offset, prevXCm);
                WriteI32(buffer, ref offset, prevZCm);
                buffer[offset++] = QuantizeYaw(origin.YawDeg);

                for (int i = 1; i < kfCount; i++)
                {
                    SoulEchoKeyframe kf = selectedKf[i];
                    uint currMs = ToMillis(kf.TimeSeconds);
                    uint dtMs = currMs >= prevMs ? currMs - prevMs : 0u;
                    if (dtMs > MaxDeltaMs)
                    {
                        dtMs = MaxDeltaMs;
                    }

                    int targetXCm = ToCentimeters(kf.X);
                    int targetZCm = ToCentimeters(kf.Z);
                    int dxCm = Mathf.Clamp(targetXCm - prevXCm, -MaxAbsDeltaCm, MaxAbsDeltaCm);
                    int dzCm = Mathf.Clamp(targetZCm - prevZCm, -MaxAbsDeltaCm, MaxAbsDeltaCm);

                    WriteU16(buffer, ref offset, (ushort)dtMs);
                    WriteI16(buffer, ref offset, (short)dxCm);
                    WriteI16(buffer, ref offset, (short)dzCm);
                    buffer[offset++] = QuantizeYaw(kf.YawDeg);

                    prevMs += dtMs;
                    prevXCm += dxCm;
                    prevZCm += dzCm;
                }
            }

            uint prevEvMs = 0;
            for (int i = 0; i < evCount; i++)
            {
                SoulEchoEvent ev = events[i];
                uint currEvMs = ToMillis(ev.TimeSeconds);
                uint dtEvMs = currEvMs >= prevEvMs ? currEvMs - prevEvMs : 0u;
                if (dtEvMs > MaxDeltaMs)
                {
                    dtEvMs = MaxDeltaMs;
                }

                WriteU16(buffer, ref offset, (ushort)dtEvMs);
                buffer[offset++] = (byte)ev.Kind;
                buffer[offset++] = ev.GlyphId;
                buffer[offset++] = ev.Flags;
                prevEvMs += dtEvMs;
            }

            uint crc = ComputeCrc32(buffer, buffer.Length);
            int crcPos = CrcOffset;
            WriteU32(buffer, ref crcPos, crc);
            return buffer;
        }

        public static string EncodeBase64(
            int seed,
            IReadOnlyList<SoulEchoKeyframe> keyframes,
            IReadOnlyList<SoulEchoEvent> events,
            int maxBytes = MaxBinaryBytes)
        {
            byte[] bytes = Encode(seed, keyframes, events, maxBytes);
            return Convert.ToBase64String(bytes);
        }

        public static bool TryDecode(byte[] bytes, out SoulEchoTrack track, out string error)
        {
            var target = new SoulEchoTrack(0, 0);
            if (!TryDecodeInto(bytes, target, out error))
            {
                track = null;
                return false;
            }

            track = target;
            return true;
        }

        public static bool TryDecodeBase64(string base64, out SoulEchoTrack track, out string error)
        {
            track = null;
            if (string.IsNullOrEmpty(base64))
            {
                error = "Ghost base64 payload is empty.";
                return false;
            }
            if (base64.Length > MaxWireBytes)
            {
                error = "Ghost base64 payload exceeds 16 KB limit.";
                return false;
            }

            byte[] raw;
            try
            {
                raw = Convert.FromBase64String(base64);
            }
            catch (FormatException)
            {
                error = "Ghost base64 payload is malformed.";
                return false;
            }

            return TryDecode(raw, out track, out error);
        }

        public static bool TryDecodeInto(byte[] bytes, SoulEchoTrack target, out string error)
        {
            error = null;
            if (target == null)
            {
                error = "Target track is null.";
                return false;
            }

            target.Clear();
            if (bytes == null || bytes.Length < HeaderSize)
            {
                error = "Payload is null or shorter than header.";
                return false;
            }
            if (bytes.Length > MaxWireBytes)
            {
                error = "Payload exceeds maximum byte limit.";
                return false;
            }

            int offset = 0;
            uint magic = ReadU32(bytes, ref offset);
            if (magic != Magic)
            {
                error = "Invalid Soul Echo magic bytes.";
                return false;
            }

            ushort version = ReadU16(bytes, ref offset);
            if (version != CurrentFormatVersion)
            {
                error = "Unsupported Soul Echo format version.";
                return false;
            }

            offset += 2; // reserved flags
            int seed = ReadI32(bytes, ref offset);
            uint durationMs = ReadU32(bytes, ref offset);
            ushort kfCount = ReadU16(bytes, ref offset);
            ushort evCount = ReadU16(bytes, ref offset);
            uint storedCrc = ReadU32(bytes, ref offset);

            if (kfCount > MaxKeyframes || evCount > MaxEvents)
            {
                error = "Payload element counts exceed bounds.";
                return false;
            }

            long expectedLen = HeaderSize
                + (kfCount > 0 ? OriginSize + (long)(kfCount - 1) * KeyframeDeltaSize : 0L)
                + (long)evCount * EventSize;

            if (expectedLen != bytes.Length)
            {
                error = "Payload length does not match header counts.";
                return false;
            }

            uint computedCrc = ComputeCrc32(bytes, bytes.Length);
            if (computedCrc != storedCrc)
            {
                error = "Soul Echo CRC32 checksum mismatch.";
                return false;
            }

            target.Seed = seed;
            target.TotalDurationSeconds = durationMs * 0.001f;
            target.KeyframeCount = kfCount;
            target.EventCount = evCount;

            if (kfCount > 0)
            {
                target.EnsureKeyframeCapacity(kfCount);
                int xCm = ReadI32(bytes, ref offset);
                int zCm = ReadI32(bytes, ref offset);
                byte yawByte = bytes[offset++];
                uint ms = 0;

                target.Keyframes[0] = new SoulEchoKeyframe(0f, xCm * 0.01f, zCm * 0.01f, DequantizeYaw(yawByte));
                for (int i = 1; i < kfCount; i++)
                {
                    ushort dtMs = ReadU16(bytes, ref offset);
                    short dxCm = ReadI16(bytes, ref offset);
                    short dzCm = ReadI16(bytes, ref offset);
                    byte frameYaw = bytes[offset++];

                    ms += dtMs;
                    xCm += dxCm;
                    zCm += dzCm;
                    target.Keyframes[i] = new SoulEchoKeyframe(ms * 0.001f, xCm * 0.01f, zCm * 0.01f, DequantizeYaw(frameYaw));
                }
            }

            if (evCount > 0)
            {
                target.EnsureEventCapacity(evCount);
                uint evMs = 0;
                for (int i = 0; i < evCount; i++)
                {
                    ushort dtMs = ReadU16(bytes, ref offset);
                    byte kindByte = bytes[offset++];
                    byte glyphId = bytes[offset++];
                    byte flags = bytes[offset++];

                    evMs += dtMs;
                    if (kindByte > (byte)SoulEchoEventKind.Death)
                    {
                        target.Clear();
                        error = "Invalid Soul Echo event kind.";
                        return false;
                    }

                    target.Events[i] = new SoulEchoEvent(evMs * 0.001f, (SoulEchoEventKind)kindByte, glyphId, flags);
                }
            }

            return true;
        }

        private static uint ToMillis(float seconds)
        {
            if (seconds <= 0f || float.IsNaN(seconds) || float.IsInfinity(seconds))
            {
                return 0u;
            }
            double ms = Math.Round(seconds * 1000.0);
            if (ms > uint.MaxValue)
            {
                return uint.MaxValue;
            }
            return (uint)ms;
        }

        private static int ToCentimeters(float meters)
        {
            if (float.IsNaN(meters) || float.IsInfinity(meters))
            {
                return 0;
            }
            double cm = Math.Round(meters * 100.0);
            if (cm > int.MaxValue) return int.MaxValue;
            if (cm < int.MinValue) return int.MinValue;
            return (int)cm;
        }

        private static byte QuantizeYaw(float yawDeg)
        {
            float y = yawDeg % 360f;
            if (y < 0f)
            {
                y += 360f;
            }
            int q = Mathf.RoundToInt(y * (256f / 360f)) & 0xFF;
            return (byte)q;
        }

        private static float DequantizeYaw(byte quantized)
        {
            return quantized * (360f / 256f);
        }

        private static void WriteU16(byte[] buf, ref int offset, ushort v)
        {
            buf[offset++] = (byte)(v & 0xFF);
            buf[offset++] = (byte)((v >> 8) & 0xFF);
        }

        private static void WriteI16(byte[] buf, ref int offset, short v)
        {
            WriteU16(buf, ref offset, (ushort)v);
        }

        private static void WriteU32(byte[] buf, ref int offset, uint v)
        {
            buf[offset++] = (byte)(v & 0xFF);
            buf[offset++] = (byte)((v >> 8) & 0xFF);
            buf[offset++] = (byte)((v >> 16) & 0xFF);
            buf[offset++] = (byte)((v >> 24) & 0xFF);
        }

        private static void WriteI32(byte[] buf, ref int offset, int v)
        {
            WriteU32(buf, ref offset, (uint)v);
        }

        private static ushort ReadU16(byte[] buf, ref int offset)
        {
            ushort v = (ushort)(buf[offset] | (buf[offset + 1] << 8));
            offset += 2;
            return v;
        }

        private static short ReadI16(byte[] buf, ref int offset)
        {
            return (short)ReadU16(buf, ref offset);
        }

        private static uint ReadU32(byte[] buf, ref int offset)
        {
            uint v = (uint)(buf[offset]
                | (buf[offset + 1] << 8)
                | (buf[offset + 2] << 16)
                | (buf[offset + 3] << 24));
            offset += 4;
            return v;
        }

        private static int ReadI32(byte[] buf, ref int offset)
        {
            return (int)ReadU32(buf, ref offset);
        }

        private static uint[] BuildCrc32Table()
        {
            uint[] table = new uint[256];
            const uint poly = 0xEDB88320u;
            for (uint i = 0; i < 256; i++)
            {
                uint c = i;
                for (int bit = 0; bit < 8; bit++)
                {
                    c = (c & 1u) != 0u ? (poly ^ (c >> 1)) : (c >> 1);
                }
                table[i] = c;
            }
            return table;
        }

        /// <summary>Computes IEEE 802.3 CRC32 treating header bytes [20..24] as zeros.</summary>
        private static uint ComputeCrc32(byte[] data, int length)
        {
            uint crc = 0xFFFFFFFFu;
            for (int i = 0; i < length; i++)
            {
                byte b = (i >= CrcOffset && i < CrcOffset + 4) ? (byte)0 : data[i];
                crc = CrcTable[(crc ^ b) & 0xFFu] ^ (crc >> 8);
            }
            return crc ^ 0xFFFFFFFFu;
        }
    }
}
