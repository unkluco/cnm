using System;
using LightSouls.MapGeneration;

namespace LightSouls.Game.Replay
{
    public sealed class DailyDungeonCoordinator
    {
        private RunReplayRecorder _recorder;
        private int _lastScore;

        public DailyRunSession ActiveSession { get; private set; }
        public bool IsActive { get; private set; }
        public string LastError { get; private set; }

        public bool StartDailyRun(
            DateTime utcNow,
            string gameVersion,
            int saveVersion,
            DungeonGenerator generator = null)
        {
            Func<int, bool> callback = null;
            Func<string> errorProvider = null;

            if (generator != null)
            {
                callback = seed => generator.GenerateWithSeed(seed);
                errorProvider = () => string.IsNullOrEmpty(generator.LastError)
                    ? "DungeonGenerator failed to generate daily dungeon."
                    : generator.LastError;
            }

            return StartDailyRunCore(utcNow, gameVersion, saveVersion, callback, errorProvider);
        }

        public bool StartDailyRun(
            DateTime utcNow,
            string gameVersion,
            int saveVersion,
            Func<int, bool> seedGeneratorCallback)
        {
            return StartDailyRunCore(
                utcNow,
                gameVersion,
                saveVersion,
                seedGeneratorCallback,
                () => "Daily dungeon generator callback returned false.");
        }

        private bool StartDailyRunCore(
            DateTime utcNow,
            string gameVersion,
            int saveVersion,
            Func<int, bool> seedGeneratorCallback,
            Func<string> errorProvider)
        {
            ResetActiveState();

            if (saveVersion < 0)
            {
                LastError = "SaveVersion must be non-negative.";
                return false;
            }

            string utcDay = DailySeedProvider.FormatUtcDay(utcNow);
            int seed = DailySeedProvider.DeriveDailySeed(utcDay);
            var session = new DailyRunSession(utcDay, seed, gameVersion, saveVersion);

            if (seedGeneratorCallback != null && !seedGeneratorCallback(session.Seed))
            {
                LastError = errorProvider != null
                    ? errorProvider()
                    : "Daily dungeon generation failed.";
                return false;
            }

            var recorder = new RunReplayRecorder();
            recorder.StartRun(session.UtcDay, session.Seed, true, session.GameVersion, session.SaveVersion);
            if (!recorder.RecordEvent(0, ReplayEventKind.RunStart, 0, 0))
            {
                LastError = "Failed to record RunStart event.";
                return false;
            }

            _recorder = recorder;
            _lastScore = 0;
            ActiveSession = session;
            IsActive = true;
            LastError = null;
            return true;
        }

        public bool RecordRoomEntered(int tick, int roomIndex)
        {
            return RecordActiveEvent(tick, ReplayEventKind.RoomEntered, roomIndex, 0);
        }

        public bool RecordRuneCast(int tick, int glyphId)
        {
            return RecordActiveEvent(tick, ReplayEventKind.RuneCast, glyphId, 0);
        }

        public bool RecordEnemyDefeated(int tick, int enemyKind)
        {
            return RecordActiveEvent(tick, ReplayEventKind.EnemyDefeated, enemyKind, 0);
        }

        public bool RecordDamageTaken(int tick, int amount)
        {
            return RecordActiveEvent(tick, ReplayEventKind.DamageTaken, amount, 0);
        }

        public bool RecordRoomCleared(int tick, int roomIndex, int currentHp, int score, int rngCursor)
        {
            if (!IsActive || _recorder == null)
                return false;
            if (roomIndex < 0 || currentHp < 0 || score < 0)
                return false;

            if (!_recorder.RecordEvent(tick, ReplayEventKind.RoomCleared, roomIndex, score))
                return false;

            if (!_recorder.RecordRoomCheckpoint(tick, roomIndex, currentHp, score, rngCursor))
                return false;

            _lastScore = score;
            return true;
        }

        public bool RecordBossDefeated(int tick, int bossKind)
        {
            return RecordActiveEvent(tick, ReplayEventKind.BossDefeated, bossKind, 0);
        }

        public bool CompleteDailyRun(int tick, bool victory, out string submitJson)
        {
            submitJson = null;
            if (!IsActive || _recorder == null)
            {
                LastError = "No active daily run.";
                return false;
            }

            if (!_recorder.RecordEvent(tick, ReplayEventKind.RunEnded, victory ? 1 : 0, _lastScore))
            {
                LastError = "Failed to record RunEnded event.";
                return false;
            }

            RunReplayLog log = _recorder.FinalizeLog();
            if (!log.VerifyIntegrity(out string reason))
            {
                ResetActiveState();
                LastError = reason;
                return false;
            }

            submitJson = log.ToJson();
            ResetActiveState();
            LastError = null;
            return true;
        }

        private bool RecordActiveEvent(int tick, ReplayEventKind kind, int arg0, int arg1)
        {
            if (!IsActive || _recorder == null)
                return false;

            return _recorder.RecordEvent(tick, kind, arg0, arg1);
        }

        private void ResetActiveState()
        {
            _recorder = null;
            _lastScore = 0;
            ActiveSession = default;
            IsActive = false;
        }
    }
}
