using System;
using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Enemies;
using LightSouls.Combat.UI;
using LightSouls.Common;
using LightSouls.Common.Localization;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.UI;

namespace LightSouls.Game.Gameplay
{
    public enum RoomObjectiveKind
    {
        None = 0,
        ImmortalObelisk = 1,
        ProtectBrazier = 2,
        GreedChallenge = 3
    }

    public enum RoomObjectiveStatus
    {
        Inactive = 0,
        Active = 1,
        Succeeded = 2,
        Failed = 3
    }

    /// <summary>
    /// Pure C# state tracker for a single room's dynamic objective.
    /// Guarantees room clear is never soft-locked when an objective fails or expires.
    /// </summary>
    public sealed class RoomObjectiveSession
    {
        public const float BrazierDurationSeconds = 25f;
        public const float GreedDurationSeconds = 18f;
        public const int ObeliskBonusCoins = 25;
        public const int BrazierBonusCoins = 30;
        public const int GreedBonusCoins = 35;

        public RoomObjectiveKind Kind { get; private set; }
        public RoomObjectiveStatus Status { get; private set; }
        public float RemainingSeconds { get; private set; }
        public bool ObeliskShieldActive { get; private set; }
        public int RewardCoins { get; private set; }

        public void Start(RoomObjectiveKind kind)
        {
            Reset();
            if (kind == RoomObjectiveKind.None)
            {
                return;
            }

            Kind = kind;
            Status = RoomObjectiveStatus.Active;
            switch (kind)
            {
                case RoomObjectiveKind.ImmortalObelisk:
                    ObeliskShieldActive = true;
                    RewardCoins = ObeliskBonusCoins;
                    break;
                case RoomObjectiveKind.ProtectBrazier:
                    RemainingSeconds = BrazierDurationSeconds;
                    RewardCoins = BrazierBonusCoins;
                    break;
                case RoomObjectiveKind.GreedChallenge:
                    RemainingSeconds = GreedDurationSeconds;
                    RewardCoins = GreedBonusCoins;
                    break;
            }
        }

        public void Tick(float deltaTime)
        {
            if (Status != RoomObjectiveStatus.Active || deltaTime <= 0f)
            {
                return;
            }

            if (Kind == RoomObjectiveKind.ProtectBrazier)
            {
                RemainingSeconds = Mathf.Max(0f, RemainingSeconds - deltaTime);
                if (RemainingSeconds <= 0f)
                {
                    Status = RoomObjectiveStatus.Succeeded;
                }
            }
            else if (Kind == RoomObjectiveKind.GreedChallenge)
            {
                RemainingSeconds = Mathf.Max(0f, RemainingSeconds - deltaTime);
                if (RemainingSeconds <= 0f)
                {
                    Status = RoomObjectiveStatus.Failed;
                }
            }
        }

        public void NotifyObeliskDestroyed()
        {
            if (Kind != RoomObjectiveKind.ImmortalObelisk)
            {
                return;
            }

            ObeliskShieldActive = false;
            if (Status == RoomObjectiveStatus.Active)
            {
                Status = RoomObjectiveStatus.Succeeded;
            }
        }

        public void NotifyBrazierDestroyed()
        {
            if (Kind != RoomObjectiveKind.ProtectBrazier)
            {
                return;
            }

            if (Status == RoomObjectiveStatus.Active)
            {
                Status = RoomObjectiveStatus.Failed;
            }
        }

        public void NotifyRoomCleared()
        {
            if (Status != RoomObjectiveStatus.Active)
            {
                return;
            }

            ObeliskShieldActive = false;
            if (Kind == RoomObjectiveKind.GreedChallenge)
            {
                Status = RemainingSeconds > 0f ? RoomObjectiveStatus.Succeeded : RoomObjectiveStatus.Failed;
            }
            else if (Kind == RoomObjectiveKind.ProtectBrazier || Kind == RoomObjectiveKind.ImmortalObelisk)
            {
                Status = RoomObjectiveStatus.Succeeded;
            }
        }

        public void Reset()
        {
            Kind = RoomObjectiveKind.None;
            Status = RoomObjectiveStatus.Inactive;
            RemainingSeconds = 0f;
            ObeliskShieldActive = false;
            RewardCoins = 0;
        }
    }

    /// <summary>
    /// Spawns and drives optional room objectives without coupling to MapGeneration types.
    /// </summary>
    public sealed class DynamicRoomObjectiveController : MonoBehaviour
    {
        public const float ObeliskDamageReduction = 0.75f;
        public const float ObeliskMaxHealth = 60f;
        public const float BrazierMaxHealth = 100f;
        public const float BonusHealAmount = 15f;

