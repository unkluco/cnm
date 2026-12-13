using System;
using System.Collections.Generic;
using UnityEngine;

namespace LightSouls.Common
{
    /// <summary>
    /// Một ô trong túi đồ, ở dạng lưu được qua Scene: chỉ có chuỗi và số, không có tham chiếu asset.
    /// SlotKey do túi đồ tự đặt và tự đọc (ví dụ "hotbar/0", "backpack/12", "equip/armor"); hệ thống khác không đọc nó.
    /// </summary>
    [Serializable]
    public struct ItemSlotRecord
    {
        public string SlotKey;
        public string ItemId;
        public int Count;

        public ItemSlotRecord(string slotKey, string itemId, int count)
        {
            SlotKey = slotKey;
            ItemId = itemId;
            Count = count;
        }
    }

    /// <summary>Lý do kết thúc một lượt chơi.</summary>
    public enum RunEndReason
    {
        Defeat = 0,
        Abandoned = 1
    }

    /// <summary>Ảnh chụp thống kê của một lượt chơi tại thời điểm kết thúc.</summary>
    public readonly struct RunSummary
    {
        public readonly int DungeonsEntered;
        public readonly int CombatRoomsCleared;
        public readonly int BossesDefeated;
        public readonly RunEndReason Reason;

        public RunSummary(int dungeonsEntered, int combatRoomsCleared, int bossesDefeated, RunEndReason reason)
        {
            DungeonsEntered = dungeonsEntered;
            CombatRoomsCleared = combatRoomsCleared;
            BossesDefeated = bossesDefeated;
            Reason = reason;
        }
    }

    /// <summary>Ảnh chụp xu, vật phẩm và nguyên liệu của người chơi để lưu lên SQLite.</summary>
    public readonly struct RunSaveSnapshot
    {
        public readonly int Coins;
        public readonly IReadOnlyList<ItemSlotRecord> InventorySlots;
        public readonly bool HasInventorySnapshot;

        public RunSaveSnapshot(int coins, IReadOnlyList<ItemSlotRecord> inventorySlots, bool hasInventorySnapshot)
        {
            Coins = coins;
            InventorySlots = inventorySlots;
            HasInventorySnapshot = hasInventorySnapshot;
        }
    }

    /// <summary>
    /// Dữ liệu của một lượt chơi, giữ nguyên khi chuyển Scene (sảnh → ngục → sảnh).
    /// Chỉ sống trong bộ nhớ: tắt game là mất. Lưu xuống máy sẽ làm ở đợt sau.
    ///
    /// Ai ghi, ai đọc:
    ///   - Xu: sảnh trừ khi mua đồ, Scene Game cộng khi dọn phòng (GameBootstrap). Ai cũng đọc được.
    ///   - Túi đồ: túi đồ của người chơi ghi vào đây mỗi khi thay đổi và đọc lại khi được sinh ra trong Scene mới.
    ///   - Ngục đã chọn: sảnh ghi, bộ sinh màn trong Scene Game đọc. Chuỗi rỗng nghĩa là dùng ngục mặc định.
    /// </summary>
    public static class RunState
    {
        private static readonly List<ItemSlotRecord> inventorySlots = new List<ItemSlotRecord>();
        private static readonly List<int> bossRotation = new List<int>();
        private static int lastBossIndex = -1, bossRosterSize;
        private static readonly Dictionary<string, float> combatCooldowns = new Dictionary<string, float>();
        private static bool runEndedForCurrentRun;

        public static int DungeonsEntered { get; private set; }
        public static int CombatRoomsCleared { get; private set; }
        public static int BossesDefeated { get; private set; }
        private static float nextDungeonHealth=1f;
        public static void CarryHealthToNextDungeon(float fraction)=>nextDungeonHealth=Mathf.Clamp(fraction,.05f,1f);
        public static float ConsumeDungeonHealth(){float value=nextDungeonHealth;nextDungeonHealth=1f;return value;}
        public static void RecordDungeonEntry() => DungeonsEntered++;
        public static void RecordCombatClear() => CombatRoomsCleared++;
        public static void RecordBossDefeat() => BossesDefeated++;

