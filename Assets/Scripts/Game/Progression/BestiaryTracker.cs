using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Enemies;
using LightSouls.Common;
using LightSouls.Common.Localization;
using UnityEngine;

namespace LightSouls.Game.Progression
{
    public enum BestiaryUnlockTier
    {
        Undiscovered = 0,
        Encountered = 1,
        TacticsUnlocked = 2,
        Mastered = 3
    }

    public sealed class BestiaryEntryDefinition
    {
        public string Id { get; }
        public bool IsBoss { get; }
        public int[] TierThresholds { get; }
        public string NameKey { get; }
        public string WeaknessKey { get; }
        public string DodgeKey { get; }
        public string LoreKey { get; }
        public string FallbackName { get; }
        public string FallbackWeakness { get; }
        public string FallbackDodge { get; }
        public string FallbackLore { get; }

        public BestiaryEntryDefinition(
            string id,
            bool isBoss,
            int[] tierThresholds,
            string fallbackName,
            string fallbackWeakness,
            string fallbackDodge,
            string fallbackLore)
        {
            Id = id;
            IsBoss = isBoss;
            TierThresholds = tierThresholds;
            NameKey = id + ".name";
            WeaknessKey = id + ".weakness";
            DodgeKey = id + ".dodge";
            LoreKey = id + ".lore";
            FallbackName = fallbackName;
            FallbackWeakness = fallbackWeakness;
            FallbackDodge = fallbackDodge;
            FallbackLore = fallbackLore;
        }

        public string GetLocalizedName() => LocalizationService.Get(NameKey, FallbackName);
        public string GetLocalizedWeakness() => LocalizationService.Get(WeaknessKey, FallbackWeakness);
        public string GetLocalizedDodge() => LocalizationService.Get(DodgeKey, FallbackDodge);
        public string GetLocalizedLore() => LocalizationService.Get(LoreKey, FallbackLore);

        public BestiaryUnlockTier EvaluateTier(int killCount)
        {
            if (killCount >= TierThresholds[2]) return BestiaryUnlockTier.Mastered;
            if (killCount >= TierThresholds[1]) return BestiaryUnlockTier.TacticsUnlocked;
            if (killCount >= TierThresholds[0]) return BestiaryUnlockTier.Encountered;
            return BestiaryUnlockTier.Undiscovered;
        }
    }

    /// <summary>
    /// Static catalog of all 10 Special Enemies and 5 Guardians (Bosses).
    /// </summary>
    public static class BestiaryCatalog
    {
        private static readonly int[] SpecialThresholds = { 1, 3, 8 };
        private static readonly int[] BossThresholds = { 1, 2, 3 };

