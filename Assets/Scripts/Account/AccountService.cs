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
        private const string LocalAdminPassword = "admin";
        private const float AutoSaveDebounceSeconds = 2.5f;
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
        private bool isSaveDirty;
        private bool pendingResyncAfterCurrentSave;
        private float debounceDeadlineUnscaled;

        public ProfileApiConfigSO Config => config;
        public IProfileApi ApiClient => apiClient;
        public PlayerProfileDto LatestProfile { get; private set; }
        public PlayerSaveDto LatestSave { get; private set; }
        public SyncBadgeState CurrentSyncState { get; private set; } = SyncBadgeState.Hidden;
        public string CurrentSyncMessage { get; private set; } = string.Empty;
        public bool IsSaveDirty => isSaveDirty;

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
            RunState.CoinsChanged += HandleLiveProgressCoinsChanged;
            RunState.InventoryChanged += HandleLiveProgressInventoryChanged;
        }

        private void Update()
        {
            if (isSaveDirty && Time.unscaledTime >= debounceDeadlineUnscaled)
            {
                // Avoid synchronous PlayerPrefs.Save() hitches every 2.5s mid-combat; flush to disk on pause/quit/logout/run end.
                FlushDebouncedSave(flushPlayerPrefsToDisk: false, syncToCloud: true);
            }
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused)
            {
                FlushProgressOnBackground();
            }
        }

        private void OnApplicationFocus(bool hasFocus)
        {
#if UNITY_IOS || UNITY_ANDROID
            if (!hasFocus)
            {
                FlushProgressOnBackground();
            }
#endif
        }

        private void OnApplicationQuit()
        {
            FlushProgressOnBackground();
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                RunState.RunEnded -= HandleRunEnded;
                RunState.SaveRequested -= HandleSaveRequested;
                RunState.NewRunStarted -= HandleNewRunStarted;
                RunState.CoinsChanged -= HandleLiveProgressCoinsChanged;
                RunState.InventoryChanged -= HandleLiveProgressInventoryChanged;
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

        public static bool IsLocalAdminCredentials(string username, string password)
        {
            return string.Equals((username ?? string.Empty).Trim(), AccountSession.LocalAdminUsername, StringComparison.OrdinalIgnoreCase)
                && string.Equals(password, LocalAdminPassword, StringComparison.Ordinal);
        }

        public async Task<ApiResult<LoginResponseDto>> LoginAsync(string username, string password)
        {
            if (IsLocalAdminCredentials(username, password))
            {
                statsSyncGeneration++;
                saveSyncGeneration++;
                isSyncingStats = false;
                isSyncingSave = false;
                isSaveDirty = false;
                pendingResyncAfterCurrentSave = false;
                LatestSave = null;
                ledger.ClearSession();
                SetSyncStatus(SyncBadgeState.Hidden, string.Empty);

                RunState.Reset();
                AccountSession.SetLocalAdminSession();

                LatestProfile = new PlayerProfileDto
                {
                    schemaVersion = 1,
                    playerId = AccountSession.LocalAdminPlayerId,
                    displayName = AccountSession.LocalAdminDisplayName,
                    stats = new PlayerStatsDto(),
                    updatedAt = "Offline • Không lưu dữ liệu"
                };
                ProfileUpdated?.Invoke(LatestProfile);

                return ApiResult<LoginResponseDto>.Ok(200, new LoginResponseDto
                {
                    accessToken = AccountSession.LocalAdminPlayerId,
                    tokenType = "local",
                    expiresAt = AccountSession.ExpiresAtUtc.ToString("O"),
                    expiresInSeconds = 315360000,
                    player = new LoginPlayerDto
                    {
                        playerId = AccountSession.LocalAdminPlayerId,
                        username = AccountSession.LocalAdminUsername,
                        displayName = AccountSession.LocalAdminDisplayName
                    }
                });
            }

            var loginResult = await apiClient.LoginAsync(username, password);
            if (!loginResult.Success || loginResult.Data == null || loginResult.Data.player == null)
            {
                return loginResult;
            }

            var p = loginResult.Data.player;
            bool switchingAccount = AccountSession.IsLocalAdmin ||
                (!string.IsNullOrEmpty(AccountSession.PlayerId) &&
                 !string.Equals(AccountSession.PlayerId, p.playerId, StringComparison.Ordinal));
            if (switchingAccount)
            {
                statsSyncGeneration++;
                saveSyncGeneration++;
                isSyncingStats = false;
                isSyncingSave = false;
                isSaveDirty = false;
                pendingResyncAfterCurrentSave = false;
                LatestProfile = null;
                LatestSave = null;
                RunState.Reset();
            }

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
            if (AccountSession.IsLocalAdmin)
            {
                return ApiResult<PlayerProfileDto>.Ok(200, LatestProfile);
            }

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
            if (AccountSession.IsLocalAdmin)
            {
                return ApiResult<PlayerSaveDto>.Ok(200, new PlayerSaveDto
                {
                    schemaVersion = 1,
                    playerId = AccountSession.LocalAdminPlayerId,
                    hasSave = false
                });
            }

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
            isSaveDirty = false;
            pendingResyncAfterCurrentSave = false;
            LatestProfile = null;
            LatestSave = null;
            ledger.ClearSession();
            AccountSession.Clear();
            RunState.Reset();
            PlayerPrefs.Save();
            SetSyncStatus(SyncBadgeState.Hidden, string.Empty);
        }

        private void HandleRunEnded(RunSummary summary)
        {
            if (!AccountSession.IsCloudSyncEnabled)
            {
                return;
            }

            if (isSaveDirty)
            {
                FlushDebouncedSave(flushPlayerPrefsToDisk: true, syncToCloud: true);
            }
            else
            {
                PlayerPrefs.Save();
            }

            ledger.RecordRunEnded(summary);
            _ = SyncPendingStatsAsync();
        }

        private void HandleNewRunStarted()
        {
            if (!AccountSession.IsCloudSyncEnabled)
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

        private void HandleLiveProgressCoinsChanged(int _)
        {
            ScheduleDebouncedAutoSave();
        }

        private void HandleLiveProgressInventoryChanged()
        {
            ScheduleDebouncedAutoSave();
        }

        private void ScheduleDebouncedAutoSave()
        {
            if (RunState.IsApplyingRunLifecycleTransition || !AccountSession.IsCloudSyncEnabled)
            {
                return;
            }

            if (!RunState.HasInventorySnapshot && RunState.Coins <= 0)
            {
                return;
            }

            CaptureSnapshotToCache(RunState.Coins, RunState.InventorySlots, flushToDisk: false);
            isSaveDirty = true;
            debounceDeadlineUnscaled = Time.unscaledTime + AutoSaveDebounceSeconds;
        }

        public void FlushProgressOnBackground()
        {
            if (!AccountSession.IsCloudSyncEnabled)
            {
                return;
            }

            if (isSaveDirty)
            {
                FlushDebouncedSave(flushPlayerPrefsToDisk: true, syncToCloud: true);
            }
            else if (HasPendingSave(AccountSession.PlayerId))
            {
                PlayerPrefs.Save();
                _ = SyncPendingSaveAsync();
            }
        }

        private void FlushDebouncedSave(bool flushPlayerPrefsToDisk, bool syncToCloud)
        {
            isSaveDirty = false;
            if (!AccountSession.IsCloudSyncEnabled)
            {
                return;
            }

            CaptureSnapshotToCache(RunState.Coins, RunState.InventorySlots, flushToDisk: flushPlayerPrefsToDisk);
            if (syncToCloud)
            {
                _ = SyncPendingSaveAsync();
            }
        }

        private void HandleSaveRequested(RunSaveSnapshot snapshot)
        {
            if (!AccountSession.IsCloudSyncEnabled)
            {
                return;
            }

            isSaveDirty = false;
            CaptureSnapshotToCache(snapshot.Coins, snapshot.InventorySlots, flushToDisk: true);
            _ = SyncPendingSaveAsync();
        }

        private void CaptureSnapshotToCache(int coins, IReadOnlyList<ItemSlotRecord> slots, bool flushToDisk)
        {
            int currentVersion = LatestSave != null && LatestSave.playerId == AccountSession.PlayerId
                ? LatestSave.saveVersion
                : 0;

            var dto = BuildSaveRequestDto(coins, slots, currentVersion);

            // Cập nhật ngay bản nhớ trong RAM để nếu vào lại Lobby/Game liền ngay sau đó vẫn có đủ đồ/xu mới nhất.
            LatestSave = new PlayerSaveDto
            {
                schemaVersion = 1,
                playerId = AccountSession.PlayerId,
                coins = dto.coins,
                inventorySlots = dto.inventorySlots,
                hasSave = true,
                saveVersion = currentVersion,
                updatedAt = DateTime.UtcNow.ToString("O")
            };
            SaveUpdated?.Invoke(LatestSave);

            PersistPendingSave(AccountSession.PlayerId, dto, flushToDisk);
        }

        private static UpdatePlayerSaveRequestDto BuildSaveRequestDto(
            int coins,
            IReadOnlyList<ItemSlotRecord> slots,
            int saveVersion)
        {
            var dto = new UpdatePlayerSaveRequestDto
            {
                coins = Mathf.Max(0, coins),
                inventorySlots = new List<SaveSlotRecordDto>(),
                saveVersion = Math.Max(0, saveVersion)
            };

            if (slots != null)
            {
                for (int i = 0; i < slots.Count; i++)
                {
                    var s = slots[i];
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

            return dto;
        }

        public async Task<bool> SyncPendingStatsAsync()
        {
            if (!ledger.HasPending || !AccountSession.IsCloudSyncEnabled)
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
                    if (myGen != statsSyncGeneration || !AccountSession.IsCloudSyncEnabled)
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
            if (!AccountSession.IsCloudSyncEnabled)
            {
                return false;
            }

            if (isSyncingSave)
            {
                pendingResyncAfterCurrentSave = true;
                return false;
            }

            string playerId = AccountSession.PlayerId;
            if (!TryLoadPendingSave(playerId, out var dto))
            {
                return false;
            }

            int myGen = ++saveSyncGeneration;
            isSyncingSave = true;
            if (!isSyncingStats)
            {
                SetSyncStatus(SyncBadgeState.Saving, "Đang lưu đồ & xu…");
            }

            using var bgGuard = IOSBackgroundTaskGuard.Begin("LightSoulsCloudSave");
            try
            {
                for (int attempt = 0; attempt < MaxSyncAttempts; attempt++)
                {
                    if (myGen != saveSyncGeneration || !AccountSession.IsCloudSyncEnabled)
                    {
                        SetSyncStatus(SyncBadgeState.FailedWillRetry, "Chưa lưu được, sẽ thử lại");
                        return false;
                    }

                    if (LatestSave != null && LatestSave.playerId == playerId)
                    {
                        dto.saveVersion = Math.Max(dto.saveVersion, LatestSave.saveVersion);
                    }

                    var res = await apiClient.UpdateSaveAsync(AccountSession.AccessToken, dto);
                    if (myGen != saveSyncGeneration)
                    {
                        return false;
                    }

                    if (res.Success && res.Data != null)
                    {
                        LatestSave = res.Data;
                        if (!pendingResyncAfterCurrentSave)
                        {
                            ClearPendingSave(playerId);
                        }
                        SaveUpdated?.Invoke(LatestSave);
                        if (!isSyncingStats)
                        {
                            SetSyncStatus(SyncBadgeState.Saved, "Đã lưu");
                        }
                        return true;
                    }

                    if (res.StatusCode == 409 && res.ErrorCode == "SAVE_VERSION_CONFLICT")
                    {
                        ClearPendingSave(playerId);
                        pendingResyncAfterCurrentSave = false;
                        await RefreshSaveAsync();
                        if (!isSyncingStats)
                        {
                            SetSyncStatus(SyncBadgeState.Saved, "Đã đồng bộ bản lưu mới hơn");
                        }
                        return false;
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
                if (pendingResyncAfterCurrentSave && AccountSession.IsCloudSyncEnabled)
                {
                    pendingResyncAfterCurrentSave = false;
                    _ = SyncPendingSaveAsync();
                }
            }
        }

        private static bool HasPendingSave(string playerId)
        {
            return !string.IsNullOrEmpty(playerId) && PlayerPrefs.HasKey(PendingSavePrefPrefix + playerId);
        }

        private static void PersistPendingSave(string playerId, UpdatePlayerSaveRequestDto dto, bool flushToDisk = true)
        {
            if (string.IsNullOrEmpty(playerId) || dto == null) return;
            PlayerPrefs.SetString(PendingSavePrefPrefix + playerId, JsonUtility.ToJson(dto));
            if (flushToDisk)
            {
                PlayerPrefs.Save();
            }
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