        /// <summary>Phát đúng một lần mỗi lượt khi lượt chơi kết thúc và đã vào ít nhất một ngục.</summary>
        public static event Action<RunSummary> RunEnded;

        /// <summary>Phát khi người chơi quay về Menu chính hoặc kết thúc/qua màn để lưu xu, đồ và nguyên liệu.</summary>
        public static event Action<RunSaveSnapshot> SaveRequested;

        /// <summary>Phát ngay sau Reset() khi bắt đầu lượt chơi mới (StartNewRun) để nạp lại đồ/xu đã lưu.</summary>
        public static event Action NewRunStarted;

        /// <summary>Phát mỗi khi túi đồ thay đổi qua SaveInventory.</summary>
        public static event Action InventoryChanged;

        /// <summary>True trong lúc Reset() hoặc RestoreSavedRun() để auto-save không ghi đè nhầm dữ liệu đang nạp.</summary>
        public static bool IsApplyingRunLifecycleTransition { get; private set; }

        /// <summary>
        /// Kết thúc lượt chơi hiện tại và phát RunEnded với ảnh chụp số liệu tại thời điểm gọi.
        /// Bỏ qua nếu chưa vào ngục nào (DungeonsEntered == 0) hoặc đã kết thúc lượt này rồi.
        /// </summary>
        public static void EndRun(RunEndReason reason)
        {
            if (runEndedForCurrentRun || DungeonsEntered <= 0)
            {
                return;
            }

            runEndedForCurrentRun = true;
            var summary = new RunSummary(DungeonsEntered, CombatRoomsCleared, BossesDefeated, reason);
            RunEnded?.Invoke(summary);
        }

        /// <summary>Chụp xu, túi đồ và nguyên liệu hiện có rồi phát SaveRequested.</summary>
        public static void RequestCloudSave()
        {
            var slotsCopy = new List<ItemSlotRecord>(inventorySlots);
            SaveRequested?.Invoke(new RunSaveSnapshot(Coins, slotsCopy, HasInventorySnapshot));
        }

        /// <summary>Thông báo vừa Reset để bắt đầu lượt mới từ MainMenu/Chơi lại.</summary>
        public static void NotifyNewRunStarting()
        {
            NewRunStarted?.Invoke();
        }

        /// <summary>Nạp lại xu, món đồ và nguyên liệu từ bản lưu SQLite của tài khoản.</summary>
        public static void RestoreSavedRun(int coins, IEnumerable<ItemSlotRecord> slots)
        {
            IsApplyingRunLifecycleTransition = true;
            try
            {
                Coins = Mathf.Max(0, coins);
                CoinsChanged?.Invoke(Coins);
                SaveInventory(slots);
            }
            finally
            {
                IsApplyingRunLifecycleTransition = false;
            }
        }
        public static void ClearCooldowns() => combatCooldowns.Clear();
        public static float CooldownRemaining(string key) => AdminSandboxState.NoCooldown
            ? 0f
            : (!string.IsNullOrEmpty(key) && combatCooldowns.TryGetValue(key, out float until)
                ? Mathf.Max(0f, until - Time.time) : 0f);
        public static void StartCooldown(string key, float duration)
        {
            if (AdminSandboxState.NoCooldown) return;
            if (!string.IsNullOrEmpty(key) && duration > 0f) combatCooldowns[key] = Time.time + duration;
        }

        /// <summary>Shuffle bag: meet each boss before a repeat, even when travelling to another dungeon.</summary>
        public static int TakeNextBossIndex(int rosterSize)
        {
            if(rosterSize<=0)return -1;
            if(bossRosterSize!=rosterSize){bossRosterSize=rosterSize;bossRotation.Clear();lastBossIndex=-1;}
            if(bossRotation.Count==0)
            {
                for(int i=0;i<rosterSize;i++)bossRotation.Add(i);
                for(int i=bossRotation.Count-1;i>0;i--)
                {int j=UnityEngine.Random.Range(0,i+1);(bossRotation[i],bossRotation[j])=(bossRotation[j],bossRotation[i]);}
                int last=bossRotation.Count-1;
                if(last>0 && bossRotation[last]==lastBossIndex)(bossRotation[0],bossRotation[last])=(bossRotation[last],bossRotation[0]);
            }
            int index=bossRotation.Count-1;lastBossIndex=bossRotation[index];bossRotation.RemoveAt(index);return lastBossIndex;
        }

