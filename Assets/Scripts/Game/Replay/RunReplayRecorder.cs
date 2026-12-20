using System;
using System.Collections.Generic;

namespace LightSouls.Game.Replay
{
    public sealed class RunReplayRecorder
    {
        private RunReplayLog _log;
        private string _lastHash;
        private int _lastEventTick;
        private int _lastCheckpointTick;
        private bool _hasEvent;
        private bool _hasCheckpoint;
        private bool _finalized;

        public bool IsRecording => _log != null && !_finalized;

        public void StartRun(string utcDay, int seed, bool isDailyRun, string gameVersion, int saveVersion)
        {
            if (!DailySeedProvider.IsValidUtcDay(utcDay))
                throw new ArgumentException("utcDay must be a valid YYYY-MM-DD calendar date.", nameof(utcDay));
            if (seed <= 0)
                throw new ArgumentOutOfRangeException(nameof(seed), "Seed must be a positive 31-bit integer.");
            if (saveVersion < 0)
                throw new ArgumentOutOfRangeException(nameof(saveVersion), "SaveVersion must be non-negative.");

            _log = new RunReplayLog
            {
                formatVersion = RunReplayLog.CurrentFormatVersion,
                gameVersion = gameVersion ?? string.Empty,
                saveVersion = saveVersion,
                utcDay = utcDay,
                seed = seed,
                isDailyRun = isDailyRun,
                events = new List<ReplayEvent>(),
                checkpoints = new List<RoomCheckpoint>(),
                finalDigest = string.Empty
            };

            _lastHash = RunReplayLog.ComputeGenesisHash(_log.formatVersion, utcDay, seed);
            _lastEventTick = 0;
            _lastCheckpointTick = 0;
            _hasEvent = false;
            _hasCheckpoint = false;
            _finalized = false;
        }

        public bool RecordEvent(int tick, ReplayEventKind kind, int arg0 = 0, int arg1 = 0)
        {
            if (_log == null || _finalized)
                return false;
            if (tick < 0 || (_hasEvent && tick < _lastEventTick))
                return false;
            if (!RunReplayLog.IsValidEventKind((int)kind))
                return false;
            if (_log.events.Count >= RunReplayLog.MaxEvents)
                return false;

            _log.events.Add(new ReplayEvent
            {
                tick = tick,
                kind = (int)kind,
                arg0 = arg0,
                arg1 = arg1
            });
            _lastEventTick = tick;
            _hasEvent = true;
            return true;
        }

        public bool RecordRoomCheckpoint(int tick, int roomIndex, int hp, int score, int rngCursor)
        {
            if (_log == null || _finalized)
                return false;
            if (tick < 0 || (_hasCheckpoint && tick < _lastCheckpointTick))
                return false;
            if (roomIndex < 0 || hp < 0 || score < 0)
                return false;
            if (_log.checkpoints.Count >= RunReplayLog.MaxCheckpoints)
                return false;

            string rollingHash = RunReplayLog.ComputeCheckpointHash(
                _lastHash,
                tick,
                roomIndex,
                hp,
                score,
                rngCursor);

            _log.checkpoints.Add(new RoomCheckpoint
            {
                tick = tick,
                roomIndex = roomIndex,
                hp = hp,
                score = score,
                rngCursor = rngCursor,
                rollingHash = rollingHash
            });

            _lastHash = rollingHash;
            _lastCheckpointTick = tick;
            _hasCheckpoint = true;
            return true;
        }

        public RunReplayLog FinalizeLog()
        {
            if (_log == null)
                throw new InvalidOperationException("StartRun must be called before FinalizeLog.");

            if (!_finalized)
            {
                int lastTick = _hasEvent ? _lastEventTick : 0;
                _log.finalDigest = RunReplayLog.ComputeFinalDigest(_lastHash, _log.events.Count, lastTick);
                _finalized = true;
            }

            return _log;
        }
    }
}
