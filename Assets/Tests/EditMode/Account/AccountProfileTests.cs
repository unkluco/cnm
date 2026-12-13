using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using LightSouls.Account;
using LightSouls.Account.Editor;
using LightSouls.Account.UI;
using LightSouls.Common;
using NUnit.Framework;

namespace LightSouls.Account.Tests
{
    public class AccountProfileTests
    {
        private sealed class InMemoryLedgerStorage : ILedgerStorage
        {
            private readonly Dictionary<string, string> store = new Dictionary<string, string>();

            public string Load(string key) => store.TryGetValue(key, out string val) ? val : string.Empty;
            public void Save(string key, string value) => store[key] = value;
            public void Delete(string key) => store.Remove(key);
        }

        [SetUp]
        public void SetUp()
        {
            RunState.Reset();
            AccountSession.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            RunState.Reset();
            AccountSession.Clear();
        }

        [Test]
        public void RunState_EndRun_FiresOncePerRun_AndIgnoresWhenNoDungeonEntered()
        {
            int fireCount = 0;
            RunSummary lastSummary = default;

            void Handler(RunSummary summary)
            {
                fireCount++;
                lastSummary = summary;
            }

            RunState.RunEnded += Handler;
            try
            {
                // Chưa vào ngục nào (MainMenu -> Lobby -> MainMenu hoặc AR) -> không phát
                RunState.EndRun(RunEndReason.Abandoned);
                Assert.AreEqual(0, fireCount);

                // Vào ngục, dọn phòng, hạ boss rồi thua -> phát đúng 1 lần
                RunState.RecordDungeonEntry();
                RunState.RecordCombatClear();
                RunState.RecordCombatClear();
                RunState.RecordBossDefeat();

                RunState.EndRun(RunEndReason.Defeat);
                Assert.AreEqual(1, fireCount);
                Assert.AreEqual(1, lastSummary.DungeonsEntered);
                Assert.AreEqual(2, lastSummary.CombatRoomsCleared);
                Assert.AreEqual(1, lastSummary.BossesDefeated);
                Assert.AreEqual(RunEndReason.Defeat, lastSummary.Reason);

                // Gọi EndRun lần hai (ví dụ thua xong bấm Về menu chính) -> bỏ qua
                RunState.EndRun(RunEndReason.Abandoned);
                Assert.AreEqual(1, fireCount);

                // Reset mở lại cho lượt sau và đưa BossesDefeated về 0
                RunState.Reset();
                Assert.AreEqual(0, RunState.BossesDefeated);
                RunState.RecordDungeonEntry();
                RunState.EndRun(RunEndReason.Abandoned);
                Assert.AreEqual(2, fireCount);
                Assert.AreEqual(RunEndReason.Abandoned, lastSummary.Reason);
                Assert.AreEqual(0, lastSummary.BossesDefeated);
            }
            finally
            {
                RunState.RunEnded -= Handler;
            }
        }

        [Test]
        public void RunStatsLedger_AccumulatesMultiplePendingRuns_WithoutDoubleCountingOnResend()
        {
            var storage = new InMemoryLedgerStorage();
            var ledger = new RunStatsLedger(storage);
            ledger.BindPlayer("player-aaaa");
            ledger.SetBaseline(new PlayerStatsSnapshot(2, 4, 10, 1));

            // Lượt 1 kết thúc khi mất mạng
            var target1 = ledger.RecordRunEnded(new RunSummary(2, 5, 1, RunEndReason.Defeat));
            Assert.AreEqual(new PlayerStatsSnapshot(3, 6, 15, 2), target1);
            Assert.IsTrue(ledger.HasPending);

            // Lượt 2 kết thúc khi vẫn chưa gửi được lượt 1 -> cộng dồn trên tổng đang chờ
            var target2 = ledger.RecordRunEnded(new RunSummary(1, 3, 0, RunEndReason.Abandoned));
            Assert.AreEqual(new PlayerStatsSnapshot(4, 7, 18, 2), target2);

            // Giả lập tắt game mở lại & đăng nhập lại cùng playerId -> vẫn giữ đúng tổng mục tiêu chờ gửi
            var ledgerAfterRestart = new RunStatsLedger(storage);
            ledgerAfterRestart.BindPlayer("player-aaaa");
            ledgerAfterRestart.SetBaseline(new PlayerStatsSnapshot(2, 4, 10, 1));
            Assert.IsTrue(ledgerAfterRestart.HasPending);
            Assert.AreEqual(new PlayerStatsSnapshot(4, 7, 18, 2), ledgerAfterRestart.PendingTarget);

            // Gửi thành công -> xóa phần chờ và cập nhật baseline
            ledgerAfterRestart.MarkSyncSucceeded(new PlayerStatsSnapshot(4, 7, 18, 2));
            Assert.IsFalse(ledgerAfterRestart.HasPending);
            Assert.AreEqual(new PlayerStatsSnapshot(4, 7, 18, 2), ledgerAfterRestart.Baseline);
        }

