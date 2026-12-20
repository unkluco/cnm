using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Enemies;
using LightSouls.Combat.Items;
using LightSouls.Combat.Juice;
using LightSouls.Combat.UI;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Bosses;
using LightSouls.Common;
using LightSouls.Lobby;
using LightSouls.MapGeneration;
using LightSouls.UI;
using UnityEngine;
using UnityEngine.AI;

namespace LightSouls.Game
{
    /// <summary>
    /// Điểm lắp ráp duy nhất của Scene Game: nối bộ sinh màn, nhân vật/chiến đấu và giao diện với nhau.
    /// Các hệ thống không tham chiếu lẫn nhau; mọi kết nối giữa chúng nằm ở đây (Docs/Conventions.md mục 3 và 4).
    ///
    /// Luồng một màn chơi:
    ///   1. DungeonGenerator sinh màn trong Start() và phát OnDungeonGenerated (vì vậy phải đăng ký trong Awake).
    ///   2. Sinh người chơi tại ctx.PlayerSpawnPoint, gán cho camera, HUD và bản đồ nhỏ.
    ///   3. Người chơi bước vào phòng chiến đấu: phòng khóa cửa và phát OnRoomEnteredCombat,
    ///      EnemySpawner sinh quái tại room.EnemySpawnPoints.
    ///   4. Hết quái (AllEnemiesDefeated): gọi room.LifecycleController.ClearRoom() để mở cửa.
    ///   5. Dọn phòng cuối: nhận hòm thưởng và mở cổng bí ẩn. Bước vào cổng mới biết sẽ
    ///      về sảnh mua đồ hay vào ngục khác. Người chơi chết: hiện màn Thất bại.
    /// </summary>
    public class GameBootstrap : MonoBehaviour
    {
        [Header("Sinh màn")]
        [SerializeField] private DungeonGenerator dungeonGenerator;

        [Header("Chiến đấu")]
        [SerializeField] private PlayerController playerPrefab;
        [SerializeField] private EnemySpawner enemySpawner;
        [SerializeField] private CombatHUD combatHUD;

        [Tooltip("Gốc của điều khiển cảm ứng và HUD; ẩn đi khi hết game.")]
        [SerializeField] private GameObject touchControlsRoot;

        [Header("Túi đồ")]
        [Tooltip("Thanh nhanh 5 ô. Bỏ trống thì tự tìm trong Scene.")]
        [SerializeField] private HotbarUI hotbar;

        [Tooltip("Nút Tương tác cảm ứng. Bỏ trống thì tự tìm trong Scene.")]
        [SerializeField] private InteractButtonUI interactButton;

        [Tooltip("Bảng balo. Bỏ trống thì tự tìm trong Scene (kể cả khi đang ẩn).")]
        [SerializeField] private BackpackUI backpack;

        [Header("Phần thưởng")]
        [Tooltip("Số xu cộng vào RunState mỗi khi dọn sạch một phòng chiến đấu.")]
        [SerializeField, Min(0)] private int coinsPerClearedRoom = 20;

        [Header("Hòm kho báu")]
        [Tooltip("Hòm đặt tại mỗi điểm loot của phòng (trừ phòng cuối, nơi có phần thưởng boss riêng). Bỏ trống thì không đặt hòm.")]
        [SerializeField] private TreasureChest treasureChestPrefab;
        [SerializeField] private LootTableSO hiddenTreasuryLootTable;

        [Tooltip("Bảng mở hòm. Bỏ trống thì tự tìm trong Scene, không có thì tự tạo.")]
        [SerializeField] private TreasureChestUI treasureChestUI;

        [Header("Camera")]
        [SerializeField] private GameCameraFollow cameraFollow;

        [Header("Giao diện")]
        [SerializeField] private PauseMenuController pauseMenu;
        [SerializeField] private GameResultScreen resultScreen;
        [SerializeField] private GameMinimap minimap;

        [Header("Cửa hàng đầu ngục")]
        [SerializeField] private LobbyShopUI dungeonShop;

        [Header("Cổng bí ẩn sau boss")]
        [Tooltip("Bán kính (mét, XZ) bên trong cổng mà người chơi cần bước vào.")]
        [SerializeField, Min(0.5f)] private float exitReachRadius = 1.5f;
        [Tooltip("Xác suất về sảnh mua đồ. Phần còn lại sẽ đưa người chơi vào một loại ngục khác.")]
        [SerializeField, Range(0f, 1f)] private float returnToShopChance = 0.5f;