        public static int Coins { get; private set; }

        /// <summary>Mã ngục người chơi chọn ở sảnh. Rỗng khi vào thẳng Scene Game (ví dụ lúc thử trong Editor).</summary>
        public static string SelectedDungeonId { get; set; } = string.Empty;

        public static bool DungeonGenerationFailed { get; set; }

        /// <summary>Chỉ được đặt sau khi người chơi bước vào cổng bí ẩn; Scene đích hiện thông báo một lần.</summary>
        public static string PendingPortalArrivalMessage { get; private set; } = string.Empty;

        public static void SetPortalArrivalMessage(string message)
        {
            PendingPortalArrivalMessage = message ?? string.Empty;
        }

        public static string ConsumePortalArrivalMessage()
        {
            string message = PendingPortalArrivalMessage;
            PendingPortalArrivalMessage = string.Empty;
            return message;
        }

        /// <summary>Phát số xu mới mỗi khi số xu thay đổi.</summary>
        public static event Action<int> CoinsChanged;

        /// <summary>Ảnh chụp túi đồ gần nhất do túi đồ của người chơi ghi lại.</summary>
        public static IReadOnlyList<ItemSlotRecord> InventorySlots => inventorySlots;

        /// <summary>True even when the saved inventory contains no items.</summary>
        public static bool HasInventorySnapshot { get; private set; }

        public static void AddCoins(int amount)
        {
            if (amount <= 0)
            {
                return;
            }

            Coins += amount;
            CoinsChanged?.Invoke(Coins);
        }

        /// <summary>Trừ đúng amount xu, hoặc không trừ gì và trả về false khi không đủ.</summary>
        public static bool TrySpendCoins(int amount)
        {
            if (amount < 0 || amount > Coins)
            {
                return false;
            }

            if (amount > 0)
            {
                Coins -= amount;
                CoinsChanged?.Invoke(Coins);
            }

            return true;
        }

        /// <summary>Thay toàn bộ ảnh chụp túi đồ. Chỉ túi đồ của người chơi gọi hàm này.</summary>
        public static void SaveInventory(IEnumerable<ItemSlotRecord> slots)
        {
            inventorySlots.Clear();
            if (slots != null)
            {
                inventorySlots.AddRange(slots);
            }
            HasInventorySnapshot = true;
            InventoryChanged?.Invoke();
        }

        /// <summary>Bắt đầu lượt chơi mới: xóa xu, túi đồ và ngục đã chọn.</summary>
        public static void Reset()
        {
            IsApplyingRunLifecycleTransition = true;
            try
            {
                inventorySlots.Clear();
                bossRotation.Clear();lastBossIndex=-1;bossRosterSize=0;
                combatCooldowns.Clear(); DungeonsEntered=0; CombatRoomsCleared=0; BossesDefeated=0;
                runEndedForCurrentRun = false;
                nextDungeonHealth=1f;
                HasInventorySnapshot = false;
                SelectedDungeonId = string.Empty;
                DungeonGenerationFailed = false;
                PendingPortalArrivalMessage = string.Empty;
                var hadCoins = Coins != 0;
                Coins = 0;
                if (hadCoins)
                {
                    CoinsChanged?.Invoke(Coins);
                }
            }
            finally
            {
                IsApplyingRunLifecycleTransition = false;
            }
        }

        // Xóa dữ liệu cũ mỗi lần vào Play Mode, kể cả khi Editor tắt domain reload.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnPlay()
        {
            CoinsChanged = null;
            InventoryChanged = null;
            RunEnded = null;
            SaveRequested = null;
            NewRunStarted = null;
            Reset();
        }
    }
}
