using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LightSouls.Account;
using LightSouls.Account.Social;
using LightSouls.Account.Telemetry;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Runes;
using LightSouls.Common;
using LightSouls.Common.Localization;
using LightSouls.Game.Progression;
using LightSouls.Game.Replay;
using LightSouls.Game.UI;
using LightSouls.Lobby;
using LightSouls.MapGeneration;
using LightSouls.UI;
using UnityEngine;
using UnityEngine.UI;

namespace LightSouls.Game
{
    /// <summary>
    /// Auto-bootstrapping DontDestroyOnLoad coordinator wiring progression, bestiary, daily runs,
    /// async social caches, crash breadcrumbs, telemetry, and cross-asmdef Lobby/MapGeneration hooks.
    /// </summary>
    public sealed class LiveFeatureHub : MonoBehaviour
    {
        private sealed class LiveProfileApiProxy : IProfileApi
        {
            private static IProfileApi Resolve() =>
                AccountService.Instance != null ? AccountService.Instance.ApiClient : null;

            private static Task<ApiResult<T>> Missing<T>() =>
                Task.FromResult(ApiResult<T>.Fail(0, "API_MISSING", "Profile API is unavailable.", true));

            public Task<ApiResult<RegisterResponseDto>> RegisterAsync(string username, string password, string displayName)
                => Resolve()?.RegisterAsync(username, password, displayName) ?? Missing<RegisterResponseDto>();

            public Task<ApiResult<LoginResponseDto>> LoginAsync(string username, string password)
                => Resolve()?.LoginAsync(username, password) ?? Missing<LoginResponseDto>();

            public Task<ApiResult<PlayerProfileDto>> GetProfileAsync(string accessToken)
                => Resolve()?.GetProfileAsync(accessToken) ?? Missing<PlayerProfileDto>();

            public Task<ApiResult<PlayerProfileDto>> UpdateStatsAsync(string accessToken, UpdateStatsRequestDto stats)
                => Resolve()?.UpdateStatsAsync(accessToken, stats) ?? Missing<PlayerProfileDto>();

            public Task<ApiResult<PlayerSaveDto>> GetSaveAsync(string accessToken)
                => Resolve()?.GetSaveAsync(accessToken) ?? Missing<PlayerSaveDto>();

            public Task<ApiResult<PlayerSaveDto>> UpdateSaveAsync(string accessToken, UpdatePlayerSaveRequestDto save)
                => Resolve()?.UpdateSaveAsync(accessToken, save) ?? Missing<PlayerSaveDto>();

            public Task<ApiResult<DailySubmitResponseDto>> SubmitDailyReplayAsync(string accessToken, string rawReplayJson)
                => Resolve()?.SubmitDailyReplayAsync(accessToken, rawReplayJson) ?? Missing<DailySubmitResponseDto>();

            public Task<ApiResult<DailyLeaderboardResponseDto>> GetDailyLeaderboardAsync(string utcDay = null, int limit = 20)
                => Resolve()?.GetDailyLeaderboardAsync(utcDay, limit) ?? Missing<DailyLeaderboardResponseDto>();

            public Task<ApiResult<PlayerProgressionDto>> GetProgressionAsync(string accessToken)
                => Resolve()?.GetProgressionAsync(accessToken) ?? Missing<PlayerProgressionDto>();

            public Task<ApiResult<PlayerProgressionDto>> UpdateProgressionAsync(string accessToken, UpdatePlayerProgressionRequestDto progression)
                => Resolve()?.UpdateProgressionAsync(accessToken, progression) ?? Missing<PlayerProgressionDto>();

            public Task<ApiResult<TelemetryBatchResponseDto>> PostTelemetryBatchAsync(string accessToken, TelemetryBatchRequestDto batch)
                => Resolve()?.PostTelemetryBatchAsync(accessToken, batch) ?? Missing<TelemetryBatchResponseDto>();

            public Task<ApiResult<DailyGhostUploadResponseDto>> UploadDailyGhostAsync(string accessToken, int seed, DailyGhostUploadRequestDto request)
                => Resolve()?.UploadDailyGhostAsync(accessToken, seed, request) ?? Missing<DailyGhostUploadResponseDto>();