        [Header("Combat Juice & AI Director")]
        [SerializeField] private bool enableHitStop = true;
        [SerializeField, Range(0f, 1f)] private float hitStopMinImpactStrength = 0.6f;
        [SerializeField, Range(0.01f, 0.08f)] private float hitStopDuration = 0.045f;
        [SerializeField] private bool enableRoomCombatDirector = true;

        private PlayerController player;
        private Transform levelExitPoint;
        private RoomLifecycleController exitRoom;
        private DungeonRuntimeContext runtimeContext;
        private RoomModule roomInCombat;
        private RoomModule lastCombatRoom;
        private int nextTreasureRoomIndex;
        private BossKind? currentBossKind;
        private CraftingCatalogSO craftingCatalog;
        private DungeonArrivalBanner arrivalBanner;
        private SafeHitStopController hitStopController;
        private readonly Dictionary<RoomModule, RoomCombatDirectorBridge> roomDirectorBridges = new Dictionary<RoomModule, RoomCombatDirectorBridge>();
        private readonly List<RoomLifecycleController> subscribedRooms = new List<RoomLifecycleController>();
        private bool isFinished;
        private bool mustLeaveExitArea;
        private bool exitPortalOpen;
        private GameObject exitPortalVisual;

        public bool IsExitPortalOpen => exitPortalOpen;
        public float ReturnToShopChance
        {
            get => returnToShopChance;
            set => returnToShopChance = Mathf.Clamp01(value);
        }
        public SafeHitStopController HitStopController => hitStopController;
        public bool EnableHitStop
        {
            get => enableHitStop;
            set => SetHitStopEnabled(value);
        }
        public bool EnableRoomCombatDirector
        {
            get => enableRoomCombatDirector;
            set => enableRoomCombatDirector = value;
        }
        public int BoundDirectorBridgeCount => roomDirectorBridges.Count;
        public RoomCombatDirectorBridge ActiveCombatDirectorBridge =>
            roomInCombat != null && roomDirectorBridges.TryGetValue(roomInCombat, out var bridge) ? bridge : null;

        private void SetHitStopEnabled(bool value)
        {
            enableHitStop = value;
            if (value)
            {
                EnsureHitStopController();
            }
            else if (hitStopController != null)
            {
                hitStopController.CancelHitStop();
            }
        }

        private SafeHitStopController EnsureHitStopController()
        {
            if (hitStopController == null)
            {
                hitStopController = GetComponent<SafeHitStopController>();
            }
            if (hitStopController == null)
            {
                hitStopController = gameObject.AddComponent<SafeHitStopController>();
            }
            return hitStopController;
        }

        private void Awake()
        {
            if (dungeonGenerator == null || playerPrefab == null || enemySpawner == null)
            {
                Debug.LogError("[GameBootstrap] Thiếu tham chiếu tới DungeonGenerator, Player prefab hoặc EnemySpawner.", this);
                enabled = false;
                return;
            }

            dungeonGenerator.OnDungeonGenerated += HandleDungeonGenerated;
            dungeonGenerator.OnGenerationFailed += HandleGenerationFailed;
            enemySpawner.AllEnemiesDefeated += HandleWaveDefeated;

            if (pauseMenu != null)
            {
                pauseMenu.PausedChanged += HandlePausedChanged;
            }

            if (enableHitStop)
            {
                EnsureHitStopController();
            }
            CombatImpactFeedback.Impact += HandleCombatImpact;
        }

        private void OnDestroy()
        {
            CombatImpactFeedback.Impact -= HandleCombatImpact;
            roomDirectorBridges.Clear();

            if (dungeonGenerator != null)
            {
                dungeonGenerator.OnDungeonGenerated -= HandleDungeonGenerated;
                dungeonGenerator.OnGenerationFailed -= HandleGenerationFailed;
            }

            if (enemySpawner != null)
            {
                enemySpawner.AllEnemiesDefeated -= HandleWaveDefeated;
            }

            if (pauseMenu != null)
            {
                pauseMenu.PausedChanged -= HandlePausedChanged;
            }

            if (player != null)
            {
                player.OnDied -= HandlePlayerDied;
            }

            foreach (var room in subscribedRooms)
            {
                if (room != null)
                {
                    room.OnRoomEnteredCombat -= HandleRoomEnteredCombat;
                }
            }
        }