        private readonly RoomObjectiveSession _session = new RoomObjectiveSession();
        private readonly Dictionary<EnemyBase, float> _savedEnemyDr = new Dictionary<EnemyBase, float>();

        private PlayerController _player;
        private GameObject _spawnedProp;
        private HealthComponent _propHealth;
        private Action<IDamageable> _propDiedHandler;

        private Canvas _bannerCanvas;
        private Text _bannerText;
        private float _lastDisplayedSecond = -1f;
        private RoomObjectiveStatus _lastShownStatus = RoomObjectiveStatus.Inactive;

        public RoomObjectiveSession Session => _session;

        public static RoomObjectiveKind RollObjective(int dungeonSeed, int roomIndex, bool isNormalCombatRoom)
        {
            if (!isNormalCombatRoom)
            {
                return RoomObjectiveKind.None;
            }

            int seed = dungeonSeed ^ (roomIndex * 7919) ^ unchecked((int)0x9E3779B9);
            var rng = new System.Random(seed);
            if (rng.NextDouble() >= 0.38)
            {
                return RoomObjectiveKind.None;
            }

            int pick = rng.Next(0, 3);
            return pick switch
            {
                0 => RoomObjectiveKind.ImmortalObelisk,
                1 => RoomObjectiveKind.ProtectBrazier,
                _ => RoomObjectiveKind.GreedChallenge
            };
        }

        public RoomObjectiveKind BeginForRoom(
            Bounds roomBounds,
            float floorY,
            int dungeonSeed,
            int roomIndex,
            bool isNormalCombatRoom,
            PlayerController player)
        {
            CancelObjective();
            _player = player;

            RoomObjectiveKind kind = RollObjective(dungeonSeed, roomIndex, isNormalCombatRoom);
            if (kind == RoomObjectiveKind.None)
            {
                return RoomObjectiveKind.None;
            }

            _session.Start(kind);
            _lastDisplayedSecond = -1f;
            _lastShownStatus = _session.Status;

            if (kind == RoomObjectiveKind.ImmortalObelisk)
            {
                SpawnProp(roomBounds, floorY, isObelisk: true);
            }
            else if (kind == RoomObjectiveKind.ProtectBrazier)
            {
                SpawnProp(roomBounds, floorY, isObelisk: false);
            }

            UpdateBanner();
            return kind;
        }

        public void AttachEnemies(IEnumerable<EnemyBase> enemies)
        {
            if (enemies == null || _session.Kind != RoomObjectiveKind.ImmortalObelisk || !_session.ObeliskShieldActive)
            {
                return;
            }

            foreach (EnemyBase enemy in enemies)
            {
                if (enemy == null || enemy.IsDead || _savedEnemyDr.ContainsKey(enemy))
                {
                    continue;
                }

                HealthComponent health = enemy.GetComponent<HealthComponent>();
                if (health == null)
                {
                    continue;
                }

                _savedEnemyDr[enemy] = health.DamageReduction;
                health.DamageReduction = Mathf.Max(health.DamageReduction, ObeliskDamageReduction);
            }
        }

        public void CompleteRoomClear()
        {
            if (_session.Kind == RoomObjectiveKind.None)
            {
                return;
            }

            _session.NotifyRoomCleared();
            RestoreEnemyDamageReduction();

            if (_session.Status == RoomObjectiveStatus.Succeeded)
            {
                RunState.AddCoins(_session.RewardCoins);
                if (_player != null && !_player.IsDead)
                {
                    HealthComponent playerHealth = _player.GetComponent<HealthComponent>();
                    if (playerHealth != null)
                    {
                        playerHealth.Heal(BonusHealAmount);
                    }
                }
                CombatToast.Show(LocalizationService.Get("objective.succeeded", "Hoàn thành mục tiêu phụ!"));
            }
            else if (_session.Status == RoomObjectiveStatus.Failed)
            {
                CombatToast.Show(LocalizationService.Get("objective.failed", "Thất bại mục tiêu phụ."));
            }

            CleanupProp();
            HideBanner();
            _session.Reset();
        }

        public void CancelObjective()
        {
            RestoreEnemyDamageReduction();
            CleanupProp();
            HideBanner();
            _session.Reset();
        }