        [Test]
        public void RunStatsLedger_IsolatesPendingStatsByPlayerId()
        {
            var storage = new InMemoryLedgerStorage();
            var ledger = new RunStatsLedger(storage);

            ledger.BindPlayer("player-1111");
            ledger.SetBaseline(new PlayerStatsSnapshot(1, 1, 2, 0));
            ledger.RecordRunEnded(new RunSummary(1, 3, 1, RunEndReason.Defeat));
            Assert.IsTrue(ledger.HasPending);

            // Đổi sang tài khoản B -> không dính phần chờ của A
            ledger.BindPlayer("player-2222");
            Assert.IsFalse(ledger.HasPending);
            Assert.AreEqual(default(PlayerStatsSnapshot), ledger.PendingTarget);

            // Quay lại tài khoản A -> vẫn còn phần chờ của A
            ledger.BindPlayer("player-1111");
            Assert.IsTrue(ledger.HasPending);
            Assert.AreEqual(new PlayerStatsSnapshot(2, 2, 5, 1), ledger.PendingTarget);
        }

        [Test]
        public void AccountSession_TreatsExpiredTokenAsLoggedOut()
        {
            AccountSession.SetSessionForTesting(
                "player-1234",
                "khai",
                "Khải",
                "tok",
                DateTime.UtcNow.AddSeconds(-5));

            Assert.IsTrue(AccountSession.IsTokenExpired);
            Assert.IsFalse(AccountSession.IsLoggedIn);

            AccountSession.SetSessionForTesting(
                "player-1234",
                "khai",
                "Khải",
                "tok",
                DateTime.UtcNow.AddMinutes(10));

            Assert.IsFalse(AccountSession.IsTokenExpired);
            Assert.IsTrue(AccountSession.IsLoggedIn);
        }

        [Test]
        public void AccountValidator_ChecksRegistrationRules()
        {
            Assert.IsNull(AccountValidator.ValidateRegistration("khai_01", "StrongPass123", "StrongPass123", "Khải"));
            Assert.IsNotNull(AccountValidator.ValidateRegistration("ab", "StrongPass123", "StrongPass123", "Khải"));
            Assert.IsNotNull(AccountValidator.ValidateRegistration("khai 01", "StrongPass123", "StrongPass123", "Khải"));
            Assert.IsNotNull(AccountValidator.ValidateRegistration("khai_01", "short", "short", "Khải"));
            Assert.IsNotNull(AccountValidator.ValidateRegistration("khai_01", "StrongPass123", "Mismatch123", "Khải"));
            Assert.IsNotNull(AccountValidator.ValidateRegistration("khai_01", "StrongPass123", "StrongPass123", "   "));
        }

        [Test]
        public void CaddyPinnedCertificateHandler_RejectsEmptyOrUntrustedCerts()
        {
            var handler = new CaddyPinnedCertificateHandler(
                "0000000000000000000000000000000000000000000000000000000000000000",
                string.Empty);
            try
            {
                Assert.IsFalse(handler.ValidateForTesting(null));
                Assert.IsFalse(handler.ValidateForTesting(Array.Empty<byte>()));
                Assert.IsFalse(handler.ValidateForTesting(new byte[] { 1, 2, 3, 4 }));

                string rootPath = Path.GetFullPath("Tools/PlayerProfileApi/caddy-local-root.crt");
                if (File.Exists(rootPath))
                {
                    using var rootCert = new X509Certificate2(rootPath);
                    // Sai vân tay ghim -> phải từ chối
                    Assert.IsFalse(handler.ValidateForTesting(rootCert.RawData));
                }
            }
            finally
            {
                handler.Dispose();
            }
        }