        private void Update()
        {
            if (isFinished || player == null || player.IsDead || levelExitPoint == null || roomInCombat != null ||
                !exitPortalOpen || Time.timeScale <= 0f || BackButtonStack.HasOpenPanel)
            {
                return;
            }

            // Chỉ đi qua cổng khi phòng cuối đã sạch quái.
            if (exitRoom != null && exitRoom.RequiresCombatLock && exitRoom.State != RoomLifecycleState.Cleared)
            {
                return;
            }

            var offset = player.transform.position - levelExitPoint.position;
            offset.y = 0f;
            bool insideExitArea = offset.sqrMagnitude <= exitReachRadius * exitReachRadius;
            // Không tự kết thúc nếu người chơi đứng ngay trên đích lúc vừa dọn phòng cuối.
            // Họ phải rời vùng đích rồi quay lại, để có cơ hội nhặt phần thưởng.
            if (mustLeaveExitArea)
            {
                if (!insideExitArea) mustLeaveExitArea = false;
                return;
            }
            if (insideExitArea)
            {
                EnterMysteryPortal();
            }
        }

        private void HandleDungeonGenerated(DungeonRuntimeContext context)
        {
            if (context.PlayerSpawnPoint == null || context.LevelExitPoint == null)
            {
                HandleGenerationFailed("Bản đồ thiếu điểm xuất phát hoặc đích.");
                return;
            }

            levelExitPoint = context.LevelExitPoint;
            runtimeContext = context;
            nextTreasureRoomIndex = 0;
            roomDirectorBridges.Clear();
            RunState.RecordDungeonEntry();
            SpawnPlayer(context.PlayerSpawnPoint);

            foreach (var room in context.SpawnedRooms)
            {
                var lifecycle = room != null ? room.LifecycleController : null;
                if (lifecycle == null)
                {
                    continue;
                }

                lifecycle.OnRoomEnteredCombat += HandleRoomEnteredCombat;
                subscribedRooms.Add(lifecycle);

                if (enableRoomCombatDirector && lifecycle.RequiresCombatLock)
                {
                    RoomCombatDirectorBridge bridge = room.GetComponent<RoomCombatDirectorBridge>();
                    if (bridge == null)
                    {
                        bridge = room.gameObject.AddComponent<RoomCombatDirectorBridge>();
                    }
                    bridge.Bind(lifecycle, null, player != null ? player.transform : null);
                    roomDirectorBridges[room] = bridge;
                }

                if (room.RoomType == RoomType.Exit)
                {
                    exitRoom = lifecycle;
                }
            }

            if (exitRoom == null)
            {
                HandleGenerationFailed("Bản đồ thiếu phòng cuối hợp lệ.");
                return;
            }

            PrepareExitPortal();

            SpawnTreasureChests(context);

            if (minimap != null)
            {
                minimap.Show(context, player.transform);
            }

            BindDungeonShop(context.VendingMachine);
            ShowDungeonArrival();
        }

        private void BindDungeonShop(WeaponVendingMachine kiosk)
        {
            if (kiosk == null) return;
            if (dungeonShop == null) dungeonShop = FindAnyObjectByType<LobbyShopUI>(FindObjectsInactive.Include);
            if (dungeonShop == null || dungeonShop.Catalog == null)
            {
                Debug.LogWarning("[GameBootstrap] Máy tiếp tế chưa được nối với cửa hàng.", kiosk);
                return;
            }
            kiosk.BindShop(dungeonShop.Open, interactor => !isFinished && player != null && !player.IsDead &&
                !player.InLockedCombat && interactor == player.gameObject);
        }

        private void ShowDungeonArrival()
        {
            // Resolve the configuration actually used, including direct entry from the Editor or
            // an invalid selection that falls back to the default config. Never announce a destination early.
            var catalog = dungeonGenerator.Catalog;
            var config = dungeonGenerator.ActiveConfig;
            DungeonEntry entry = null;
            if (catalog != null)
            {
                if (catalog.TryGetEntry(RunState.SelectedDungeonId, out var selected) && selected.config == config)
                    entry = selected;
                else
                    foreach (var candidate in catalog.Entries)
                        if (candidate != null && candidate.config == config) { entry = candidate; break; }
            }
            bool fromMystery = !string.IsNullOrEmpty(RunState.ConsumePortalArrivalMessage());
            if (arrivalBanner == null) arrivalBanner = DungeonArrivalBanner.Create();
            arrivalBanner.Show(entry?.dungeonId, entry?.displayName, entry?.description, fromMystery);
        }

