using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using LightSouls.Account;
using LightSouls.Account.Editor;
using LightSouls.Account.UI;
using LightSouls.Common;
using NUnit.Framework;
using UnityEngine;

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

        private sealed class FakeProfileApi : IProfileApi
        {
            public int TotalCalls;
            public int LoginCalls;

            public Task<ApiResult<RegisterResponseDto>> RegisterAsync(string username, string password, string displayName)
            {
                TotalCalls++;
                return Task.FromResult(ApiResult<RegisterResponseDto>.Fail(400, "UNEXPECTED", "Unexpected"));
            }

            public Task<ApiResult<LoginResponseDto>> LoginAsync(string username, string password)
            {
                TotalCalls++;
                LoginCalls++;
                return Task.FromResult(ApiResult<LoginResponseDto>.Fail(401, "INVALID_CREDENTIALS", "Invalid"));
            }

            public Task<ApiResult<PlayerProfileDto>> GetProfileAsync(string accessToken)
            {
                TotalCalls++;
                return Task.FromResult(ApiResult<PlayerProfileDto>.Fail(401, "UNEXPECTED", "Unexpected"));
            }

            public Task<ApiResult<PlayerProfileDto>> UpdateStatsAsync(string accessToken, UpdateStatsRequestDto stats)
            {
                TotalCalls++;
                return Task.FromResult(ApiResult<PlayerProfileDto>.Fail(401, "UNEXPECTED", "Unexpected"));
            }

            public Task<ApiResult<PlayerSaveDto>> GetSaveAsync(string accessToken)
            {
                TotalCalls++;
                return Task.FromResult(ApiResult<PlayerSaveDto>.Fail(401, "UNEXPECTED", "Unexpected"));
            }

            public Task<ApiResult<PlayerSaveDto>> UpdateSaveAsync(string accessToken, UpdatePlayerSaveRequestDto save)
            {
                TotalCalls++;
                return Task.FromResult(ApiResult<PlayerSaveDto>.Fail(401, "UNEXPECTED", "Unexpected"));
            }

            public Task<ApiResult<DailySubmitResponseDto>> SubmitDailyReplayAsync(string accessToken, string rawReplayJson)
            {
                TotalCalls++;
                return Task.FromResult(ApiResult<DailySubmitResponseDto>.Ok(200, new DailySubmitResponseDto()));
            }

            public Task<ApiResult<DailyLeaderboardResponseDto>> GetDailyLeaderboardAsync(string utcDay = null, int limit = 20)
            {
                TotalCalls++;
                return Task.FromResult(ApiResult<DailyLeaderboardResponseDto>.Ok(200, new DailyLeaderboardResponseDto { utcDay = utcDay ?? string.Empty }));
            }

            public Task<ApiResult<PlayerProgressionDto>> GetProgressionAsync(string accessToken)
            {
                TotalCalls++;
                return Task.FromResult(ApiResult<PlayerProgressionDto>.Ok(200, new PlayerProgressionDto()));
            }

            public Task<ApiResult<PlayerProgressionDto>> UpdateProgressionAsync(string accessToken, UpdatePlayerProgressionRequestDto progression)
            {
                TotalCalls++;
                return Task.FromResult(ApiResult<PlayerProgressionDto>.Ok(200, new PlayerProgressionDto()));
            }

            public Task<ApiResult<TelemetryBatchResponseDto>> PostTelemetryBatchAsync(string accessToken, TelemetryBatchRequestDto batch)
            {
                TotalCalls++;
                return Task.FromResult(ApiResult<TelemetryBatchResponseDto>.Ok(200, new TelemetryBatchResponseDto()));
            }

            public Task<ApiResult<DailyGhostUploadResponseDto>> UploadDailyGhostAsync(string accessToken, int seed, DailyGhostUploadRequestDto request)
            {
                TotalCalls++;
                return Task.FromResult(ApiResult<DailyGhostUploadResponseDto>.Ok(200, new DailyGhostUploadResponseDto { accepted = true, seed = seed }));
            }

            public Task<ApiResult<DailyGhostListResponseDto>> GetDailyGhostsAsync(int seed, int limit = 5)
            {
                TotalCalls++;
                return Task.FromResult(ApiResult<DailyGhostListResponseDto>.Ok(200, new DailyGhostListResponseDto { seed = seed }));
            }

            public Task<ApiResult<GravestoneUploadResponseDto>> UploadGravestoneAsync(string accessToken, string dungeonId, GravestoneUploadRequestDto request)
            {
                TotalCalls++;
                return Task.FromResult(ApiResult<GravestoneUploadResponseDto>.Ok(200, new GravestoneUploadResponseDto { accepted = true }));
            }

            public Task<ApiResult<GravestoneListResponseDto>> GetDungeonGravestonesAsync(string dungeonId, int limit = 3)
            {
                TotalCalls++;
                return Task.FromResult(ApiResult<GravestoneListResponseDto>.Ok(200, new GravestoneListResponseDto { dungeonId = dungeonId ?? string.Empty }));
            }
        }

        [SetUp]
        public void SetUp()
        {
            AdminSandboxState.ResetAll();
            RunState.Reset();
            AccountSession.Clear();
        }

        [TearDown]
        public void TearDown()
        {
            AdminSandboxState.ResetAll();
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

        [Test]
        public async Task LocalAdmin_LoginAndGameplay_AreOfflineAndZeroPersistence()
        {
            const string rememberedKey = "LightSouls.Account.RememberedUsername";
            const string pendingAdminKey = "LightSouls.Account.PendingSave." + AccountSession.LocalAdminPlayerId;
            bool hadRemembered = PlayerPrefs.HasKey(rememberedKey);
            string prevRemembered = PlayerPrefs.GetString(rememberedKey, string.Empty);
            PlayerPrefs.DeleteKey(pendingAdminKey);

            var go = new GameObject("TestAccountService");
            var service = go.AddComponent<AccountService>();
            var api = new FakeProfileApi();
            service.SetDependenciesForTesting(null, api);

            try
            {
                var res = await service.LoginAsync("admin", "admin");
                Assert.IsTrue(res.Success);
                Assert.IsTrue(AccountSession.IsLoggedIn);
                Assert.IsTrue(AccountSession.IsLocalAdmin);
                Assert.IsFalse(AccountSession.IsCloudSyncEnabled);
                Assert.IsTrue(AdminSandboxState.IsAdminActive);
                Assert.AreEqual(0, api.TotalCalls);
                Assert.AreEqual(prevRemembered, PlayerPrefs.GetString(rememberedKey, string.Empty));
                Assert.IsFalse(PlayerPrefs.HasKey(pendingAdminKey));

                AdminSandboxState.SetNoCooldown(true);
                AdminSandboxState.SetGodMode(true);
                AdminSandboxState.SetOneShot(true);
                AdminSandboxState.SetDoubleSpeed(true);
                AdminSandboxState.SetFreezeEnemies(true);

                RunState.AddCoins(99999);
                RunState.SaveInventory(new[] { new ItemSlotRecord("hotbar/0", "weapon.iron_sword", 1) });
                RunState.RecordDungeonEntry();
                RunState.EndRun(RunEndReason.Defeat);
                RunState.RequestCloudSave();
                service.FlushProgressOnBackground();

                var profileRes = await service.RefreshProfileAsync();
                var saveRes = await service.RefreshSaveAsync();
                Assert.IsTrue(profileRes.Success);
                Assert.IsTrue(saveRes.Success);
                Assert.IsFalse(saveRes.Data.hasSave);
                Assert.AreEqual(0, api.TotalCalls);
                Assert.IsFalse(service.IsSaveDirty);
                Assert.IsFalse(PlayerPrefs.HasKey(pendingAdminKey));

                service.Logout();
                Assert.IsFalse(AccountSession.IsLoggedIn);
                Assert.IsFalse(AccountSession.IsLocalAdmin);
                Assert.IsFalse(AdminSandboxState.IsAdminActive);
                Assert.IsFalse(AdminSandboxState.NoCooldown);
                Assert.IsFalse(AdminSandboxState.GodMode);
                Assert.IsFalse(AdminSandboxState.OneShot);
                Assert.IsFalse(AdminSandboxState.DoubleSpeed);
                Assert.IsFalse(AdminSandboxState.FreezeEnemies);
                Assert.AreEqual(0, RunState.Coins);
                Assert.AreEqual(0, RunState.InventorySlots.Count);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
                PlayerPrefs.DeleteKey(pendingAdminKey);
                if (hadRemembered) PlayerPrefs.SetString(rememberedKey, prevRemembered);
                else PlayerPrefs.DeleteKey(rememberedKey);
                PlayerPrefs.Save();
            }
        }

        [Test]
        public async Task LocalAdmin_WrongPassword_CallsApiAndDoesNotActivateSandbox()
        {
            var go = new GameObject("TestAccountServiceWrong");
            var service = go.AddComponent<AccountService>();
            var api = new FakeProfileApi();
            service.SetDependenciesForTesting(null, api);

            try
            {
                var res = await service.LoginAsync("admin", "wrongpass");
                Assert.IsFalse(res.Success);
                Assert.AreEqual(1, api.LoginCalls);
                Assert.IsFalse(AccountSession.IsLocalAdmin);
                Assert.IsFalse(AdminSandboxState.IsAdminActive);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void AdminSandboxState_NoCooldown_ZeroesCooldownsAndRestoresOnDeactivate()
        {
            RunState.StartCooldown("test.skill", 10f);
            Assert.Greater(RunState.CooldownRemaining("test.skill"), 0f);

            AdminSandboxState.SetAdminActive(true);
            AdminSandboxState.SetNoCooldown(true);
            Assert.AreEqual(0f, RunState.CooldownRemaining("test.skill"));

            RunState.StartCooldown("test.skill2", 10f);
            AdminSandboxState.SetAdminActive(false);
            Assert.IsFalse(AdminSandboxState.NoCooldown);
            Assert.AreEqual(0f, RunState.CooldownRemaining("test.skill2"));

            RunState.StartCooldown("test.skill3", 10f);
            Assert.Greater(RunState.CooldownRemaining("test.skill3"), 0f);
        }
    }
}