            public Task<ApiResult<DailyGhostListResponseDto>> GetDailyGhostsAsync(int seed, int limit = 5)
                => Resolve()?.GetDailyGhostsAsync(seed, limit) ?? Missing<DailyGhostListResponseDto>();

            public Task<ApiResult<GravestoneUploadResponseDto>> UploadGravestoneAsync(string accessToken, string dungeonId, GravestoneUploadRequestDto request)
                => Resolve()?.UploadGravestoneAsync(accessToken, dungeonId, request) ?? Missing<GravestoneUploadResponseDto>();

            public Task<ApiResult<GravestoneListResponseDto>> GetDungeonGravestonesAsync(string dungeonId, int limit = 3)
                => Resolve()?.GetDungeonGravestonesAsync(dungeonId, limit) ?? Missing<GravestoneListResponseDto>();
        }

        private readonly LiveProfileApiProxy _apiProxy = new LiveProfileApiProxy();
        private readonly List<string> _runDefeatedBossIds = new List<string>(8);
        private int _runTick;
        private int _runTotalRuneCasts;
        private int _runPerfectInkCasts;
        private int _runRuneClashSuccesses;
        private int _runRuneClashAttempts;
        private float _runStartRealtime;
        private bool _runCompletedForCurrentDungeon;

        private Canvas _leaderboardCanvas;
        private Text _leaderboardHeaderText;
        private Text _leaderboardRowsText;
        private Text _leaderboardStatusText;
        private bool _leaderboardOpen;

        private Canvas _sigilForgeCanvas;
        private PersonalSigilForgeUI _sigilForgeUi;
        private bool _sigilForgeOpen;

        public static LiveFeatureHub Instance { get; private set; }

        public RuneMasteryTracker MasteryTracker { get; private set; }
        public BestiaryTracker BestiaryTracker { get; private set; }
        public DailyRunSessionController DailySession { get; private set; }
        public AsyncSocialClient SocialClient { get; private set; }
        public CrashBreadcrumbBuffer Breadcrumbs { get; private set; }
        public GameplayTelemetryClient TelemetryClient { get; private set; }
        public FallenGravestoneStore GravestoneStore { get; private set; }

        public bool IsDailyRunActive => DailySession != null && DailySession.IsActive;
        public int ActiveDailySeed => IsDailyRunActive ? DailySession.ActiveSession.Seed : 0;
        public string ActiveDailyUtcDay => IsDailyRunActive ? DailySession.ActiveSession.UtcDay : string.Empty;
        public int CurrentRunTick => _runTick;
        public int LastRunTotalRuneCasts => _runTotalRuneCasts;
        public int LastRunPerfectInkCasts => _runPerfectInkCasts;
        public int LastRunRuneClashSuccesses => _runRuneClashSuccesses;
        public int LastRunRuneClashAttempts => _runRuneClashAttempts;
        public IReadOnlyList<string> LastRunDefeatedBossIds => _runDefeatedBossIds;
        public DailyRunCompletionResult LastDailyCompletionResult { get; private set; }
        public Task<DailyRunCompletionResult> LastCompletionTask { get; private set; }
        public int PendingDailyQueueCount => DailySession != null ? DailySession.PendingQueueCount : 0;
        public string PendingDailyQueueOwnerPlayerId =>
            DailySession != null && DailySession.Queue != null ? DailySession.Queue.OwnerPlayerId : string.Empty;