        private void PrepareExitPortal()
        {
            exitPortalOpen = false;
            exitPortalVisual = levelExitPoint.gameObject;
            if (levelExitPoint == exitRoom.transform)
            {
                // Trường hợp prefab thiếu marker riêng: tạo một hình cổng tạm, không ẩn cả phòng.
                exitPortalVisual = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
                exitPortalVisual.name = "MysteryExitPlaceholder";
                exitPortalVisual.transform.SetParent(levelExitPoint, false);
                exitPortalVisual.transform.localPosition = Vector3.up * 0.08f;
                exitPortalVisual.transform.localScale = new Vector3(3f, 0.08f, 3f);
                var collider = exitPortalVisual.GetComponent<Collider>();
                if (collider != null) { collider.enabled = false; Destroy(collider); }
                exitPortalVisual.GetComponent<Renderer>().material.color = new Color(0.65f, 0.32f, 0.9f);
            }
            exitPortalVisual.SetActive(false);
        }

        private void OpenMysteryPortal(bool materialRewards=false)
        {
            if (exitPortalOpen || exitPortalVisual == null || player == null || player.IsDead || isFinished) return;
            exitPortalOpen = true;
            exitPortalVisual.SetActive(true);
            // Identical appearance for either outcome: no route is rolled or displayed yet.
            VfxFactory.Aura(exitPortalVisual.transform, new Color(0.65f, 0.35f, 1f, 0.8f), 22f, 0.85f,
                Vector3.up * 0.65f, 0.17f, 1.1f, "VFX_MysteryExit");
            var offset = player.transform.position - levelExitPoint.position;
            offset.y = 0f;
            mustLeaveExitArea = offset.sqrMagnitude <= exitReachRadius * exitReachRadius;
            CombatToast.Show(materialRewards?"Cổng bí ẩn đã mở. Nhặt nguyên liệu và mở hòm trước nhé.":"Cổng bí ẩn đã mở. Bước vào để biết điểm đến.");
        }

        private void EnterMysteryPortal()
        {
            if (isFinished) return;
            isFinished = true; // Prevent another route roll while SceneManager is loading.
            player.SetInputActive(false);

            DungeonEntry destination = BossPortalRouter.ChooseDestination(dungeonGenerator.Catalog,
                RunState.SelectedDungeonId, dungeonGenerator.ActiveConfig, returnToShopChance,
                Random.value, Random.value);

            if (destination == null)
            {
                RunState.SetPortalArrivalMessage("Cổng bí ẩn đưa bạn về sảnh mua đồ.");
                SceneLoader.LoadLobby();
                return;
            }

            RunState.SelectedDungeonId = destination.dungeonId;
            RunState.CarryHealthToNextDungeon(player.CurrentHealth/Mathf.Max(1f,player.MaxHealth));
            RunState.SetPortalArrivalMessage("Cổng bí ẩn đưa bạn đến: " + destination.displayName);
            SceneLoader.LoadGame();
        }

        private void HandleGenerationFailed(string error)
        {
            if (isFinished) return;
            isFinished = true;
            Debug.LogError($"[GameBootstrap] Không thể tạo ngục: {error}", this);
            RunState.DungeonGenerationFailed = true;
            RunState.ConsumeDungeonHealth();
            SceneLoader.LoadLobby();
        }

        /// <summary>
        /// Thay mỗi điểm loot (khối đánh dấu) bằng một hòm kho báu đặt trên sàn phòng.
        /// Phòng cuối (Exit) giữ điểm loot để sinh hòm sau khi dọn sạch quái.
        /// </summary>
        private void SpawnTreasureChests(DungeonRuntimeContext context)
        {
            if (treasureChestPrefab == null)
            {
                return;
            }

            if (treasureChestUI == null)
            {
                treasureChestUI = FindAnyObjectByType<TreasureChestUI>(FindObjectsInactive.Include);
            }

            if (treasureChestUI == null)
            {
                treasureChestUI = new GameObject("Combat_TreasureChestUI").AddComponent<TreasureChestUI>();
            }

            foreach (var room in context.SpawnedRooms)
            {
                if (room == null || room.RoomType == RoomType.Exit || room.LootSpawnPoints == null)
                {
                    continue;
                }

                foreach (var point in room.LootSpawnPoints)
                {
                    SpawnChestAt(point, room.GetComponent<RoomTerrainProfile>()?.HiddenTreasury == true);
                }
            }
        }