        private static readonly BestiaryEntryDefinition[] _all =
        {
            new BestiaryEntryDefinition("enemy.charger", false, SpecialThresholds,
                "Kẻ Húc", "Lôi ấn hoặc đòn làm chậm khi lấy đà.", "Lướt ngang vuông góc khi vệt cảnh báo đỏ khóa hướng.", "Chiến binh mất trí chỉ biết lao thẳng bằng thiết giáp."),
            new BestiaryEntryDefinition("enemy.stone_golem", false, SpecialThresholds,
                "Khôi Lỗi Đá", "Hợp Ấn Chấn Phá hoặc đòn xuyên giáp.", "Giữ khoảng cách trước khi nắm đấm nện xuống đất.", "Bức tượng trấn giữ cổ điện được thắp bằng tàn ấn."),
            new BestiaryEntryDefinition("enemy.ember_mage", false, SpecialThresholds,
                "Pháp Sư Tro", "Băng ấn dập tắt lửa và ngắt thi triển.", "Rời khỏi vòng cháy ngay khi ánh lửa bừng sáng.", "Kẻ gom tàn tro từ lò rèn cổ để thiêu rụi kẻ đột nhập."),
            new BestiaryEntryDefinition("enemy.frost_mage", false, SpecialThresholds,
                "Pháp Sư Băng", "Hỏa ấn phá khiên băng và gây sốc nhiệt.", "Lướt chéo qua luồng tia lạnh trước khi bị đóng băng.", "Học giả của thành đài phủ tuyết vĩnh cửu."),
            new BestiaryEntryDefinition("enemy.storm_archer", false, SpecialThresholds,
                "Cung Thủ Lôi", "Áp sát nhanh hoặc dựng tường đá chắn tia.", "Né sang hai bên khi đường ngắm lôi điện sáng rõ.", "Xạ thủ mù lần theo tiếng bút mực bằng sét."),
            new BestiaryEntryDefinition("enemy.phantom", false, SpecialThresholds,
                "Ảo Ảnh", "Cổ ngữ vòng tròn hoặc xoáy hút diện rộng.", "Quan sát điểm xuất hiện mới ngay sau khi nó biến mất.", "Mảnh ký ức của những người vẽ ấn thất bại."),
            new BestiaryEntryDefinition("enemy.blood_leech", false, SpecialThresholds,
                "Đỉa Huyết", "Hỏa ấn và đòn đẩy lùi giữ khoảng cách.", "Lướt khỏi quỹ đạo vồ để tránh bị hút sinh lực.", "Sinh vật sinh ra từ vũng mực máu nơi hầm ngục."),
            new BestiaryEntryDefinition("enemy.shield_guard", false, SpecialThresholds,
                "Vệ Binh Khiên", "Đánh sau lưng hoặc phá thế bằng sóng chấn.", "Đợi nhát bổ khiên hạ xuống rồi phản công.", "Người lính giữ lời thề đứng canh đến khi hóa tro."),
            new BestiaryEntryDefinition("enemy.light_priest", false, SpecialThresholds,
                "Tư Tế Quang", "Hạ trước bằng đòn tập trung để cắt hồi máu.", "Cắt nhịp cầu nguyện bằng ấn choáng hoặc lao tới.", "Tín đồ cũ biến ánh sáng thành xiềng xích bảo vệ quái."),
            new BestiaryEntryDefinition("enemy.bomb_wisp", false, SpecialThresholds,
                "Tinh Linh Nổ", "Đẩy lùi về phía nhóm quái khác để nổ lan.", "Thoát khỏi bán kính phát sáng trước khi kích nổ.", "Ngọn đèn lồng vỡ vụn chứa đầy hỏa tinh bất ổn."),
            new BestiaryEntryDefinition("boss.varkhan", true, BossThresholds,
                "Varkhan · Chúa Tể Tro Tàn", "Băng ấn và Phá Ấn khi vung đại kiếm tro.", "Dụ cú lao húc vào trụ đấu trường để gây choáng.", "Thủ vệ đầu tiên đã thiêu rụi chính vương miện của mình."),
            new BestiaryEntryDefinition("boss.nhalis", true, BossThresholds,
                "Nhalis · Nữ Vương Băng", "Hỏa ấn kích hoạt sốc nhiệt liên hoàn.", "Luồn giữa các mảnh băng xoáy và tránh tâm bão.", "Bà giữ yên giấc ngủ của thành cổ bằng hàn băng."),
            new BestiaryEntryDefinition("boss.orgrim", true, BossThresholds,
                "Orgrim · Cự Thần Thạch Ấn", "Phá Ấn đúng nhịp và đòn đánh vào điểm yếu nứt.", "Lướt qua vòng sóng chấn động sát chân hắn.", "Cự tượng sống được khắc từ bia đá sáng lập."),
            new BestiaryEntryDefinition("boss.noctyr", true, BossThresholds,
                "Noctyr · Vua Hư Không", "Quang ấn và phản công sau chuỗi dịch chuyển.", "Theo dõi bóng nứt trên sàn báo vị trí giáng đòn.", "Bóng tối khoác áo vương quyền sinh từ vết mực rách."),
            new BestiaryEntryDefinition("boss.aurex", true, BossThresholds,
                "Aurex · Đại Long Lôi Ấn", "Tường chắn tia sét và Phá Ấn ở pha lao.", "Lăn né ngang khỏi vệt lôi dọc và vùng sét rơi.", "Con rồng cuối cùng mang cổ ngữ sấm trên vảy.")
        };

        public static IReadOnlyList<BestiaryEntryDefinition> AllEntries => _all;