        public bool HasQueuedDailySubmissionForOwner(string expectedOwnerPlayerId)
        {
            if (DailySession == null || DailySession.Queue == null || string.IsNullOrWhiteSpace(expectedOwnerPlayerId))
            {
                return false;
            }

            IReadOnlyList<DailyQueuedSubmission> items = DailySession.Queue.Items;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i] != null &&
                    string.Equals(items[i].ownerPlayerId, expectedOwnerPlayerId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            Instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void BootOnAfterSceneLoad()
        {
            EnsureInstance();
        }

        public static LiveFeatureHub EnsureInstance()
        {
            if (Instance != null)
            {
                return Instance;
            }

            var host = new GameObject("LiveFeatureHub");
            Instance = host.AddComponent<LiveFeatureHub>();
            DontDestroyOnLoad(host);
            return Instance;
        }

        /// <summary>Helper for PlayMode integration tests without exposing LightSouls.Account asmdef.</summary>
        public static void SetTestAccountSession(string playerId, string username, string displayName, string accessToken)
        {
            AccountSession.SetSessionForTesting(
                playerId,
                username,
                displayName,
                accessToken,
                DateTime.UtcNow.AddHours(1));
        }

        /// <summary>Helper for PlayMode integration tests to clear AccountSession cleanly.</summary>
        public static void ClearAccountSession()
        {
            AccountSession.Clear();
        }

        private void Awake()
        {
            if (Instance != null && Instance != this)
            {
                Destroy(gameObject);
                return;
            }

            Instance = this;
            DontDestroyOnLoad(gameObject);

            Breadcrumbs = new CrashBreadcrumbBuffer();
            Breadcrumbs.StartListening();

            TelemetryClient = new GameplayTelemetryClient();
            TelemetryClient.TrackEvent(TelemetryEventTypes.SessionStart, "ok");

            SocialClient = new AsyncSocialClient(_apiProxy);
            DailySession = new DailyRunSessionController(_apiProxy);

            RebindAccountTrackers();

            AccountSession.Changed += HandleAccountSessionChanged;
            RuneClashController.ClashResolved += HandleRuneClashResolved;

            DungeonGenerator.ExternalSeedOverride = ResolveExternalSeedOverride;
            DungeonSelectUI.OnDailyRunRequested = HandleLobbyDailyRunRequested;
            DungeonSelectUI.OnDailyLeaderboardRequested = OpenDailyLeaderboard;
            DungeonSelectUI.OnAscensionRunRequested = HandleLobbyAscensionRequested;
            DungeonSelectUI.OnBestiaryRequested = OpenBestiary;
            DungeonSelectUI.OnPersonalSigilRequested = OpenPersonalSigilForge;
        }

        private void OnDestroy()
        {
            AccountSession.Changed -= HandleAccountSessionChanged;
            RuneClashController.ClashResolved -= HandleRuneClashResolved;

            if (DungeonGenerator.ExternalSeedOverride == ResolveExternalSeedOverride)
            {
                DungeonGenerator.ExternalSeedOverride = null;
            }
            if (DungeonSelectUI.OnDailyRunRequested == HandleLobbyDailyRunRequested)
            {
                DungeonSelectUI.OnDailyRunRequested = null;
            }
            if (DungeonSelectUI.OnDailyLeaderboardRequested == OpenDailyLeaderboard)
            {
                DungeonSelectUI.OnDailyLeaderboardRequested = null;
            }
            if (DungeonSelectUI.OnAscensionRunRequested == HandleLobbyAscensionRequested)
            {
                DungeonSelectUI.OnAscensionRunRequested = null;
            }
            if (DungeonSelectUI.OnBestiaryRequested == OpenBestiary)
            {
                DungeonSelectUI.OnBestiaryRequested = null;
            }
            if (DungeonSelectUI.OnPersonalSigilRequested == OpenPersonalSigilForge)
            {
                DungeonSelectUI.OnPersonalSigilRequested = null;
            }

            CloseDailyLeaderboard();
            ClosePersonalSigilForge();

            DailySession?.Dispose();
            Breadcrumbs?.Dispose();

            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void OnApplicationPause(bool paused)
        {
            if (paused)
            {
                FlushTelemetry();
            }
        }

        private void HandleAccountSessionChanged()
        {
            RebindAccountTrackers();
            if (AccountSession.IsCloudSyncEnabled)
            {
                _ = SyncProgressionSafeAsync();
            }
        }

        private void RebindAccountTrackers()
        {
            string playerId = AccountSession.PlayerId;
            MasteryTracker = new RuneMasteryTracker(ownerPlayerId: playerId);
            BestiaryTracker = new BestiaryTracker(ownerPlayerId: playerId);
            GravestoneStore = new FallenGravestoneStore(
                AccountStorageScope.GetAccountFilePath("fallen_gravestones.json", playerId));
        }

        private int? ResolveExternalSeedOverride()
        {
            if (AscensionRunState.IsActive && AscensionRunState.RunSeed != 0)
            {
                return AscensionRunState.DeriveFloorSeed(AscensionRunState.RunSeed, AscensionRunState.CurrentFloor);
            }

            if (IsDailyRunActive)
            {
                int dailySeed = DailySession.ActiveSession.Seed;
                if (dailySeed > 0)
                {
                    return dailySeed;
                }
            }

            return null;
        }

        public void BeginRunMetrics()
        {
            _runTick = 0;
            _runTotalRuneCasts = 0;
            _runPerfectInkCasts = 0;
            _runRuneClashSuccesses = 0;
            _runRuneClashAttempts = 0;
            _runDefeatedBossIds.Clear();
            _runStartRealtime = Time.realtimeSinceStartup;
            _runCompletedForCurrentDungeon = false;
        }

        public bool StartDailyRun(int roomCount = 5)
        {
            if (DailySession == null)
            {
                return false;
            }

            AscensionRunState.Reset();
            BeginRunMetrics();
            LastDailyCompletionResult = null;

            string version = string.IsNullOrEmpty(Application.version) ? "1.0.0" : Application.version;
            bool started = DailySession.StartDailyRun(version, 1, generator: null);
            if (!started)
            {
                Debug.LogWarning("[LiveFeatureHub] Failed to start Daily Run: " + DailySession.LastError);
                return false;
            }

            RunState.SelectedDungeonId = string.Empty;
            RunState.SetPortalArrivalMessage(string.Format(
                LocalizationService.Get("daily.arrival_banner", "Thử Thách Daily · {0} (Seed {1})"),
                DailySession.ActiveSession.UtcDay,
                DailySession.ActiveSession.Seed));
            return true;
        }

        public void StartAscensionRun(int startingFloor = 1)
        {
            int chosenSeed = UnityEngine.Random.Range(1, int.MaxValue);
            AscensionRunState.StartRun(chosenSeed, Mathf.Max(1, startingFloor));
            BeginRunMetrics();
            RunState.SetPortalArrivalMessage(string.Format(
                LocalizationService.Get("ascension.floor_banner", "Tháp Vô Tận · Tầng {0} (Heat {1})"),
                AscensionRunState.CurrentFloor,
                AscensionRunState.TotalHeat));
            SceneLoader.LoadGame();
        }

        private bool HandleLobbyDailyRunRequested()
        {
            if (!StartDailyRun())
            {
                return false;
            }

            SceneLoader.LoadGame();
            return true;
        }

        private void HandleLobbyAscensionRequested()
        {
            StartAscensionRun(1);
        }

        public void OpenBestiary()
        {
            BestiaryOverlay.CreateOrFind().Open(BestiaryTracker);
        }

        public void OpenPersonalSigilForge()
        {
            EnsureSigilForgeCanvas();
            _sigilForgeUi.Configure(new PersonalSigilStore(), null);
            _sigilForgeCanvas.gameObject.SetActive(true);
            _sigilForgeUi.Open();
            _sigilForgeOpen = true;
            BackButtonStack.Push(_sigilForgeUi, ClosePersonalSigilForge);
        }

        public void ClosePersonalSigilForge()
        {
            if (!_sigilForgeOpen)
            {
                return;
            }

            _sigilForgeOpen = false;
            if (_sigilForgeUi != null)
            {
                BackButtonStack.Remove(_sigilForgeUi);
                _sigilForgeUi.Close();
            }
            if (_sigilForgeCanvas != null)
            {
                _sigilForgeCanvas.gameObject.SetActive(false);
            }
        }

        public void OpenDailyLeaderboard()
        {
            DailyLeaderboardPanel scenePanel = FindAnyObjectByType<DailyLeaderboardPanel>(FindObjectsInactive.Include);
            if (scenePanel != null)
            {
                scenePanel.SetVisible(true);
                _ = RefreshSceneLeaderboardSafeAsync(scenePanel);
                return;
            }

            EnsureLeaderboardOverlay();
            _leaderboardCanvas.gameObject.SetActive(true);
            _leaderboardOpen = true;
            BackButtonStack.Push(_leaderboardCanvas, CloseDailyLeaderboard);
            _ = RefreshRuntimeLeaderboardSafeAsync();
        }

        public void CloseDailyLeaderboard()
        {
            if (!_leaderboardOpen)
            {
                return;
            }

            _leaderboardOpen = false;
            if (_leaderboardCanvas != null)
            {
                BackButtonStack.Remove(_leaderboardCanvas);
                _leaderboardCanvas.gameObject.SetActive(false);
            }
        }

        public void RecordRuneCast(RuneGlyph glyph, bool isPerfectInk = false, int tick = 0)
        {
            _runTotalRuneCasts++;
            if (isPerfectInk)
            {
                _runPerfectInkCasts++;
            }

            MasteryTracker?.RecordRuneCast(glyph);

            int monotonicTick = NextMonotonicTick(tick);
            if (IsDailyRunActive)
            {
                DailySession.RecordRuneCast(monotonicTick, (int)glyph);
                float elapsed = Mathf.Max(0f, Time.realtimeSinceStartup - _runStartRealtime);
                DailySession.RecordGhostRuneCast(elapsed, (int)glyph, isPerfectInk);
            }

            TelemetryClient?.TrackEvent(
                TelemetryEventTypes.RuneCast,
                isPerfectInk ? "perfect" : "ok",
                0f,
                RuneGlyphs.Id(glyph));
        }

        public void RecordRoomEntered(int tick, int roomIndex)
        {
            int monotonicTick = NextMonotonicTick(tick);
            if (IsDailyRunActive)
            {
                DailySession.RecordRoomEntered(monotonicTick, Math.Max(0, roomIndex));
            }
        }

        public void RecordEnemyDefeated(int tick, string enemyId, int enemyKind = 1)
        {
            if (!string.IsNullOrEmpty(enemyId))
            {
                BestiaryTracker?.RecordKill(enemyId);
            }

            int monotonicTick = NextMonotonicTick(tick);
            if (IsDailyRunActive)
            {
                DailySession.RecordEnemyDefeated(monotonicTick, Math.Max(0, enemyKind));
            }
        }

        public void RecordBossDefeated(int tick, string bossId, int bossKind = 1)
        {
            if (!string.IsNullOrEmpty(bossId))
            {
                BestiaryTracker?.RecordKill(bossId);
                if (!_runDefeatedBossIds.Contains(bossId))
                {
                    _runDefeatedBossIds.Add(bossId);
                }
            }

            MasteryTracker?.RecordBossDefeated();

            int monotonicTick = NextMonotonicTick(tick);
            if (IsDailyRunActive)
            {
                DailySession.RecordBossDefeated(monotonicTick, Math.Max(0, bossKind));
            }

            TelemetryClient?.TrackEvent(TelemetryEventTypes.BossDefeated, "ok", 0f, bossId ?? string.Empty);
        }

        public void RecordRoomCleared(int tick, int roomIndex, int currentHp, int score, int rngCursor)
        {
            MasteryTracker?.RecordRoomCleared();

            int monotonicTick = NextMonotonicTick(tick);
            if (IsDailyRunActive)
            {
                DailySession.RecordRoomCleared(
                    monotonicTick,
                    Math.Max(0, roomIndex),
                    Math.Max(0, currentHp),
                    Math.Max(0, score),
                    rngCursor);
            }

            TelemetryClient?.TrackEvent(TelemetryEventTypes.RoomCleared, "ok", 0f, "room_" + roomIndex);
        }

        public void RecordDamageTaken(int tick, int amount)
        {
            if (amount <= 0)
            {
                return;
            }

            int monotonicTick = NextMonotonicTick(tick);
            if (IsDailyRunActive)
            {
                DailySession.RecordDamageTaken(monotonicTick, amount);
            }
        }

        public RunChronicleData BuildRunChronicle(int seed, string dungeonId, bool victory, int score)
        {
            var covenants = new List<string>(RunPactState.ActivePacts.Count);
            for (int i = 0; i < RunPactState.ActivePacts.Count; i++)
            {
                covenants.Add(RunPactState.ActivePacts[i].ToString());
            }

            int durationSeconds = Mathf.Max(0, Mathf.RoundToInt(Time.realtimeSinceStartup - _runStartRealtime));
            return RunChronicleBuilder.Build(new RunChronicleInput
            {
                Seed = seed,
                UtcDay = ActiveDailyUtcDay,
                IsDailyRun = IsDailyRunActive,
                Victory = victory,
                DungeonId = dungeonId ?? string.Empty,
                TotalRuneCasts = _runTotalRuneCasts,
                PerfectInkCasts = _runPerfectInkCasts,
                RuneClashSuccesses = _runRuneClashSuccesses,
                RuneClashAttempts = _runRuneClashAttempts,
                DefeatedBossIds = new List<string>(_runDefeatedBossIds),
                CovenantIds = covenants,
                Score = Math.Max(0, score),
                DurationSeconds = durationSeconds
            });
        }

        public void TriggerCompleteRunFireAndForget(int tick, bool victory)
        {
            LastCompletionTask = CompleteRunSafeAsync(tick, victory);
        }

        public async Task<DailyRunCompletionResult> CompleteRunAsync(int tick, bool victory)
        {
            if (_runCompletedForCurrentDungeon)
            {
                return LastDailyCompletionResult;
            }

            _runCompletedForCurrentDungeon = true;

            if (!victory)
            {
                TelemetryClient?.TrackEvent(TelemetryEventTypes.PlayerDied, "defeat");
            }

            DailyRunCompletionResult dailyResult = null;
            if (IsDailyRunActive)
            {
                int seed = DailySession.ActiveSession.Seed;
                MasteryTracker?.RecordDailyRunCompleted();
                int monotonicTick = NextMonotonicTick(tick);
                dailyResult = await DailySession.CompleteAndSubmitAsync(monotonicTick, victory);
                LastDailyCompletionResult = dailyResult;

                TelemetryClient?.TrackEvent(
                    TelemetryEventTypes.DailyCompleted,
                    victory ? "victory" : "defeat",
                    0f,
                    dailyResult != null ? dailyResult.FinalDigest : string.Empty);

                if (dailyResult != null && dailyResult.Completed && !string.IsNullOrEmpty(DailySession.LastSoulEchoBase64))
                {
                    int durationMs = Mathf.Max(1000, Mathf.RoundToInt((Time.realtimeSinceStartup - _runStartRealtime) * 1000f));
                    int ghostScore = Math.Max(0, RunState.Coins + RunState.CombatRoomsCleared * 100);
                    _ = UploadDailyGhostSafeAsync(seed, ghostScore, durationMs, DailySession.LastSoulEchoBase64);
                }
            }

            await SyncProgressionAsync();
            FlushTelemetry();
            return dailyResult;
        }

        public async Task SyncProgressionAsync()
        {
            if (MasteryTracker == null || !AccountSession.IsCloudSyncEnabled)
            {
                return;
            }

            try
            {
                await ProgressionCloudSync.SyncAsync(
                    MasteryTracker,
                    _apiProxy,
                    AccountSession.AccessToken,
                    AccountSession.PlayerId);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LiveFeatureHub] Progression sync failed: " + ex.GetType().Name);
            }
        }

        public void FlushTelemetry()
        {
            if (TelemetryClient == null || TelemetryClient.PendingCount == 0)
            {
                return;
            }

            _ = FlushTelemetrySafeAsync();
        }

        private int NextMonotonicTick(int requestedTick)
        {
            int candidate = requestedTick > 0 ? requestedTick : _runTick + 1;
            if (candidate < _runTick)
            {
                candidate = _runTick;
            }

            _runTick = candidate;
            return _runTick;
        }

        private void HandleRuneClashResolved(BossEnemy _, RuneGlyph __)
        {
            _runRuneClashAttempts++;
            _runRuneClashSuccesses++;
        }

        private async Task<DailyRunCompletionResult> CompleteRunSafeAsync(int tick, bool victory)
        {
            try
            {
                return await CompleteRunAsync(tick, victory);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LiveFeatureHub] CompleteRunAsync failed: " + ex.GetType().Name);
                return null;
            }
        }