        private void SpawnChestAt(Transform point, bool secretTreasury = false)
        {
            if (point == null || treasureChestPrefab == null) return;

            // Điểm loot là khối đánh dấu: đặt đáy hòm trên sàn rồi ẩn khối đi.
            Vector3 position = point.position;
            var marker = point.GetComponent<Renderer>();
            if (marker != null) position.y = marker.bounds.min.y;

            point.gameObject.SetActive(false);
            var rotation = Quaternion.Euler(0f, point.eulerAngles.y, 0f);
            var chest = Instantiate(treasureChestPrefab, position, rotation, point.parent);
            if (secretTreasury && hiddenTreasuryLootTable != null) chest.SetLootTable(hiddenTreasuryLootTable);
        }

        private void SpawnBossRewardChests(RoomModule room)
        {
            // ClearRoom vừa kích hoạt ngẫu nhiên 1–2 marker của BossRoomRewardController.
            // Thay đúng các marker đang bật bằng hòm thật có thể tương tác.
            if (room.RoomType != RoomType.Exit || room.BossRewardController == null) return;
            foreach (var reward in room.BossRewardController.RewardChests)
            {
                if (reward != null && reward.activeSelf) SpawnChestAt(reward.transform);
            }
        }

        private void SpawnPlayer(Transform spawnPoint)
        {
            var spawnRotation = Quaternion.Euler(0f, spawnPoint.eulerAngles.y, 0f);
            player = Instantiate(playerPrefab, spawnPoint.position, spawnRotation);
            player.GetComponent<HealthComponent>()?.RestoreFraction(RunState.ConsumeDungeonHealth());
            player.OnDied += HandlePlayerDied;
            // Cuộn Dịch Chuyển đưa người chơi về đây.
            player.SetSafePoint(spawnPoint.position);

            if (cameraFollow != null)
            {
                cameraFollow.SetTarget(player.transform, snap: true);
            }

            if (combatHUD != null)
            {
                combatHUD.SetPlayer(player);
            }

            // Các giao diện túi đồ tìm người chơi trong Start(), lúc đó người chơi chưa được sinh ra
            // (phải đợi bộ sinh màn xong), nên phải gán lại ở đây.
            if (hotbar == null)
            {
                hotbar = FindAnyObjectByType<HotbarUI>(FindObjectsInactive.Include);
            }

            if (interactButton == null)
            {
                interactButton = FindAnyObjectByType<InteractButtonUI>(FindObjectsInactive.Include);
            }

            if (backpack == null)
            {
                backpack = FindAnyObjectByType<BackpackUI>(FindObjectsInactive.Include);
            }

            if (hotbar != null)
            {
                hotbar.SetPlayer(player);
            }

            if (interactButton != null)
            {
                interactButton.SetPlayer(player);
            }

            if (backpack != null)
            {
                backpack.SetPlayer(player);
            }
        }

        private void HandleRoomEnteredCombat(RoomModule room)
        {
            if (isFinished)
            {
                return;
            }

            // Gán trước khi sinh quái: phòng không có điểm sinh quái sẽ phát AllEnemiesDefeated ngay trong SpawnWave.
            roomInCombat = room;
            lastCombatRoom = room;
            currentBossKind=null;
            enemySpawner.ConfigureChallenge(RunState.SelectedDungeonId,room.GraphDepth,RunState.DungeonsEntered,RunState.CombatRoomsCleared);
            if (player != null)
            {
                player.InLockedCombat = true;
            }

            if(room.RoomType==RoomType.Exit)
            {
                if(!enemySpawner.SpawnBoss(room.GetCurrentWorldBounds(),room.transform.position.y,player))
                {
                    Debug.LogError("[GameBootstrap] Boss roster is missing. Falling back to a normal encounter to keep the dungeon playable.");
                    enemySpawner.SpawnWave(room.EnemySpawnPoints);
                }
                else
                {
                    currentBossKind=enemySpawner.ActiveBoss.Kind;
                    room.GetComponent<BossArenaDressing>()?.Apply(enemySpawner.ActiveBoss.Definition);
                    if(cameraFollow!=null)cameraFollow.SetBossFocus(enemySpawner.ActiveBoss);
                }
            }
            else enemySpawner.SpawnWave(room.EnemySpawnPoints);
        }