        [Test]
        public void RunState_SaveRequested_And_RestoreSavedRun_PreservesCoinsItemsAndMaterials()
        {
            RunState.AddCoins(250);
            RunState.SaveInventory(new[]
            {
                new ItemSlotRecord("hotbar/0", "weapon.iron_sword", 1),
                new ItemSlotRecord("equip/armor", "armor.leather_vest", 1),
                new ItemSlotRecord("material/material.iron_shard", "material.iron_shard", 5)
            });

            RunSaveSnapshot captured = default;
            int saveCalls = 0;
            void OnSave(RunSaveSnapshot snap)
            {
                saveCalls++;
                captured = snap;
            }

            RunState.SaveRequested += OnSave;
            try
            {
                RunState.RequestCloudSave();
                Assert.AreEqual(1, saveCalls);
                Assert.AreEqual(250, captured.Coins);
                Assert.IsTrue(captured.HasInventorySnapshot);
                Assert.AreEqual(3, captured.InventorySlots.Count);

                // Reset lượt rồi khôi phục lại từ snapshot
                RunState.Reset();
                Assert.AreEqual(0, RunState.Coins);
                Assert.IsFalse(RunState.HasInventorySnapshot);

                RunState.RestoreSavedRun(captured.Coins, captured.InventorySlots);
                Assert.AreEqual(250, RunState.Coins);
                Assert.IsTrue(RunState.HasInventorySnapshot);
                Assert.AreEqual(3, RunState.InventorySlots.Count);
                Assert.AreEqual("material.iron_shard", RunState.InventorySlots[2].ItemId);
                Assert.AreEqual(5, RunState.InventorySlots[2].Count);
            }
            finally
            {
                RunState.SaveRequested -= OnSave;
            }
        }

        [Test]
        public void RunState_LifecycleFlags_SuppressAutosaveDuringResetAndRestore()
        {
            bool sawInventoryChange = false;
            bool transitionFlagDuringChange = false;

            void OnInv()
            {
                sawInventoryChange = true;
                transitionFlagDuringChange = RunState.IsApplyingRunLifecycleTransition;
            }

            RunState.InventoryChanged += OnInv;
            try
            {
                RunState.SaveInventory(new[] { new ItemSlotRecord("hotbar/0", "weapon.iron_sword", 1) });
                Assert.IsTrue(sawInventoryChange);
                Assert.IsFalse(transitionFlagDuringChange);

                sawInventoryChange = false;
                RunState.RestoreSavedRun(99, new[] { new ItemSlotRecord("material/material.wood", "material.wood", 4) });
                Assert.IsTrue(sawInventoryChange);
                Assert.IsTrue(transitionFlagDuringChange);
                Assert.IsFalse(RunState.IsApplyingRunLifecycleTransition);
            }
            finally
            {
                RunState.InventoryChanged -= OnInv;
            }
        }

        [Test]
        public void IOSInfoPlistPostprocessor_AddsCameraUsageWithoutWeakeningAts()
        {
            string tempPlist = Path.Combine(Path.GetTempPath(), $"Info_{Guid.NewGuid():N}.plist");
            File.WriteAllText(tempPlist,
                "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
                "<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n" +
                "<plist version=\"1.0\"><dict><key>CFBundleName</key><string>Light Souls</string></dict></plist>");

            try
            {
                IOSInfoPlistPostprocessor.PatchInfoPlist(tempPlist, "Camera AR Test");
                string updated = File.ReadAllText(tempPlist);
                StringAssert.Contains("NSCameraUsageDescription", updated);
                StringAssert.Contains("Camera AR Test", updated);
                StringAssert.Contains("ITSAppUsesNonExemptEncryption", updated);
                StringAssert.DoesNotContain("NSAllowsArbitraryLoads", updated);
                StringAssert.DoesNotContain("[]>", updated);
            }
            finally
            {
                if (File.Exists(tempPlist)) File.Delete(tempPlist);
            }
        }
    }
}
