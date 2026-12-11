using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Account
{
    public enum SyncBadgeState
    {
        Hidden = 0,
        Saving = 1,
        Saved = 2,
        FailedWillRetry = 3
    }

    /// <summary>
    /// Dịch vụ chạy nền DontDestroyOnLoad điều phối phiên đăng nhập, sổ cái thống kê và đồng bộ cloud.
    /// Tự động lắng nghe RunState.RunEnded, SaveRequested, NewRunStarted; chạy retry ngay cả khi Time.timeScale == 0.
    /// </summary>
    public sealed class AccountService : MonoBehaviour
    {
        private const string ConfigResourceName = "ProfileApiConfig";
        private const string PendingSavePrefPrefix = "LightSouls.Account.PendingSave.";
        private const int MaxSyncAttempts = 3;
        private static readonly float[] RetryDelaysSeconds = { 1.5f, 3.0f };

        public static AccountService Instance { get; private set; }

        [SerializeField] private ProfileApiConfigSO config;

        private IProfileApi apiClient;
        private readonly RunStatsLedger ledger = new RunStatsLedger();
        private bool isSyncingStats;
        private int statsSyncGeneration;
        private bool isSyncingSave;
        private int saveSyncGeneration;

        public ProfileApiConfigSO Config => config;
        public PlayerProfileDto LatestProfile { get; private set; }
        public PlayerSaveDto LatestSave { get; private set; }
        public SyncBadgeState CurrentSyncState { get; private set; } = SyncBadgeState.Hidden;
        public string CurrentSyncMessage { get; private set; } = string.Empty;

        public event Action<SyncBadgeState, string> SyncStatusChanged;
        public event Action<PlayerProfileDto> ProfileUpdated;
        public event Action<PlayerSaveDto> SaveUpdated;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureInstanceOnBoot()
        {
            if (Instance != null)
            {
                return;
            }

            var go = new GameObject("AccountService");
            Instance = go.AddComponent<AccountService>();
            DontDestroyOnLoad(go);
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            UnityEngine.Object.DontDestroyOnLoad(gameObject);

            if (config == null)
            {
                config = Resources.Load<ProfileApiConfigSO>(ConfigResourceName);
            }

            apiClient = new ProfileApiClient(config);
            RunState.RunEnded += HandleRunEnded;
            RunState.SaveRequested += HandleSaveRequested;
            RunState.NewRunStarted += HandleNewRunStarted;
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                RunState.RunEnded -= HandleRunEnded;
                RunState.SaveRequested -= HandleSaveRequested;
                RunState.NewRunStarted -= HandleNewRunStarted;
                Instance = null;
            }
        }

        public void SetDependenciesForTesting(ProfileApiConfigSO testConfig, IProfileApi customApi)
        {
            config = testConfig;
            apiClient = customApi ?? new ProfileApiClient(testConfig);
        }

        public Task<ApiResult<RegisterResponseDto>> RegisterAsync(string username, string password, string displayName)
        {
            return apiClient.RegisterAsync(username, password, displayName);
        }

        public async Task<ApiResult<LoginResponseDto>> LoginAsync(string username, string password)
        {
            var loginResult = await apiClient.LoginAsync(username, password);
            if (!loginResult.Success || loginResult.Data == null || loginResult.Data.player == null)
            {
                return loginResult;
            }

            var p = loginResult.Data.player;
            AccountSession.SetSession(
                p.playerId,
                p.username,
                p.displayName,
                loginResult.Data.accessToken,
                loginResult.Data.expiresAt,
                loginResult.Data.expiresInSeconds);

            ledger.BindPlayer(p.playerId);

            // Tải hồ sơ và bản lưu xu/đồ/nguyên liệu; nếu có dữ liệu chờ gửi từ trước thì đồng bộ bù.
            var profileRes = await RefreshProfileAsync();
            if (profileRes.Success && ledger.HasPending)
            {
                await SyncPendingStatsAsync();
            }

            var saveRes = await RefreshSaveAsync();
            if (HasPendingSave(p.playerId))
            {
                await SyncPendingSaveAsync();
            }
            else if (saveRes.Success)
            {
                ApplyLatestSaveIfValid();
            }

            return loginResult;
        }

        public async Task<ApiResult<PlayerProfileDto>> RefreshProfileAsync()
        {
            if (!AccountSession.IsLoggedIn)
            {
                return ApiResult<PlayerProfileDto>.Fail(401, "TOKEN_EXPIRED", "Not logged in.", false);
            }

            var result = await apiClient.GetProfileAsync(AccountSession.AccessToken);
            if (result.Success && result.Data != null)
            {
                LatestProfile = result.Data;
                ledger.SetBaseline(PlayerStatsSnapshot.FromDto(result.Data.stats));
                ProfileUpdated?.Invoke(LatestProfile);
            }
            else if (result.StatusCode == 401)
            {
                AccountSession.Clear();
            }

            return result;
        }

        public async Task<ApiResult<PlayerSaveDto>> RefreshSaveAsync()
        {
            if (!AccountSession.IsLoggedIn)
            {
                return ApiResult<PlayerSaveDto>.Fail(401, "TOKEN_EXPIRED", "Not logged in.", false);
            }

            var result = await apiClient.GetSaveAsync(AccountSession.AccessToken);
            if (result.Success && result.Data != null)
            {
                LatestSave = result.Data;
                SaveUpdated?.Invoke(LatestSave);
            }
            else if (result.StatusCode == 401)
            {
                AccountSession.Clear();
            }

            return result;
        }

        public void Logout()
        {
            statsSyncGeneration++;
            saveSyncGeneration++;
            isSyncingStats = false;
            isSyncingSave = false;
            LatestProfile = null;
            LatestSave = null;
            ledger.ClearSession();
            AccountSession.Clear();
            SetSyncStatus(SyncBadgeState.Hidden, string.Empty);
        }

        private void HandleRunEnded(RunSummary summary)
        {
            if (!AccountSession.IsLoggedIn)
            {
                return;
            }

            ledger.RecordRunEnded(summary);
            _ = SyncPendingStatsAsync();
        }

        private void HandleNewRunStarted()
        {
            if (!AccountSession.IsLoggedIn)
            {
                return;
            }

            ApplyLatestSaveIfValid();
        }

        private void ApplyLatestSaveIfValid()
        {
            if (LatestSave == null || !LatestSave.hasSave)
            {
                return;
            }

            var records = new List<ItemSlotRecord>();
            if (LatestSave.inventorySlots != null)
            {
                for (int i = 0; i < LatestSave.inventorySlots.Count; i++)
                {
                    var s = LatestSave.inventorySlots[i];
                    if (!string.IsNullOrEmpty(s.slotKey) && !string.IsNullOrEmpty(s.itemId) && s.count > 0)
                    {
                        records.Add(new ItemSlotRecord(s.slotKey, s.itemId, s.count));
                    }
                }
            }

            RunState.RestoreSavedRun(LatestSave.coins, records);
        }

        private void HandleSaveRequested(RunSaveSnapshot snapshot)
        {
            if (!AccountSession.IsLoggedIn)
            {
                return;
            }

            var dto = new UpdatePlayerSaveRequestDto
            {
                coins = Mathf.Max(0, snapshot.Coins),
                inventorySlots = new List<SaveSlotRecordDto>()
            };

            if (snapshot.InventorySlots != null)
            {
                for (int i = 0; i < snapshot.InventorySlots.Count; i++)
                {
                    var s = snapshot.InventorySlots[i];
                    if (!string.IsNullOrEmpty(s.SlotKey) && !string.IsNullOrEmpty(s.ItemId) && s.Count > 0)
                    {
                        dto.inventorySlots.Add(new SaveSlotRecordDto
                        {
                            slotKey = s.SlotKey,
                            itemId = s.ItemId,
                            count = s.Count
                        });
                    }
                }
            }

            // Cập nhật ngay bản nhớ trong RAM để nếu vào lại Lobby/Game liền ngay sau đó vẫn có đủ đồ/xu mới nhất.
            LatestSave = new PlayerSaveDto
            {
                schemaVersion = 1,
                playerId = AccountSession.PlayerId,
                coins = dto.coins,
                inventorySlots = dto.inventorySlots,
                hasSave = true,
                updatedAt = DateTime.UtcNow.ToString("O")
            };
            SaveUpdated?.Invoke(LatestSave);

            PersistPendingSave(AccountSession.PlayerId, dto);
            _ = SyncPendingSaveAsync();
        }

        public async Task<bool> SyncPendingStatsAsync()
        {
            if (!ledger.HasPending || !AccountSession.IsLoggedIn)
            {
                return false;
            }

            if (isSyncingStats)
            {
                return false;
            }

            int myGen = ++statsSyncGeneration;
            isSyncingStats = true;
            SetSyncStatus(SyncBadgeState.Saving, "Đang lưu thống kê…");

            try
            {
                for (int attempt = 0; attempt < MaxSyncAttempts; attempt++)
                {
                    if (myGen != statsSyncGeneration || !AccountSession.IsLoggedIn)
                    {
                        SetSyncStatus(SyncBadgeState.FailedWillRetry, "Chưa lưu được, sẽ thử lại");
                        return false;
                    }

                    var target = ledger.PendingTarget.ToRequestDto();
                    var res = await apiClient.UpdateStatsAsync(AccountSession.AccessToken, target);
                    if (myGen != statsSyncGeneration)
                    {
                        return false;
                    }

                    if (res.Success && res.Data != null)
                    {
                        LatestProfile = res.Data;
                        ledger.MarkSyncSucceeded(PlayerStatsSnapshot.FromDto(res.Data.stats));
                        ProfileUpdated?.Invoke(LatestProfile);
                        if (!isSyncingSave)
                        {
                            SetSyncStatus(SyncBadgeState.Saved, "Đã lưu");
                        }
                        return true;
                    }

                    if (res.StatusCode == 401)
                    {
                        AccountSession.Clear();
                        SetSyncStatus(SyncBadgeState.FailedWillRetry, "Chưa lưu được, sẽ thử lại");
                        return false;
                    }

                    if (!res.Retryable || attempt >= MaxSyncAttempts - 1)
                    {
                        break;
                    }

                    float delaySec = res.RetryAfterSeconds > 0
                        ? Mathf.Min(10f, res.RetryAfterSeconds)
                        : RetryDelaysSeconds[Math.Min(attempt, RetryDelaysSeconds.Length - 1)];

                    await Task.Delay(TimeSpan.FromSeconds(delaySec));
                }

                SetSyncStatus(SyncBadgeState.FailedWillRetry, "Chưa lưu được, sẽ thử lại");
                return false;
            }
            finally
            {
                isSyncingStats = false;
            }
        }

        public async Task<bool> SyncPendingSaveAsync()
        {
            if (!AccountSession.IsLoggedIn)
            {
                return false;
            }

            string playerId = AccountSession.PlayerId;
            if (!TryLoadPendingSave(playerId, out var dto) || isSyncingSave)
            {
                return false;
            }

            int myGen = ++saveSyncGeneration;
            isSyncingSave = true;
            if (!isSyncingStats)
            {
                SetSyncStatus(SyncBadgeState.Saving, "Đang lưu đồ & xu…");
            }

            try
            {
                for (int attempt = 0; attempt < MaxSyncAttempts; attempt++)
                {
                    if (myGen != saveSyncGeneration || !AccountSession.IsLoggedIn)
                    {
                        SetSyncStatus(SyncBadgeState.FailedWillRetry, "Chưa lưu được, sẽ thử lại");
                        return false;
                    }

                    var res = await apiClient.UpdateSaveAsync(AccountSession.AccessToken, dto);
                    if (myGen != saveSyncGeneration)
                    {
                        return false;
                    }

                    if (res.Success && res.Data != null)
                    {
                        LatestSave = res.Data;
                        ClearPendingSave(playerId);
                        SaveUpdated?.Invoke(LatestSave);
                        if (!isSyncingStats)
                        {
                            SetSyncStatus(SyncBadgeState.Saved, "Đã lưu");
                        }
                        return true;
                    }

                    if (res.StatusCode == 401)
                    {
                        AccountSession.Clear();
                        SetSyncStatus(SyncBadgeState.FailedWillRetry, "Chưa lưu được, sẽ thử lại");
                        return false;
                    }

                    if (!res.Retryable || attempt >= MaxSyncAttempts - 1)
                    {
                        break;
                    }

                    float delaySec = res.RetryAfterSeconds > 0
                        ? Mathf.Min(10f, res.RetryAfterSeconds)
                        : RetryDelaysSeconds[Math.Min(attempt, RetryDelaysSeconds.Length - 1)];

                    await Task.Delay(TimeSpan.FromSeconds(delaySec));
                }

                SetSyncStatus(SyncBadgeState.FailedWillRetry, "Chưa lưu được, sẽ thử lại");
                return false;
            }
            finally
            {
                isSyncingSave = false;
            }
        }

        private static bool HasPendingSave(string playerId)
        {
            return !string.IsNullOrEmpty(playerId) && PlayerPrefs.HasKey(PendingSavePrefPrefix + playerId);
        }

        private static void PersistPendingSave(string playerId, UpdatePlayerSaveRequestDto dto)
        {
            if (string.IsNullOrEmpty(playerId) || dto == null) return;
            PlayerPrefs.SetString(PendingSavePrefPrefix + playerId, JsonUtility.ToJson(dto));
            PlayerPrefs.Save();
        }

        private static bool TryLoadPendingSave(string playerId, out UpdatePlayerSaveRequestDto dto)
        {
            dto = null;
            if (string.IsNullOrEmpty(playerId)) return false;
            string raw = PlayerPrefs.GetString(PendingSavePrefPrefix + playerId, string.Empty);
            if (string.IsNullOrEmpty(raw)) return false;

            try
            {
                dto = JsonUtility.FromJson<UpdatePlayerSaveRequestDto>(raw);
                return dto != null;
            }
            catch
            {
                return false;
            }
        }

        private static void ClearPendingSave(string playerId)
        {
            if (string.IsNullOrEmpty(playerId)) return;
            string key = PendingSavePrefPrefix + playerId;
            if (PlayerPrefs.HasKey(key))
            {
                PlayerPrefs.DeleteKey(key);
                PlayerPrefs.Save();
            }
        }

        private void SetSyncStatus(SyncBadgeState state, string message)
        {
            CurrentSyncState = state;
            CurrentSyncMessage = message;
            SyncStatusChanged?.Invoke(state, message);
        }
    }
}