        private void HandleWaveDefeated()
        {
            if (roomInCombat == null)
            {
                return;
            }

            var room = roomInCombat;
            roomInCombat = null;
            var defeatedBoss=currentBossKind;currentBossKind=null;
            if(room.RoomType==RoomType.Exit && cameraFollow!=null)cameraFollow.SetBossFocus(null);
            if (player != null)
            {
                player.InLockedCombat = false;
            }
            if (room.LifecycleController != null)
            {
                room.LifecycleController.ClearRoom();
            }

            SpawnBossRewardChests(room);

            if(craftingCatalog==null)craftingCatalog=CraftingCatalogSO.Load();
            Vector3? portal=room.RoomType==RoomType.Exit&&levelExitPoint!=null?levelExitPoint.position:null;
            int materialDrops=CraftingLootDrops.SpawnInRoom(craftingCatalog,room.GetCurrentWorldBounds(),room.transform.position.y,
                player!=null?player.transform.position:room.transform.position,defeatedBoss,RunState.SelectedDungeonId,portal,exitReachRadius+1.2f);
            if (room.RoomType == RoomType.Exit) OpenMysteryPortal(materialDrops>0);
            else if(materialDrops>0)CombatToast.Show("Nguyên liệu chế tạo đã rơi ra!");

            RunState.AddCoins(coinsPerClearedRoom);
            RunState.RecordCombatClear();
            if (defeatedBoss.HasValue)
            {
                RunState.RecordBossDefeat();
            }
        }

        private void HandlePlayerDied(IDamageable _)
        {
            FinishGameDefeat();
        }

        private void HandleCombatImpact(Vector3 point, float strength)
        {
            // Skip fast-forward harnesses (e.g. Time.timeScale = 5f) so automated suites are never slowed or clobbered.
            if (!enableHitStop || hitStopController == null || isFinished ||
                Time.timeScale <= 0f || Time.timeScale > 1.5f || strength < hitStopMinImpactStrength)
            {
                return;
            }

            float t = Mathf.InverseLerp(hitStopMinImpactStrength, 1f, strength);
            float duration = Mathf.Lerp(0.025f, hitStopDuration, t);
            hitStopController.TriggerHitStop(duration);
        }

        private void HandlePausedChanged(bool paused)
        {
            if (hitStopController != null)
            {
                hitStopController.SetExternallyPaused(paused);
                // PauseMenuController snapshots Time.timeScale before invoking PausedChanged(true);
                // recover baseline speed if pause happened mid-hit-stop.
                if (!paused && Time.timeScale > 0f && Time.timeScale < 0.5f &&
                    hitStopController.SlowTimeScale > 0f &&
                    Mathf.Approximately(Time.timeScale, hitStopController.SlowTimeScale))
                {
                    Time.timeScale = 1f;
                }
            }

            // Balo đang mở thì giữ khóa di chuyển sau khi bỏ tạm dừng; balo tự mở lại khi đóng.
            if (player != null && !isFinished && !player.IsDead && !(backpack != null && backpack.IsOpen))
            {
                player.SetInputActive(!paused);
            }
        }

        private void FinishGameDefeat()
        {
            if (isFinished)
            {
                return;
            }

            isFinished = true;

            if (backpack != null && backpack.IsOpen)
            {
                backpack.Close();
            }

            if (treasureChestUI != null && treasureChestUI.IsOpen)
            {
                treasureChestUI.Close();
            }
            if (dungeonShop != null && dungeonShop.IsOpen) dungeonShop.Close();
            if (arrivalBanner != null) arrivalBanner.gameObject.SetActive(false);

            if (player != null)
            {
                player.SetInputActive(false);
            }

            if (touchControlsRoot != null)
            {
                touchControlsRoot.SetActive(false);
            }

            if (minimap != null)
            {
                minimap.Hide();
            }

            if (resultScreen == null)
            {
                RunState.EndRun(RunEndReason.Defeat);
                RunState.RequestCloudSave();
                return;
            }

            RunState.EndRun(RunEndReason.Defeat);
            RunState.RequestCloudSave();
            resultScreen.ShowDefeat();
        }

