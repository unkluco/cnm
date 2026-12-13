using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Runes;
using LightSouls.Combat.UI;
using LightSouls.Common;
using LightSouls.Game;
using LightSouls.MapGeneration;
using LightSouls.UI;
using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;

namespace LightSouls.AR
{
    /// <summary>
    /// Điều phối gameplay Tabletop AR: sinh đấu trường theo mặt phẳng đặt, bake NavMesh 1x,
    /// sinh nhân vật (bật CameraRelativeMovement) và chạy đợt quái / Boss khổng lồ kèm hệ thống Rune AI.
    /// </summary>
    public sealed class ARArenaBootstrap : MonoBehaviour, ISandboxARActions
    {
        [Header("AR & Điều hướng")]
        [SerializeField] private ARTabletopAnchorRig anchorRig;
        [SerializeField] private NavMeshSurface navMeshSurface;
        [SerializeField] private Transform arenaContainer;

        [Header("Đấu trường mẫu")]
        [SerializeField] private RoomModule bossArenaPrefab;
        [SerializeField] private RoomModule combatArenaPrefab;
        [SerializeField] private RoomModule lavaArenaPrefab;

        [Header("Chiến đấu & Giao diện")]
        [SerializeField] private PlayerController playerPrefab;
        [SerializeField] private EnemySpawner enemySpawner;
        [SerializeField] private CombatHUD combatHUD;
        [SerializeField] private HotbarUI hotbar;
        [SerializeField] private InteractButtonUI interactButton;
        [SerializeField] private BackpackUI backpack;
        [SerializeField] private GameObject touchControlsRoot;
        [SerializeField] private GameResultScreen resultScreen;
        [SerializeField] private PauseMenuController pauseMenu;
        [SerializeField] private ARArenaHud arHud;

        private RoomModule activeRoom;
        private PlayerController player;
        private bool isBossMode = true;
        private bool encounterActive;
        private float smoothedDeltaTime = 1f / 60f;
        private readonly List<Transform> fallbackSpawnPoints = new List<Transform>();

        public bool IsBossMode => isBossMode;
        public bool IsArenaPlaced => anchorRig != null && anchorRig.IsPlaced;
        public float CurrentFps => smoothedDeltaTime > 0.0001f ? 1f / smoothedDeltaTime : 0f;
        public string ActiveArenaLabel => activeRoom != null ? activeRoom.name : "Chưa đặt";
        public int AliveEnemyCount => enemySpawner != null ? enemySpawner.AliveEnemyCount : 0;

        public RuneMatch? LatestRuneMatch
        {
            get
            {
                if (combatHUD == null || combatHUD.RuneHud == null) return null;
                return combatHUD.RuneHud.LastMatch;
            }
        }

        public RuneBackend ActiveRuneBackend => RuneClassifierBackendHint();

        private static RuneBackend RuneClassifierBackendHint()
        {
            return SystemInfo.supportsComputeShaders && Application.isMobilePlatform
                ? RuneBackend.Gpu
                : RuneBackend.Cpu;
        }

        private void Awake()
        {
            if (anchorRig != null)
            {
                anchorRig.OnArenaPlaced += HandleArenaPlaced;
                anchorRig.OnReanchorRequested += HandleReanchorRequested;
                anchorRig.OnManipulationModeChanged += HandleManipulationModeChanged;
            }
            if (enemySpawner != null)
            {
                enemySpawner.AllEnemiesDefeated += HandleEncounterCleared;
            }
            if (pauseMenu != null)
            {
                pauseMenu.PausedChanged += HandlePausedChanged;
            }
        }

        private void OnEnable()
        {
            SandboxARRegistry.Current = this;
        }

        private void OnDisable()
        {
            if (ReferenceEquals(SandboxARRegistry.Current, this))
            {
                SandboxARRegistry.Current = null;
            }
        }

        private void Start()
        {
            if (touchControlsRoot != null)
            {
                touchControlsRoot.SetActive(false);
            }
        }

        private void Update()
        {
            smoothedDeltaTime = Mathf.Lerp(smoothedDeltaTime, Mathf.Max(0.001f, Time.unscaledDeltaTime), 0.1f);
        }

        private void OnDestroy()
        {
            if (ReferenceEquals(SandboxARRegistry.Current, this))
            {
                SandboxARRegistry.Current = null;
            }
            if (anchorRig != null)
            {
                anchorRig.OnArenaPlaced -= HandleArenaPlaced;
                anchorRig.OnReanchorRequested -= HandleReanchorRequested;
                anchorRig.OnManipulationModeChanged -= HandleManipulationModeChanged;
            }
            if (enemySpawner != null)
            {
                enemySpawner.AllEnemiesDefeated -= HandleEncounterCleared;
            }
            if (pauseMenu != null)
            {
                pauseMenu.PausedChanged -= HandlePausedChanged;
            }
            if (player != null)
            {
                player.OnDied -= HandlePlayerDied;
            }
        }