        private void Update()
        {
            if (_session.Kind == RoomObjectiveKind.None)
            {
                return;
            }

            if (_session.Status == RoomObjectiveStatus.Active)
            {
                _session.Tick(Time.deltaTime);
            }

            if (_session.Status != _lastShownStatus)
            {
                _lastShownStatus = _session.Status;
                if (_session.Status == RoomObjectiveStatus.Succeeded)
                {
                    CombatToast.Show(LocalizationService.Get("objective.succeeded", "Hoàn thành mục tiêu phụ!"));
                }
                else if (_session.Status == RoomObjectiveStatus.Failed)
                {
                    CombatToast.Show(LocalizationService.Get("objective.failed", "Thất bại mục tiêu phụ."));
                }
                UpdateBanner();
            }
            else if (_session.Status == RoomObjectiveStatus.Active &&
                     (_session.Kind == RoomObjectiveKind.ProtectBrazier || _session.Kind == RoomObjectiveKind.GreedChallenge))
            {
                float sec = Mathf.Ceil(_session.RemainingSeconds);
                if (!Mathf.Approximately(sec, _lastDisplayedSecond))
                {
                    _lastDisplayedSecond = sec;
                    UpdateBanner();
                }
            }
        }

        private void OnDestroy()
        {
            CancelObjective();
        }

        private void SpawnProp(Bounds roomBounds, float floorY, bool isObelisk)
        {
            Vector3 desired = new Vector3(roomBounds.center.x, floorY, roomBounds.center.z);
            if (NavMesh.SamplePosition(desired, out NavMeshHit hit, 3.5f, NavMesh.AllAreas))
            {
                desired = hit.position;
            }

            var go = new GameObject(isObelisk ? "Objective_ImmortalObelisk" : "Objective_SacredBrazier");
            go.transform.position = desired;
            go.layer = isObelisk ? 7 : 0; // Obelisk on Enemy layer so player attacks can hit it.

            var col = go.AddComponent<CapsuleCollider>();
            col.radius = 0.65f;
            col.height = isObelisk ? 2.6f : 1.5f;
            col.center = Vector3.up * (col.height * 0.5f);

            GameObject visual = GameObject.CreatePrimitive(isObelisk ? PrimitiveType.Cube : PrimitiveType.Cylinder);
            visual.name = "Mesh";
            visual.transform.SetParent(go.transform, false);
            visual.transform.localPosition = Vector3.up * (isObelisk ? 1.3f : 0.7f);
            visual.transform.localScale = isObelisk ? new Vector3(0.85f, 2.6f, 0.85f) : new Vector3(1.1f, 0.7f, 1.1f);
            Collider meshCol = visual.GetComponent<Collider>();
            if (meshCol != null)
            {
                meshCol.enabled = false;
                Destroy(meshCol);
            }
            Renderer r = visual.GetComponent<Renderer>();
            r.material.color = isObelisk
                ? new Color(0.55f, 0.25f, 0.86f, 1f)
                : new Color(0.95f, 0.68f, 0.24f, 1f);

            HealthComponent health = go.AddComponent<HealthComponent>();
            float scale = (isObelisk ? ObeliskMaxHealth : BrazierMaxHealth) / Mathf.Max(1f, health.MaxHealth);
            health.ScaleMaximum(scale);
            health.ResetHealth();

            _spawnedProp = go;
            _propHealth = health;
            _propDiedHandler = isObelisk ? (Action<IDamageable>)HandleObeliskDied : HandleBrazierDied;
            health.Died += _propDiedHandler;

            VfxFactory.Aura(
                go.transform,
                isObelisk ? new Color(0.68f, 0.35f, 1f, 0.85f) : new Color(1f, 0.72f, 0.22f, 0.85f),
                12f,
                0.6f,
                Vector3.up * 1.4f,
                0.18f,
                0.9f,
                isObelisk ? "VFX_Obelisk" : "VFX_Brazier");
        }

        private void HandleObeliskDied(IDamageable _)
        {
            _session.NotifyObeliskDestroyed();
            RestoreEnemyDamageReduction();
            VfxFactory.Burst(_spawnedProp != null ? _spawnedProp.transform.position + Vector3.up * 1.2f : Vector3.zero,
                new Color(0.75f, 0.45f, 1f, 1f), 20, 4.5f, 0.22f, 0.5f, 0.3f);
            CleanupProp();
            UpdateBanner();
        }

        private void HandleBrazierDied(IDamageable _)
        {
            _session.NotifyBrazierDestroyed();
            VfxFactory.Burst(_spawnedProp != null ? _spawnedProp.transform.position + Vector3.up * 0.8f : Vector3.zero,
                new Color(0.95f, 0.35f, 0.18f, 1f), 18, 4f, 0.22f, 0.5f, 0.3f);
            CleanupProp();
            UpdateBanner();
        }