        public bool SandboxClearCurrentRoom()
        {
            if (isFinished || enemySpawner == null) return false;

            if (enemySpawner.AliveEnemyCount > 0)
            {
                enemySpawner.KillAllAliveEnemies(player != null ? player.gameObject : null);
                return true;
            }

            if (roomInCombat != null)
            {
                HandleWaveDefeated();
                return true;
            }

            CombatToast.Show("Không có quái nào đang chiến đấu.");
            return false;
        }

        public bool SandboxRespawnCurrentRoom()
        {
            if (isFinished || enemySpawner == null) return false;

            RoomModule targetRoom = roomInCombat ?? lastCombatRoom ?? FindPlayerCombatRoom();
            if (targetRoom == null)
            {
                CombatToast.Show("Hãy vào một phòng chiến đấu hoặc phòng Boss trước.");
                return false;
            }

            if (enemySpawner.AliveEnemyCount > 0)
            {
                enemySpawner.ClearEnemies();
            }

            roomInCombat = targetRoom;
            lastCombatRoom = targetRoom;
            currentBossKind = null;
            targetRoom.LifecycleController?.ReenterCombatForSandbox();
            if (player != null)
            {
                player.InLockedCombat = true;
            }

            enemySpawner.ConfigureChallenge(RunState.SelectedDungeonId, targetRoom.GraphDepth, RunState.DungeonsEntered, RunState.CombatRoomsCleared);
            if (targetRoom.RoomType == RoomType.Exit && enemySpawner.SpawnBoss(targetRoom.GetCurrentWorldBounds(), targetRoom.transform.position.y, player))
            {
                currentBossKind = enemySpawner.ActiveBoss.Kind;
                targetRoom.GetComponent<BossArenaDressing>()?.Apply(enemySpawner.ActiveBoss.Definition);
                if (cameraFollow != null) cameraFollow.SetBossFocus(enemySpawner.ActiveBoss);
                if (enableRoomCombatDirector && roomDirectorBridges.TryGetValue(targetRoom, out var bossBridge) && bossBridge != null)
                {
                    AttachEnemiesInRoom(bossBridge, targetRoom);
                }
                CombatToast.Show($"Sandbox: Đã gọi lại Boss {enemySpawner.ActiveBoss.Definition.Title}");
                return true;
            }

            enemySpawner.SpawnWave(targetRoom.EnemySpawnPoints);
            if (enableRoomCombatDirector && roomDirectorBridges.TryGetValue(targetRoom, out var bridge) && bridge != null)
            {
                AttachEnemiesInRoom(bridge, targetRoom);
            }
            CombatToast.Show("Sandbox: Đã spawn lại quái trong phòng.");
            return true;
        }

        private static void AttachEnemiesInRoom(RoomCombatDirectorBridge bridge, RoomModule room)
        {
            if (bridge == null || room == null) return;
            EnemyBase[] allEnemies = FindObjectsByType<EnemyBase>(FindObjectsSortMode.None);
            if (allEnemies == null || allEnemies.Length == 0) return;
            Bounds bounds = room.GetCurrentWorldBounds();
            bounds.Expand(new Vector3(0.5f, 1.0f, 0.5f));
            var inRoom = new List<EnemyBase>(allEnemies.Length);
            for (int i = 0; i < allEnemies.Length; i++)
            {
                EnemyBase enemy = allEnemies[i];
                if (enemy != null && !enemy.IsDead && bounds.Contains(enemy.transform.position))
                {
                    inRoom.Add(enemy);
                }
            }
            if (inRoom.Count > 0)
            {
                bridge.AttachToRoomEnemies(inRoom);
            }
        }

        public bool SandboxTeleportToBossRoom()
        {
            if (exitRoom == null || exitRoom.Room == null)
            {
                CombatToast.Show("Không tìm thấy phòng Boss.");
                return false;
            }

            TeleportPlayerToRoom(exitRoom.Room);
            CombatToast.Show("Sandbox: Đã dịch chuyển tới Phòng Boss.");
            return true;
        }