        private void HandleArenaPlaced(Vector2 planeSize, ARArenaTier tier)
        {
            if (activeRoom == null)
            {
                BuildArenaAndPlayer(tier);
            }

            if (touchControlsRoot != null)
            {
                touchControlsRoot.SetActive(true);
            }

            if (player != null && !player.IsDead)
            {
                player.SetInputActive(true);
            }

            if (!encounterActive && activeRoom != null)
            {
                StartEncounter();
            }
        }

        private void HandleReanchorRequested()
        {
            if (touchControlsRoot != null)
            {
                touchControlsRoot.SetActive(false);
            }
            if (player != null)
            {
                player.SetInputActive(false);
            }
        }

        private void HandleManipulationModeChanged(bool adjusting)
        {
            if (touchControlsRoot != null)
            {
                touchControlsRoot.SetActive(!adjusting && anchorRig != null && anchorRig.IsPlaced);
            }

            if (player != null && !player.IsDead)
            {
                bool paused = pauseMenu != null && Time.timeScale <= 0f;
                bool bagOpen = backpack != null && backpack.IsOpen;
                player.SetInputActive(!adjusting && !paused && !bagOpen);
            }
        }

        private void BuildArenaAndPlayer(ARArenaTier tier)
        {
            RoomModule prefab = PickArenaPrefab(tier);
            if (prefab == null || arenaContainer == null)
            {
                Debug.LogError("[ARArenaBootstrap] Thiếu prefab đấu trường hoặc arenaContainer.", this);
                return;
            }

            activeRoom = Instantiate(prefab, Vector3.zero, Quaternion.identity, arenaContainer);
            activeRoom.name = $"AR_Arena_{prefab.name}";
            activeRoom.RefreshSocketsFromChildren();
            activeRoom.ResetAllSocketsToSealed();

            Bounds bounds = activeRoom.GetCurrentWorldBounds();
            float diameter = Mathf.Max(bounds.size.x, bounds.size.z);
            if (anchorRig != null)
            {
                anchorRig.SetArenaWorldDiameter(diameter);
            }

            if (navMeshSurface != null)
            {
                Physics.SyncTransforms();
                navMeshSurface.BuildNavMesh();
            }

            SpawnPlayerInArena(bounds);
        }

        private RoomModule PickArenaPrefab(ARArenaTier tier)
        {
            if (isBossMode && bossArenaPrefab != null) return bossArenaPrefab;
            if (tier == ARArenaTier.Medium && lavaArenaPrefab != null) return lavaArenaPrefab;
            if (tier == ARArenaTier.Large && bossArenaPrefab != null) return bossArenaPrefab;
            return combatArenaPrefab != null ? combatArenaPrefab : bossArenaPrefab;
        }

        private void SpawnPlayerInArena(Bounds bounds)
        {
            if (playerPrefab == null) return;

            Vector3 spawnPos = activeRoom != null && activeRoom.PlayerSpawnPoint != null
                ? activeRoom.PlayerSpawnPoint.position
                : bounds.center + new Vector3(0f, 0f, -Mathf.Min(6f, bounds.extents.z * 0.45f));
            spawnPos.y = activeRoom != null ? activeRoom.transform.position.y : 0f;

            if (NavMesh.SamplePosition(spawnPos, out NavMeshHit navHit, 4f, NavMesh.AllAreas))
            {
                spawnPos = navHit.position;
            }

            player = Instantiate(playerPrefab, spawnPos, Quaternion.identity);
            player.SetSafePoint(spawnPos);
            player.InLockedCombat = true;
            player.OnDied += HandlePlayerDied;

            if (player.Movement != null)
            {
                player.Movement.CameraRelativeMovement = true;
            }

            if (combatHUD != null) combatHUD.SetPlayer(player);
            if (hotbar == null) hotbar = FindAnyObjectByType<HotbarUI>(FindObjectsInactive.Include);
            if (interactButton == null) interactButton = FindAnyObjectByType<InteractButtonUI>(FindObjectsInactive.Include);
            if (backpack == null) backpack = FindAnyObjectByType<BackpackUI>(FindObjectsInactive.Include);

            if (hotbar != null) hotbar.SetPlayer(player);
            if (interactButton != null) interactButton.SetPlayer(player);
            if (backpack != null) backpack.SetPlayer(player);
        }

        public void ToggleEncounterMode()
        {
            isBossMode = !isBossMode;
            if (activeRoom != null)
            {
                RebuildArenaForMode();
            }
        }