        public static string IdFor(SpecialEnemyKind kind)
        {
            switch (kind)
            {
                case SpecialEnemyKind.Charger: return "enemy.charger";
                case SpecialEnemyKind.StoneGolem: return "enemy.stone_golem";
                case SpecialEnemyKind.EmberMage: return "enemy.ember_mage";
                case SpecialEnemyKind.FrostMage: return "enemy.frost_mage";
                case SpecialEnemyKind.StormArcher: return "enemy.storm_archer";
                case SpecialEnemyKind.Phantom: return "enemy.phantom";
                case SpecialEnemyKind.BloodLeech: return "enemy.blood_leech";
                case SpecialEnemyKind.ShieldGuard: return "enemy.shield_guard";
                case SpecialEnemyKind.LightPriest: return "enemy.light_priest";
                case SpecialEnemyKind.BombWisp: return "enemy.bomb_wisp";
                default: return "enemy.charger";
            }
        }

        public static string IdFor(BossKind kind)
        {
            switch (kind)
            {
                case BossKind.Varkhan: return "boss.varkhan";
                case BossKind.Nhalis: return "boss.nhalis";
                case BossKind.Orgrim: return "boss.orgrim";
                case BossKind.Noctyr: return "boss.noctyr";
                case BossKind.Aurex: return "boss.aurex";
                default: return "boss.varkhan";
            }
        }

        public static BestiaryEntryDefinition GetById(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return null;
            }
            for (int i = 0; i < _all.Length; i++)
            {
                if (string.Equals(_all[i].Id, id, StringComparison.Ordinal))
                {
                    return _all[i];
                }
            }
            return null;
        }