        private async Task SyncProgressionSafeAsync()
        {
            await SyncProgressionAsync();
        }

        private async Task FlushTelemetrySafeAsync()
        {
            try
            {
                string token = AccountSession.IsCloudSyncEnabled ? AccountSession.AccessToken : null;
                await TelemetryClient.FlushAsync(_apiProxy, token);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LiveFeatureHub] Telemetry flush failed: " + ex.GetType().Name);
            }
        }

        private async Task UploadDailyGhostSafeAsync(int seed, int score, int durationMs, string base64)
        {
            if (SocialClient == null)
            {
                return;
            }

            try
            {
                await SocialClient.UploadDailyGhostAsync(seed, score, durationMs, base64);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LiveFeatureHub] Daily ghost upload failed: " + ex.GetType().Name);
            }
        }

        private async Task RefreshSceneLeaderboardSafeAsync(DailyLeaderboardPanel panel)
        {
            try
            {
                await panel.RefreshAsync(_apiProxy, AccountSession.AccessToken, null, 20, DailySession?.Queue);
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[LiveFeatureHub] Scene leaderboard refresh failed: " + ex.GetType().Name);
            }
        }

        private async Task RefreshRuntimeLeaderboardSafeAsync()
        {
            if (_leaderboardStatusText == null || _leaderboardRowsText == null)
            {
                return;
            }

            DailySubmissionQueue queue = DailySession != null ? DailySession.Queue : null;
            int pending = queue != null ? queue.Count : 0;
            _leaderboardStatusText.text = DailyLeaderboardPanel.FormatSyncStatus(pending, true, null);

            try
            {
                string flushWarning = null;
                if (queue != null && AccountSession.IsCloudSyncEnabled && queue.Count > 0)
                {
                    DailyQueueFlushReport flush = await queue.FlushPendingAsync(
                        _apiProxy,
                        AccountSession.AccessToken,
                        DateTime.UtcNow,
                        AccountSession.PlayerId);
                    if (flush.PausedForAuth && flush.Remaining > 0)
                    {
                        flushWarning = "Cần đăng nhập lại";
                    }
                }

                ApiResult<DailyLeaderboardResponseDto> resp = await _apiProxy.GetDailyLeaderboardAsync(null, 20);
                if (this == null || _leaderboardRowsText == null)
                {
                    return;
                }

                int remaining = queue != null ? queue.Count : 0;
                if (resp == null || !resp.Success || resp.Data == null)
                {
                    string err = resp != null && !string.IsNullOrWhiteSpace(resp.ErrorMessage)
                        ? resp.ErrorMessage
                        : "Không thể kết nối máy chủ";
                    _leaderboardRowsText.text = "Chưa thể tải bảng xếp hạng Daily.";
                    _leaderboardStatusText.text = DailyLeaderboardPanel.FormatSyncStatus(remaining, false, err);
                    return;
                }

                if (_leaderboardHeaderText != null)
                {
                    string title = resp.Data.experimental ? "Bảng xếp hạng Daily — Thử nghiệm" : "Bảng xếp hạng Daily";
                    _leaderboardHeaderText.text = string.IsNullOrWhiteSpace(resp.Data.utcDay)
                        ? title
                        : $"{title} ({resp.Data.utcDay})";
                }

                _leaderboardRowsText.text = DailyLeaderboardPanel.FormatRows(resp.Data, AccountSession.PlayerId);
                _leaderboardStatusText.text = DailyLeaderboardPanel.FormatSyncStatus(remaining, false, flushWarning);
            }
            catch (Exception ex)
            {
                if (_leaderboardStatusText != null)
                {
                    _leaderboardStatusText.text = DailyLeaderboardPanel.FormatSyncStatus(pending, false, ex.GetType().Name);
                }
            }
        }

        private void EnsureLeaderboardOverlay()
        {
            if (_leaderboardCanvas != null)
            {
                return;
            }

            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var canvasGo = new GameObject("Canvas_DailyLeaderboard", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            _leaderboardCanvas = canvasGo.GetComponent<Canvas>();
            _leaderboardCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _leaderboardCanvas.sortingOrder = 1360;

            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            var backdrop = new GameObject("Backdrop", typeof(RectTransform), typeof(Image), typeof(SafeAreaFitter));
            backdrop.transform.SetParent(canvasGo.transform, false);
            Stretch((RectTransform)backdrop.transform, Vector2.zero, Vector2.one);
            backdrop.GetComponent<Image>().color = new Color(0.03f, 0.04f, 0.07f, 0.85f);

            var panel = new GameObject("Panel", typeof(RectTransform), typeof(Image));
            panel.transform.SetParent(backdrop.transform, false);
            Stretch((RectTransform)panel.transform, new Vector2(0.18f, 0.12f), new Vector2(0.82f, 0.88f));
            DarkFantasyTheme.FramePanel(panel.GetComponent<Image>(), DarkFantasyTheme.Panel);

            _leaderboardHeaderText = CreateOverlayText(panel.transform, "Header", font, 34, FontStyle.Bold, DarkFantasyTheme.Gold, TextAnchor.MiddleLeft);
            Stretch(_leaderboardHeaderText.rectTransform, new Vector2(0.05f, 0.84f), new Vector2(0.75f, 0.95f));
            _leaderboardHeaderText.text = "Bảng xếp hạng Daily";

            _leaderboardRowsText = CreateOverlayText(panel.transform, "Rows", font, 24, FontStyle.Normal, DarkFantasyTheme.Ivory, TextAnchor.UpperLeft);
            Stretch(_leaderboardRowsText.rectTransform, new Vector2(0.05f, 0.18f), new Vector2(0.95f, 0.82f));
            _leaderboardRowsText.text = "Đang tải...";

            _leaderboardStatusText = CreateOverlayText(panel.transform, "Status", font, 20, FontStyle.Normal, DarkFantasyTheme.Muted, TextAnchor.MiddleLeft);
            Stretch(_leaderboardStatusText.rectTransform, new Vector2(0.05f, 0.05f), new Vector2(0.62f, 0.15f));

            var refreshBtn = CreateOverlayButton(panel.transform, "RefreshBtn", font, "Làm mới", DarkFantasyTheme.Action, () => _ = RefreshRuntimeLeaderboardSafeAsync());
            Stretch((RectTransform)refreshBtn.transform, new Vector2(0.64f, 0.05f), new Vector2(0.79f, 0.15f));

            var closeBtn = CreateOverlayButton(panel.transform, "CloseBtn", font, "Đóng", DarkFantasyTheme.Ink, CloseDailyLeaderboard);
            Stretch((RectTransform)closeBtn.transform, new Vector2(0.81f, 0.05f), new Vector2(0.95f, 0.15f));

            _leaderboardCanvas.gameObject.SetActive(false);
        }

        private void EnsureSigilForgeCanvas()
        {
            if (_sigilForgeCanvas != null && _sigilForgeUi != null)
            {
                return;
            }

            Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            var canvasGo = new GameObject("Canvas_PersonalSigilForge", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            _sigilForgeCanvas = canvasGo.GetComponent<Canvas>();
            _sigilForgeCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _sigilForgeCanvas.sortingOrder = 1350;

            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            var backdrop = new GameObject("Backdrop", typeof(RectTransform), typeof(Image), typeof(SafeAreaFitter));
            backdrop.transform.SetParent(canvasGo.transform, false);
            Stretch((RectTransform)backdrop.transform, Vector2.zero, Vector2.one);
            backdrop.GetComponent<Image>().color = new Color(0.03f, 0.04f, 0.07f, 0.85f);

            _sigilForgeUi = PersonalSigilForgeUI.Create(backdrop.transform, new PersonalSigilStore());

            var closeBtn = CreateOverlayButton(backdrop.transform, "CloseSigilForgeBtn", font, "Đóng", DarkFantasyTheme.Ink, ClosePersonalSigilForge);
            Stretch((RectTransform)closeBtn.transform, new Vector2(0.82f, 0.88f), new Vector2(0.95f, 0.95f));

            _sigilForgeCanvas.gameObject.SetActive(false);
        }

        private static Text CreateOverlayText(Transform parent, string name, Font font, int size, FontStyle style, Color color, TextAnchor align)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var text = go.GetComponent<Text>();
            text.font = font;
            text.fontSize = size;
            text.fontStyle = style;
            text.color = color;
            text.alignment = align;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Truncate;
            text.raycastTarget = false;
            return text;
        }

        private static Button CreateOverlayButton(Transform parent, string name, Font font, string label, Color tint, UnityEngine.Events.UnityAction onClick)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            DarkFantasyTheme.FrameButton(btn, tint);
            btn.onClick.AddListener(onClick);
            var txt = CreateOverlayText(go.transform, "Label", font, 22, FontStyle.Bold, DarkFantasyTheme.Ivory, TextAnchor.MiddleCenter);
            Stretch(txt.rectTransform, Vector2.zero, Vector2.one);
            txt.text = label;
            return btn;
        }

        private static void Stretch(RectTransform rt, Vector2 min, Vector2 max)
        {
            rt.anchorMin = min;
            rt.anchorMax = max;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;
        }
    }
}