        public void RespawnEncounter()
        {
            if (activeRoom == null || !anchorRig.IsPlaced) return;
            if (player != null && player.IsDead)
            {
                Destroy(player.gameObject);
                player = null;
                SpawnPlayerInArena(activeRoom.GetCurrentWorldBounds());
            }
            StartEncounter();
        }

        public void ReturnToMainMenu() => SceneLoader.LoadMainMenu();

        public bool SandboxClearArena()
        {
            if (!IsArenaPlaced || enemySpawner == null || enemySpawner.AliveEnemyCount <= 0)
            {
                return false;
            }

            enemySpawner.KillAllAliveEnemies(player != null ? player.gameObject : null);
            return true;
        }

        public bool SandboxRespawnEncounter()
        {
            if (!IsArenaPlaced || activeRoom == null)
            {
                return false;
            }

            RespawnEncounter();
            return true;
        }

        public void SandboxToggleEncounterMode() => ToggleEncounterMode();

        private void RebuildArenaForMode()
        {
            if (enemySpawner != null) enemySpawner.ClearEnemies();
            encounterActive = false;

            if (player != null)
            {
                player.OnDied -= HandlePlayerDied;
                Destroy(player.gameObject);
                player = null;
            }

            if (activeRoom != null)
            {
                Destroy(activeRoom.gameObject);
                activeRoom = null;
            }

            ARArenaTier tier = anchorRig != null
                ? ARTabletopMath.SelectArenaTier(anchorRig.LargestPlaneSize)
                : ARArenaTier.Large;
            BuildArenaAndPlayer(tier);
            if (anchorRig != null && anchorRig.IsPlaced)
            {
                StartEncounter();
            }
        }

        private void StartEncounter()
        {
            if (enemySpawner == null || activeRoom == null) return;
            encounterActive = true;
            Bounds bounds = activeRoom.GetCurrentWorldBounds();
            float floorY = activeRoom.transform.position.y;

            enemySpawner.ConfigureChallenge(string.Empty, 1, 1, 0);

            if (isBossMode && enemySpawner.SpawnBoss(bounds, floorY, player))
            {
                if (enemySpawner.ActiveBoss != null)
                {
                    activeRoom.GetComponent<BossArenaDressing>()?.Apply(enemySpawner.ActiveBoss.Definition);
                    CombatToast.Show($"Thủ vệ AR: {enemySpawner.ActiveBoss.Definition.Title}");
                }
                return;
            }

            IReadOnlyList<Transform> spawns = activeRoom.EnemySpawnPoints;
            if (spawns == null || spawns.Count == 0)
            {
                spawns = BuildFallbackSpawnPoints(bounds, floorY);
            }
            enemySpawner.SpawnWave(spawns);
            CombatToast.Show("Đợt quái AR đã xuất hiện!");
        }

        private IReadOnlyList<Transform> BuildFallbackSpawnPoints(Bounds bounds, float floorY)
        {
            if (fallbackSpawnPoints.Count == 0)
            {
                Vector3[] offsets =
                {
                    new Vector3(-4.5f, 0f, 4.5f),
                    new Vector3(4.5f, 0f, 4.5f),
                    new Vector3(-4.5f, 0f, 0.5f),
                    new Vector3(4.5f, 0f, 0.5f)
                };
                for (int i = 0; i < offsets.Length; i++)
                {
                    var go = new GameObject($"AR_FallbackSpawn_{i}");
                    go.transform.SetParent(arenaContainer, false);
                    Vector3 p = bounds.center + offsets[i];
                    p.y = floorY;
                    if (NavMesh.SamplePosition(p, out NavMeshHit hit, 3f, NavMesh.AllAreas)) p = hit.position;
                    go.transform.position = p;
                    fallbackSpawnPoints.Add(go.transform);
                }
            }
            return fallbackSpawnPoints;
        }

        private void HandleEncounterCleared()
        {
            encounterActive = false;
            RunState.AddCoins(30);
            CombatToast.Show("Đã dọn sạch đấu trường AR (+30 xu)! Bấm Làm mới hoặc Đổi Boss/Quái.");
        }

        private void HandlePlayerDied(IDamageable _)
        {
            encounterActive = false;
            if (touchControlsRoot != null) touchControlsRoot.SetActive(false);
            if (resultScreen != null) resultScreen.ShowDefeat();
            else CombatToast.Show("Bạn đã ngã xuống! Bấm Chơi lại hoặc Menu.");
        }

        private void HandlePausedChanged(bool paused)
        {
            if (player != null && !player.IsDead && !(backpack != null && backpack.IsOpen))
            {
                player.SetInputActive(!paused);
            }
        }
    }
}
