using System;
using System.Text;
using LightSouls.Combat.Director;
using LightSouls.Combat.Runes;
using LightSouls.Combat.UI;
using LightSouls.Game.Replay;
using UnityEngine;
using UnityEngine.UI;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace LightSouls.Game
{
    /// <summary>
    /// Lightweight pitch/judge telemetry overlay toggled by F9 (off by default).
    /// Lazily allocates its Canvas on first reveal and refreshes at 4 Hz using a reused StringBuilder.
    /// </summary>
    public sealed class PitchTelemetryOverlay : MonoBehaviour
    {
        private const float RefreshIntervalSeconds = 0.25f;
        private static PitchTelemetryOverlay instance;

        private readonly StringBuilder _buffer = new StringBuilder(384);
        private Canvas _canvas;
        private Text _bodyText;
        private bool _isVisible;
        private float _accumTime;
        private int _accumFrames;
        private float _lastFps;
        private float _lastFrameMs;
        private CombatDirector _cachedDirector;

        public static PitchTelemetryOverlay Instance => instance;
        public bool IsVisible => _isVisible;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureInstance()
        {
            if (instance != null || Application.isBatchMode)
            {
                return;
            }

            var host = new GameObject("UI_PitchTelemetryOverlay");
            instance = host.AddComponent<PitchTelemetryOverlay>();
            DontDestroyOnLoad(host);
        }

        private void Awake()
        {
            if (instance != null && instance != this)
            {
                Destroy(gameObject);
                return;
            }

            instance = this;
            DontDestroyOnLoad(gameObject);
        }

        private void OnDestroy()
        {
            if (instance == this)
            {
                instance = null;
            }
        }

        public void Toggle()
        {
            SetVisible(!_isVisible);
        }

        public void SetVisible(bool visible)
        {
            _isVisible = visible;
            if (visible)
            {
                EnsureOverlayBuilt();
                _canvas.enabled = true;
                RefreshDisplay();
            }
            else if (_canvas != null)
            {
                _canvas.enabled = false;
            }
        }

        private void Update()
        {
            if (WasToggleKeyPressed())
            {
                Toggle();
            }

            if (!_isVisible)
            {
                return;
            }

            float dt = Time.unscaledDeltaTime;
            _accumTime += dt;
            _accumFrames++;

            if (_accumTime >= RefreshIntervalSeconds)
            {
                _lastFps = _accumFrames / Mathf.Max(0.0001f, _accumTime);
                _lastFrameMs = (_accumTime / Mathf.Max(1, _accumFrames)) * 1000f;
                _accumTime = 0f;
                _accumFrames = 0;
                RefreshDisplay();
            }
        }

        private static bool WasToggleKeyPressed()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.f9Key.wasPressedThisFrame;
#elif ENABLE_LEGACY_INPUT_MANAGER
            return Input.GetKeyDown(KeyCode.F9);
#else
            return false;
#endif
        }

        private void EnsureOverlayBuilt()
        {
            if (_canvas != null)
            {
                return;
            }

            var canvasGo = new GameObject("PitchTelemetryCanvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
            canvasGo.transform.SetParent(transform, false);
            _canvas = canvasGo.GetComponent<Canvas>();
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.sortingOrder = 32700;

            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);

            var panelGo = new GameObject("TelemetryPanel", typeof(RectTransform), typeof(Image));
            panelGo.transform.SetParent(canvasGo.transform, false);
            var panelRect = (RectTransform)panelGo.transform;
            panelRect.anchorMin = new Vector2(0f, 1f);
            panelRect.anchorMax = new Vector2(0f, 1f);
            panelRect.pivot = new Vector2(0f, 1f);
            panelRect.anchoredPosition = new Vector2(18f, -18f);
            panelRect.sizeDelta = new Vector2(460f, 168f);

            var panelImage = panelGo.GetComponent<Image>();
            panelImage.color = new Color(0.04f, 0.06f, 0.09f, 0.84f);
            panelImage.raycastTarget = false;

            var textGo = new GameObject("TelemetryText", typeof(RectTransform), typeof(Text));
            textGo.transform.SetParent(panelGo.transform, false);
            var textRect = (RectTransform)textGo.transform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = new Vector2(14f, 10f);
            textRect.offsetMax = new Vector2(-14f, -10f);

            _bodyText = textGo.GetComponent<Text>();
            _bodyText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _bodyText.fontSize = 19;
            _bodyText.lineSpacing = 1.25f;
            _bodyText.alignment = TextAnchor.UpperLeft;
            _bodyText.color = new Color(0.84f, 0.96f, 0.94f, 1f);
            _bodyText.raycastTarget = false;
            _bodyText.supportRichText = false;
        }

        private void RefreshDisplay()
        {
            if (_bodyText == null)
            {
                return;
            }

            RuneCastingHud hud = RuneCastingHud.ActiveInstance;
            bool hasRuneMatch = hud != null && hud.LastMatch.Milliseconds > 0f;
            float runeMs = hud != null ? hud.LastMatch.Milliseconds : 0f;
            string runeStatus = hud != null ? hud.LastMatch.Status.ToString() : "Idle";
            bool openSetActive = hud != null && hud.OpenSetProfileActive;

            if (_cachedDirector == null)
            {
                _cachedDirector = CombatDirector.FindActive();
            }

            bool hasDirector = _cachedDirector != null;
            int usedTokens = hasDirector ? _cachedDirector.UsedTokenBudget : 0;
            int maxTokens = hasDirector && _cachedDirector.Config != null ? _cachedDirector.Config.MaxTokenBudget : 0;
            int registeredEnemies = hasDirector ? _cachedDirector.RegisteredCount : 0;

            DailyRunSessionController daily = DailyRunSessionController.ActiveInstance;
            string utcDay;
            int seed;
            string hashPrefix;
            int pendingQueue;

            if (daily != null && (daily.IsActive || !string.IsNullOrEmpty(daily.LastFinalDigest)))
            {
                utcDay = daily.IsActive ? daily.ActiveSession.UtcDay : DailySeedProvider.FormatUtcDay(DateTime.UtcNow);
                seed = daily.IsActive ? daily.ActiveSession.Seed : DailySeedProvider.DeriveDailySeed(utcDay);
                hashPrefix = daily.LastHashPrefix;
                pendingQueue = daily.PendingQueueCount;
            }
            else
            {
                utcDay = DailySeedProvider.FormatUtcDay(DateTime.UtcNow);
                seed = DailySeedProvider.DeriveDailySeed(utcDay);
                string genesis = RunReplayLog.ComputeGenesisHash(RunReplayLog.CurrentFormatVersion, utcDay, seed);
                hashPrefix = genesis.Length > 12 ? genesis.Substring(0, 12) : genesis;
                pendingQueue = daily != null ? daily.PendingQueueCount : 0;
            }

            FormatTelemetry(
                _buffer,
                _lastFps,
                _lastFrameMs,
                hasRuneMatch,
                runeMs,
                runeStatus,
                openSetActive,
                hasDirector,
                usedTokens,
                maxTokens,
                registeredEnemies,
                utcDay,
                seed,
                hashPrefix,
                pendingQueue);

            _bodyText.text = _buffer.ToString();
        }

        public static string FormatTelemetry(
            StringBuilder sb,
            float fps,
            float frameMs,
            bool hasRuneMatch,
            float runeMs,
            string runeStatus,
            bool openSetActive,
            bool hasDirector,
            int usedTokens,
            int maxTokens,
            int registeredEnemies,
            string dailyUtcDay,
            int dailySeed,
            string hashPrefix,
            int pendingDailyQueue)
        {
            if (sb == null)
            {
                sb = new StringBuilder(384);
            }
            else
            {
                sb.Clear();
            }

            sb.Append("LIGHT SOULS PITCH TELEMETRY [F9]\n");
            sb.Append("FPS: ").Append(fps.ToString("F1")).Append(" (").Append(frameMs.ToString("F1")).Append(" ms)\n");

            sb.Append("Sentis: ");
            if (hasRuneMatch)
            {
                sb.Append(runeMs.ToString("F1")).Append(" ms · ").Append(runeStatus ?? "Unknown");
            }
            else
            {
                sb.Append("ready · ").Append(runeStatus ?? "Idle");
            }
            sb.Append(" · OOD: ").Append(openSetActive ? "LSOO ON" : "OFF").Append('\n');

            sb.Append("Director: ");
            if (hasDirector)
            {
                sb.Append("tokens ").Append(usedTokens).Append('/').Append(maxTokens)
                  .Append(" · agents ").Append(registeredEnemies);
            }
            else
            {
                sb.Append("idle (no active room)");
            }
            sb.Append('\n');

            sb.Append("Daily: ").Append(dailyUtcDay ?? "-").Append(" · seed ").Append(dailySeed).Append('\n');
            sb.Append("Hash: ").Append(string.IsNullOrEmpty(hashPrefix) ? "-" : hashPrefix)
              .Append(" · queue ").Append(pendingDailyQueue);

            return sb.ToString();
        }
    }
}