        public bool SandboxTeleportToTreasureRoom()
        {
            if (runtimeContext == null || runtimeContext.SpawnedRooms == null)
            {
                CombatToast.Show("Chưa có dữ liệu bản đồ.");
                return false;
            }

            var treasureRooms = new List<RoomModule>();
            foreach (var room in runtimeContext.SpawnedRooms)
            {
                if (room != null && room.RoomType == RoomType.Treasure)
                {
                    treasureRooms.Add(room);
                }
            }

            if (treasureRooms.Count == 0)
            {
                CombatToast.Show("Màn này không có Phòng Rương.");
                return false;
            }

            RoomModule target = treasureRooms[nextTreasureRoomIndex % treasureRooms.Count];
            nextTreasureRoomIndex = (nextTreasureRoomIndex + 1) % treasureRooms.Count;
            TeleportPlayerToRoom(target);
            CombatToast.Show("Sandbox: Đã dịch chuyển tới Phòng Rương.");
            return true;
        }

        public bool SandboxSkipToNextDungeon()
        {
            if (isFinished || dungeonGenerator == null || dungeonGenerator.Catalog == null)
            {
                return false;
            }

            var entries = new List<DungeonEntry>();
            foreach (var entry in dungeonGenerator.Catalog.Entries)
            {
                if (entry != null && entry.config != null && !string.IsNullOrEmpty(entry.dungeonId))
                {
                    entries.Add(entry);
                }
            }

            if (entries.Count == 0)
            {
                CombatToast.Show("Không có cấu hình hầm ngục tiếp theo.");
                return false;
            }

            int currentIndex = entries.FindIndex(e =>
                string.Equals(e.dungeonId, RunState.SelectedDungeonId, System.StringComparison.OrdinalIgnoreCase) ||
                e.config == dungeonGenerator.ActiveConfig);
            int nextIndex = currentIndex >= 0 ? (currentIndex + 1) % entries.Count : 0;
            DungeonEntry next = entries[nextIndex];

            isFinished = true;
            if (player != null)
            {
                player.SetInputActive(false);
                RunState.CarryHealthToNextDungeon(player.CurrentHealth / Mathf.Max(1f, player.MaxHealth));
            }

            RunState.SelectedDungeonId = next.dungeonId;
            RunState.SetPortalArrivalMessage("Sandbox: Chuyển nhanh đến " + next.displayName);
            SceneLoader.LoadGame();
            return true;
        }

        private RoomModule FindPlayerCombatRoom()
        {
            if (player == null || runtimeContext == null || runtimeContext.SpawnedRooms == null) return null;

            Vector3 pos = player.transform.position;
            foreach (var room in runtimeContext.SpawnedRooms)
            {
                if (room == null || room.LifecycleController == null || !room.LifecycleController.RequiresCombatLock) continue;
                Bounds b = room.GetCurrentWorldBounds();
                b.Expand(new Vector3(0f, 4f, 0f));
                if (b.Contains(pos)) return room;
            }
            return null;
        }

        private void TeleportPlayerToRoom(RoomModule destination)
        {
            if (isFinished || player == null || player.IsDead || destination == null) return;

            if (roomInCombat != null && roomInCombat != destination)
            {
                enemySpawner.ClearEnemies();
                if (cameraFollow != null) cameraFollow.SetBossFocus(null);
                roomInCombat.LifecycleController?.InitializeLifecycle();
                roomInCombat = null;
                currentBossKind = null;
                player.InLockedCombat = false;
            }

            Bounds bounds = destination.GetCurrentWorldBounds();
            Vector3 targetPos = destination.PlayerSpawnPoint != null
                ? destination.PlayerSpawnPoint.position
                : destination.RoomType == RoomType.Exit
                    ? bounds.center + new Vector3(0f, 0f, -Mathf.Min(5.5f, bounds.extents.z * 0.45f))
                    : bounds.center + new Vector3(0f, 0f, -Mathf.Min(2.5f, bounds.extents.z * 0.35f));
            targetPos.y = destination.transform.position.y;

            if (NavMesh.SamplePosition(targetPos, out NavMeshHit navHit, 5f, NavMesh.AllAreas))
            {
                targetPos = navHit.position;
            }

            player.Teleport(targetPos);

            if (destination.RoomType == RoomType.Exit &&
                destination.LifecycleController != null &&
                destination.LifecycleController.State == RoomLifecycleState.Unvisited)
            {
                destination.LifecycleController.EnterCombat();
            }
        }
    }
}
