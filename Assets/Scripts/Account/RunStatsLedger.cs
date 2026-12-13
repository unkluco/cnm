using System;
using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Account
{
    /// <summary>Ảnh chụp 4 chỉ số thống kê tích lũy.</summary>
    [Serializable]
    public struct PlayerStatsSnapshot : IEquatable<PlayerStatsSnapshot>
    {
        public int runsCompleted;
        public int dungeonsEntered;
        public int combatRoomsCleared;
        public int bossesDefeated;

        public PlayerStatsSnapshot(int runsCompleted, int dungeonsEntered, int combatRoomsCleared, int bossesDefeated)
        {
            this.runsCompleted = Math.Max(0, runsCompleted);
            this.dungeonsEntered = Math.Max(0, dungeonsEntered);
            this.combatRoomsCleared = Math.Max(0, combatRoomsCleared);
            this.bossesDefeated = Math.Max(0, bossesDefeated);
        }

        public UpdateStatsRequestDto ToRequestDto()
        {
            return new UpdateStatsRequestDto
            {
                runsCompleted = runsCompleted,
                dungeonsEntered = dungeonsEntered,
                combatRoomsCleared = combatRoomsCleared,
                bossesDefeated = bossesDefeated
            };
        }

        public static PlayerStatsSnapshot FromDto(PlayerStatsDto dto)
        {
            if (dto == null)
            {
                return default;
            }

            return new PlayerStatsSnapshot(
                dto.runsCompleted,
                dto.dungeonsEntered,
                dto.combatRoomsCleared,
                dto.bossesDefeated);
        }

        public bool Equals(PlayerStatsSnapshot other)
        {
            return runsCompleted == other.runsCompleted &&
                   dungeonsEntered == other.dungeonsEntered &&
                   combatRoomsCleared == other.combatRoomsCleared &&
                   bossesDefeated == other.bossesDefeated;
        }

        public override bool Equals(object obj) => obj is PlayerStatsSnapshot other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = runsCompleted;
                hash = (hash * 397) ^ dungeonsEntered;
                hash = (hash * 397) ^ combatRoomsCleared;
                hash = (hash * 397) ^ bossesDefeated;
                return hash;
            }
        }
    }

    /// <summary>Kho lưu trữ phần thống kê chờ gửi (tách riêng để test EditMode không đụng PlayerPrefs thật).</summary>
    public interface ILedgerStorage
    {
        string Load(string key);
        void Save(string key, string value);
        void Delete(string key);
    }

    public sealed class PlayerPrefsLedgerStorage : ILedgerStorage
    {
        public string Load(string key) => PlayerPrefs.GetString(key, string.Empty);

        public void Save(string key, string value)
        {
            PlayerPrefs.SetString(key, value);
            PlayerPrefs.Save();
        }

        public void Delete(string key)
        {
            if (PlayerPrefs.HasKey(key))
            {
                PlayerPrefs.DeleteKey(key);
                PlayerPrefs.Save();
            }
        }
    }

    /// <summary>
    /// Sổ cái tính tổng mục tiêu tích lũy của người chơi (baseline + các lượt chờ gửi).
    /// Lưu phần chờ theo từng playerId để mất mạng hoặc tắt game không mất hoặc cộng đôi.
    /// </summary>
    public sealed class RunStatsLedger
    {
        private const string PrefKeyPrefix = "LightSouls.Account.PendingStats.";

        private readonly ILedgerStorage storage;

        public string PlayerId { get; private set; } = string.Empty;
        public PlayerStatsSnapshot Baseline { get; private set; }
        public PlayerStatsSnapshot PendingTarget { get; private set; }
        public bool HasPending { get; private set; }

        public RunStatsLedger(ILedgerStorage storage = null)
        {
            this.storage = storage ?? new PlayerPrefsLedgerStorage();
        }

        public void BindPlayer(string playerId)
        {
            PlayerId = playerId ?? string.Empty;
            Baseline = default;
            PendingTarget = default;
            HasPending = false;

            if (string.IsNullOrEmpty(PlayerId))
            {
                return;
            }

            string raw = storage.Load(GetStorageKey(PlayerId));
            if (string.IsNullOrEmpty(raw))
            {
                return;
            }

            try
            {
                var loaded = JsonUtility.FromJson<PlayerStatsSnapshot>(raw);
                PendingTarget = loaded;
                HasPending = true;
            }
            catch
            {
                storage.Delete(GetStorageKey(PlayerId));
            }
        }

        public void SetBaseline(PlayerStatsSnapshot baseline)
        {
            Baseline = baseline;
            // Nếu tổng chờ đang nhỏ hơn baseline mới từ cloud, nâng lên bằng baseline để tránh tụt số.
            if (HasPending)
            {
                PendingTarget = new PlayerStatsSnapshot(
                    Math.Max(PendingTarget.runsCompleted, baseline.runsCompleted),
                    Math.Max(PendingTarget.dungeonsEntered, baseline.dungeonsEntered),
                    Math.Max(PendingTarget.combatRoomsCleared, baseline.combatRoomsCleared),
                    Math.Max(PendingTarget.bossesDefeated, baseline.bossesDefeated));
                PersistPending();
            }
        }

        public PlayerStatsSnapshot RecordRunEnded(RunSummary summary)
        {
            PlayerStatsSnapshot baseStats = HasPending ? PendingTarget : Baseline;
            PendingTarget = new PlayerStatsSnapshot(
                baseStats.runsCompleted + 1,
                baseStats.dungeonsEntered + Math.Max(0, summary.DungeonsEntered),
                baseStats.combatRoomsCleared + Math.Max(0, summary.CombatRoomsCleared),
                baseStats.bossesDefeated + Math.Max(0, summary.BossesDefeated));
            HasPending = true;
            PersistPending();
            return PendingTarget;
        }

        public void MarkSyncSucceeded(PlayerStatsSnapshot syncedProfileStats)
        {
            Baseline = syncedProfileStats;
            HasPending = false;
            PendingTarget = default;

            if (!string.IsNullOrEmpty(PlayerId))
            {
                storage.Delete(GetStorageKey(PlayerId));
            }
        }

        public void ClearSession()
        {
            PlayerId = string.Empty;
            Baseline = default;
            PendingTarget = default;
            HasPending = false;
        }

        private void PersistPending()
        {
            if (string.IsNullOrEmpty(PlayerId))
            {
                return;
            }

            storage.Save(GetStorageKey(PlayerId), JsonUtility.ToJson(PendingTarget));
        }

        private static string GetStorageKey(string playerId) => PrefKeyPrefix + playerId;
    }
}
