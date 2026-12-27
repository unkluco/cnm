using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LightSouls.Combat.Runes;
using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Game.Progression
{
    /// <summary>
    /// Tracks rune mastery levels (1-5) and achievements with bounded atomic JSON persistence.
    /// </summary>
    public sealed class RuneMasteryTracker
    {
        public const int MaxFileBytes = 65536;
        private const string DefaultFileName = "player_progression.json";

        private readonly string _storagePath;
        private readonly bool _usesDefaultPath;
        private PlayerProgressionState _state;

        public string StoragePath => _storagePath;
        public string DeviceId { get; }
        public string OwnerPlayerId { get; }
        public PlayerProgressionState State => _state;

        public event Action<string> AchievementUnlocked;

        public RuneMasteryTracker(string storagePath = null, string deviceId = null, string ownerPlayerId = null)
        {
            _usesDefaultPath = string.IsNullOrWhiteSpace(storagePath);
            OwnerPlayerId = !string.IsNullOrWhiteSpace(ownerPlayerId)
                ? ownerPlayerId.Trim()
                : (_usesDefaultPath ? AccountStorageScope.ActivePlayerId : string.Empty);
            DeviceId = !string.IsNullOrWhiteSpace(deviceId)
                ? deviceId.Trim()
                : AccountStorageScope.GetOrCreateDeviceId();
            _storagePath = _usesDefaultPath
                ? AccountStorageScope.GetAccountFilePath(DefaultFileName, OwnerPlayerId)
                : storagePath;
            _state = Load();
        }

        public int GetCastCount(RuneGlyph glyph) => _state.GetCastCount(RuneGlyphs.Id(glyph));
        public int GetMasteryLevel(RuneGlyph glyph) => PlayerProgressionState.ComputeMasteryLevel(GetCastCount(glyph));
        public bool IsAchievementUnlocked(string id) => _state.HasAchievement(id);

        public List<string> RecordRuneCast(RuneGlyph glyph)
        {
            _state.IncrementDeviceRuneCast(DeviceId, glyph);
            return CommitAndEvaluate();
        }

        public List<string> RecordRoomCleared()
        {
            _state.IncrementDeviceRoomsCleared(DeviceId);
            return CommitAndEvaluate();
        }

        public List<string> RecordBossDefeated()
        {
            _state.IncrementDeviceBossesDefeated(DeviceId);
            return CommitAndEvaluate();
        }

        public List<string> RecordDailyRunCompleted()
        {
            _state.IncrementDeviceDailyRunsCompleted(DeviceId);
            return CommitAndEvaluate();
        }

        public List<string> MergeFrom(PlayerProgressionState remoteState)
        {
            _state = PlayerProgressionState.MergeMonotonic(_state, remoteState);
            return CommitAndEvaluate();
        }

        public void SetProgressionVersion(int version)
        {
            _state.progressionVersion = Math.Max(0, version);
            _state.updatedAtUtc = DateTime.UtcNow.ToString("O");
            Save();
        }

        private List<string> CommitAndEvaluate()
        {
            _state.updatedAtUtc = DateTime.UtcNow.ToString("O");
            List<string> unlocked = AchievementCatalog.EvaluateUnlocks(_state);
            Save();
            for (int i = 0; i < unlocked.Count; i++)
            {
                AchievementUnlocked?.Invoke(unlocked[i]);
            }
            return unlocked;
        }

        private PlayerProgressionState Load()
        {
            if (_usesDefaultPath && AccountStorageScope.IsLocalAdmin)
            {
                return new PlayerProgressionState();
            }

            if (!File.Exists(_storagePath))
            {
                return new PlayerProgressionState { ownerPlayerId = OwnerPlayerId };
            }

            try
            {
                var info = new FileInfo(_storagePath);
                if (info.Length > MaxFileBytes)
                {
                    Debug.LogWarning("[RuneMasteryTracker] Progression file exceeded byte limit; resetting.");
                    return new PlayerProgressionState { ownerPlayerId = OwnerPlayerId };
                }

                string json = File.ReadAllText(_storagePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new PlayerProgressionState { ownerPlayerId = OwnerPlayerId };
                }

                PlayerProgressionState parsed = JsonUtility.FromJson<PlayerProgressionState>(json);
                if (parsed == null)
                {
                    return new PlayerProgressionState { ownerPlayerId = OwnerPlayerId };
                }

                if (parsed.runeMastery == null)
                {
                    parsed.runeMastery = new List<RuneMasteryRecord>();
                }
                if (parsed.deviceCounters == null)
                {
                    parsed.deviceCounters = new List<DeviceProgressionCounter>();
                }
                if (parsed.unlockedAchievementIds == null)
                {
                    parsed.unlockedAchievementIds = new List<string>();
                }
                if (parsed.ownerPlayerId == null)
                {
                    parsed.ownerPlayerId = string.Empty;
                }
                parsed.roomsCleared = Math.Max(0, parsed.roomsCleared);
                parsed.bossesDefeated = Math.Max(0, parsed.bossesDefeated);
                parsed.dailyRunsCompleted = Math.Max(0, parsed.dailyRunsCompleted);
                parsed.progressionVersion = Math.Max(0, parsed.progressionVersion);
                return parsed;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuneMasteryTracker] Failed to load progression ({ex.GetType().Name}); starting fresh.");
                return new PlayerProgressionState { ownerPlayerId = OwnerPlayerId };
            }
        }

        private void Save()
        {
            if (_usesDefaultPath && AccountStorageScope.IsLocalAdmin)
            {
                return;
            }

            if (string.IsNullOrEmpty(_state.ownerPlayerId) && !string.IsNullOrEmpty(OwnerPlayerId))
            {
                _state.ownerPlayerId = OwnerPlayerId;
            }

            string dir = Path.GetDirectoryName(_storagePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonUtility.ToJson(_state);
            byte[] bytes = Encoding.UTF8.GetBytes(json);
            if (bytes.Length > MaxFileBytes)
            {
                Debug.LogWarning("[RuneMasteryTracker] Serialized progression exceeded max file bytes; skipping save.");
                return;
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
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuneMasteryTracker] Failed to persist progression atomically ({ex.GetType().Name}).");
                try
                {
                    if (File.Exists(tmpPath))
                    {
                        File.Delete(tmpPath);
                    }
                }
                catch (Exception)
                {
                    // Best-effort cleanup.
                }
            }
        }
    }
}