        public static BestiaryEntryDefinition GetBySpecialEnemy(SpecialEnemyKind kind) => GetById(IdFor(kind));
        public static BestiaryEntryDefinition GetByBoss(BossKind kind) => GetById(IdFor(kind));
    }

    [Serializable]
    public sealed class BestiaryKillRecord
    {
        public string entryId = string.Empty;
        public int killCount;
    }

    [Serializable]
    public sealed class BestiarySaveState
    {
        public int schemaVersion = 1;
        public string ownerPlayerId = string.Empty;
        public List<BestiaryKillRecord> kills = new List<BestiaryKillRecord>();
        public string updatedAtUtc = string.Empty;
    }

    /// <summary>
    /// Tracks Bestiary kill counts and progressive unlock tiers with bounded atomic JSON persistence
    /// matching RuneMasteryTracker discipline.
    /// </summary>
    public sealed class BestiaryTracker
    {
        public const int MaxFileBytes = 65536;
        private const string DefaultFileName = "bestiary_codex.json";

        private readonly string _storagePath;
        private readonly bool _usesDefaultPath;
        private BestiarySaveState _state;

        public string StoragePath => _storagePath;
        public string OwnerPlayerId { get; }
        public BestiarySaveState State => _state;

        public event Action<string, BestiaryUnlockTier> EntryTierUnlocked;

        public BestiaryTracker(string storagePath = null, string ownerPlayerId = null)
        {
            _usesDefaultPath = string.IsNullOrWhiteSpace(storagePath);
            OwnerPlayerId = !string.IsNullOrWhiteSpace(ownerPlayerId)
                ? ownerPlayerId.Trim()
                : (_usesDefaultPath ? AccountStorageScope.ActivePlayerId : string.Empty);
            _storagePath = _usesDefaultPath
                ? AccountStorageScope.GetAccountFilePath(DefaultFileName, OwnerPlayerId)
                : storagePath;
            _state = Load();
        }

        public int GetKillCount(string entryId)
        {
            if (string.IsNullOrEmpty(entryId))
            {
                return 0;
            }
            for (int i = 0; i < _state.kills.Count; i++)
            {
                if (string.Equals(_state.kills[i].entryId, entryId, StringComparison.Ordinal))
                {
                    return Math.Max(0, _state.kills[i].killCount);
                }
            }
            return 0;
        }

        public BestiaryUnlockTier GetUnlockTier(string entryId)
        {
            BestiaryEntryDefinition def = BestiaryCatalog.GetById(entryId);
            if (def == null)
            {
                return BestiaryUnlockTier.Undiscovered;
            }
            return def.EvaluateTier(GetKillCount(entryId));
        }

        public int GetDiscoveredCount()
        {
            int count = 0;
            IReadOnlyList<BestiaryEntryDefinition> all = BestiaryCatalog.AllEntries;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].EvaluateTier(GetKillCount(all[i].Id)) >= BestiaryUnlockTier.Encountered)
                {
                    count++;
                }
            }
            return count;
        }

        public int GetMasteredCount()
        {
            int count = 0;
            IReadOnlyList<BestiaryEntryDefinition> all = BestiaryCatalog.AllEntries;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].EvaluateTier(GetKillCount(all[i].Id)) >= BestiaryUnlockTier.Mastered)
                {
                    count++;
                }
            }
            return count;
        }

        public BestiaryUnlockTier RecordSpecialEnemyKill(SpecialEnemyKind kind) => RecordKill(BestiaryCatalog.IdFor(kind));
        public BestiaryUnlockTier RecordBossKill(BossKind kind) => RecordKill(BestiaryCatalog.IdFor(kind));

        public BestiaryUnlockTier RecordKill(string entryId)
        {
            BestiaryEntryDefinition def = BestiaryCatalog.GetById(entryId);
            if (def == null)
            {
                return BestiaryUnlockTier.Undiscovered;
            }

            BestiaryKillRecord rec = null;
            for (int i = 0; i < _state.kills.Count; i++)
            {
                if (string.Equals(_state.kills[i].entryId, entryId, StringComparison.Ordinal))
                {
                    rec = _state.kills[i];
                    break;
                }
            }

            int prevKills = rec != null ? Math.Max(0, rec.killCount) : 0;
            BestiaryUnlockTier prevTier = def.EvaluateTier(prevKills);

            int nextKills = prevKills < int.MaxValue ? prevKills + 1 : prevKills;
            if (rec == null)
            {
                rec = new BestiaryKillRecord { entryId = entryId, killCount = nextKills };
                _state.kills.Add(rec);
            }
            else
            {
                rec.killCount = nextKills;
            }

            _state.updatedAtUtc = DateTime.UtcNow.ToString("O");
            Save();

            BestiaryUnlockTier nextTier = def.EvaluateTier(nextKills);
            if (nextTier > prevTier)
            {
                EntryTierUnlocked?.Invoke(entryId, nextTier);
            }
            return nextTier;
        }

        private BestiarySaveState Load()
        {
            if (_usesDefaultPath && AccountStorageScope.IsLocalAdmin)
            {
                return new BestiarySaveState();
            }

            if (!File.Exists(_storagePath))
            {
                return new BestiarySaveState { ownerPlayerId = OwnerPlayerId };
            }

            try
            {
                var info = new FileInfo(_storagePath);
                if (info.Length > MaxFileBytes)
                {
                    Debug.LogWarning("[BestiaryTracker] Bestiary file exceeded byte limit; resetting.");
                    return new BestiarySaveState { ownerPlayerId = OwnerPlayerId };
                }

                string json = File.ReadAllText(_storagePath, Encoding.UTF8);
                if (string.IsNullOrWhiteSpace(json))
                {
                    return new BestiarySaveState { ownerPlayerId = OwnerPlayerId };
                }

                BestiarySaveState parsed = JsonUtility.FromJson<BestiarySaveState>(json);
                if (parsed == null)
                {
                    return new BestiarySaveState { ownerPlayerId = OwnerPlayerId };
                }
                if (parsed.kills == null)
                {
                    parsed.kills = new List<BestiaryKillRecord>();
                }
                if (parsed.ownerPlayerId == null)
                {
                    parsed.ownerPlayerId = string.Empty;
                }

                // Tolerate unknown future IDs without crashing while normalizing counts.
                for (int i = parsed.kills.Count - 1; i >= 0; i--)
                {
                    BestiaryKillRecord rec = parsed.kills[i];
                    if (rec == null || string.IsNullOrWhiteSpace(rec.entryId))
                    {
                        parsed.kills.RemoveAt(i);
                        continue;
                    }
                    rec.killCount = Math.Max(0, rec.killCount);
                }

                if (parsed.schemaVersion <= 0)
                {
                    parsed.schemaVersion = 1;
                }
                return parsed;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[BestiaryTracker] Failed to load bestiary ({ex.GetType().Name}); starting fresh.");
                return new BestiarySaveState { ownerPlayerId = OwnerPlayerId };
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
                Debug.LogWarning("[BestiaryTracker] Serialized bestiary exceeded max file bytes; skipping save.");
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
                Debug.LogWarning($"[BestiaryTracker] Failed to persist bestiary atomically ({ex.GetType().Name}).");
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