        private void RestoreEnemyDamageReduction()
        {
            foreach (KeyValuePair<EnemyBase, float> pair in _savedEnemyDr)
            {
                if (pair.Key != null)
                {
                    HealthComponent health = pair.Key.GetComponent<HealthComponent>();
                    if (health != null)
                    {
                        health.DamageReduction = pair.Value;
                    }
                }
            }
            _savedEnemyDr.Clear();
        }

        private void CleanupProp()
        {
            if (_propHealth != null && _propDiedHandler != null)
            {
                _propHealth.Died -= _propDiedHandler;
            }
            _propHealth = null;
            _propDiedHandler = null;

            if (_spawnedProp != null)
            {
                Destroy(_spawnedProp);
                _spawnedProp = null;
            }
        }

        private void UpdateBanner()
        {
            if (_session.Kind == RoomObjectiveKind.None)
            {
                HideBanner();
                return;
            }

            EnsureBannerBuilt();
            string label;
            switch (_session.Kind)
            {
                case RoomObjectiveKind.ImmortalObelisk:
                    label = LocalizationService.Get("objective.obelisk.title", "Phá Hủy Bia Bất Tử");
                    break;
                case RoomObjectiveKind.ProtectBrazier:
                    label = LocalizationService.Get("objective.brazier.title", "Bảo Vệ Lò Lửa Thánh") +
                            $" ({Mathf.CeilToInt(_session.RemainingSeconds)}s)";
                    break;
                case RoomObjectiveKind.GreedChallenge:
                    label = LocalizationService.Get("objective.greed.title", "Thử Thách Tham Lam") +
                            $" ({Mathf.CeilToInt(_session.RemainingSeconds)}s)";
                    break;
                default:
                    label = string.Empty;
                    break;
            }

            if (_session.Status == RoomObjectiveStatus.Succeeded)
            {
                label = LocalizationService.Get("objective.succeeded", "Hoàn thành mục tiêu phụ!");
                _bannerText.color = new Color(0.48f, 0.94f, 0.65f, 1f);
            }
            else if (_session.Status == RoomObjectiveStatus.Failed)
            {
                label = LocalizationService.Get("objective.failed", "Thất bại mục tiêu phụ.");
                _bannerText.color = new Color(0.95f, 0.44f, 0.42f, 1f);
            }
            else
            {
                _bannerText.color = DarkFantasyTheme.Gold;
            }

            _bannerText.text = label;
            _bannerCanvas.enabled = true;
        }

        private void HideBanner()
        {
            if (_bannerCanvas != null)
            {
                _bannerCanvas.enabled = false;
            }
        }

        private void EnsureBannerBuilt()
        {
            if (_bannerCanvas != null)
            {
                return;
            }

            var canvasGo = new GameObject("RoomObjectiveBanner", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(CanvasGroup));
            canvasGo.transform.SetParent(transform, false);
            _bannerCanvas = canvasGo.GetComponent<Canvas>();
            _bannerCanvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _bannerCanvas.sortingOrder = 1150;

            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            var group = canvasGo.GetComponent<CanvasGroup>();
            group.blocksRaycasts = false;
            group.interactable = false;

            var bgGo = new GameObject("Background", typeof(RectTransform), typeof(Image));
            bgGo.transform.SetParent(canvasGo.transform, false);
            var bgRect = (RectTransform)bgGo.transform;
            bgRect.anchorMin = new Vector2(0.5f, 1f);
            bgRect.anchorMax = new Vector2(0.5f, 1f);
            bgRect.pivot = new Vector2(0.5f, 1f);
            bgRect.anchoredPosition = new Vector2(0f, -132f);
            bgRect.sizeDelta = new Vector2(560f, 54f);
            var bg = bgGo.GetComponent<Image>();
            DarkFantasyTheme.FramePanel(bg, new Color(0.9f, 0.9f, 0.95f, 0.88f));
            bg.raycastTarget = false;

            var textGo = new GameObject("Text", typeof(RectTransform), typeof(Text));
            textGo.transform.SetParent(bgGo.transform, false);
            var textRect = (RectTransform)textGo.transform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = new Vector2(18f, 0f);
            textRect.offsetMax = new Vector2(-18f, 0f);
            _bannerText = textGo.GetComponent<Text>();
            _bannerText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _bannerText.fontSize = 24;
            _bannerText.fontStyle = FontStyle.Bold;
            _bannerText.alignment = TextAnchor.MiddleCenter;
            _bannerText.color = DarkFantasyTheme.Gold;
            _bannerText.raycastTarget = false;
        }
    }
}
