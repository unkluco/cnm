using LightSouls.Common;
using UnityEngine;

namespace LightSouls.Game.Replay
{
    /// <summary>
    /// Plays back a delta-compressed Soul Echo ghost along its interpolated path with a translucent
    /// spectral silhouette and glowing rune-cast ribbon. Zero GC allocation during Advance/Update.
    /// </summary>
    public sealed class SoulEchoGhostPlayer : MonoBehaviour
    {
        private const int TrailSegments = 24;
        private const float RuneGlowDuration = 0.65f;

        [SerializeField] private float floorY;
        [SerializeField] private float bodyHeight = 1.6f;

        private SoulEchoTrack _track;
        private int _kfCursor;
        private int _evCursor;
        private float _playbackTime;
        private bool _isPlaying;
        private float _runeGlowRemaining;
        private Vector3 _currentPosition;
        private float _currentYaw;

        private GameObject _visualRoot;
        private LineRenderer _runeRing;
        private readonly Vector3[] _ringPoints = new Vector3[TrailSegments];
        private Material _ghostMaterial;
        private Material _ringMaterial;

        public bool IsLoaded => _track != null && _track.KeyframeCount > 0;
        public bool IsPlaying => _isPlaying;
        public bool IsVisualVisible => _visualRoot != null && _visualRoot.activeSelf;
        public float PlaybackTime => _playbackTime;
        public Vector3 CurrentPosition => _currentPosition;
        public float CurrentYaw => _currentYaw;
        public int EmittedRuneEventCount { get; private set; }
        public byte LastEmittedGlyphId { get; private set; } = 255;

        private void Awake()
        {
            GameSettings.Changed -= HandleSettingsChanged;
            GameSettings.Changed += HandleSettingsChanged;
            EnsureVisuals();
            ApplyVisibility();
        }

        private void OnEnable()
        {
            GameSettings.Changed -= HandleSettingsChanged;
            GameSettings.Changed += HandleSettingsChanged;
            ApplyVisibility();
        }

        private void OnDisable()
        {
            GameSettings.Changed -= HandleSettingsChanged;
        }

        private void OnDestroy()
        {
            GameSettings.Changed -= HandleSettingsChanged;
            if (_ghostMaterial != null)
            {
                SafeDestroy(_ghostMaterial);
                _ghostMaterial = null;
            }
            if (_ringMaterial != null)
            {
                SafeDestroy(_ringMaterial);
                _ringMaterial = null;
            }
        }

        private void Update()
        {
            if (!_isPlaying)
            {
                return;
            }

            Advance(Time.deltaTime);
        }

        public bool LoadPayload(byte[] payload, out string error)
        {
            EnsureSubscribed();
            if (_track == null)
            {
                _track = new SoulEchoTrack(64, 16);
            }

            if (!SoulEchoCodec.TryDecodeInto(payload, _track, out error))
            {
                _isPlaying = false;
                ApplyVisibility();
                return false;
            }

            ResetCursors();
            ApplyVisibility();
            return true;
        }

        public bool LoadTrack(SoulEchoTrack track)
        {
            EnsureSubscribed();
            if (track == null || track.KeyframeCount <= 0)
            {
                _track = null;
                _isPlaying = false;
                ApplyVisibility();
                return false;
            }

            _track = track;
            ResetCursors();
            ApplyVisibility();
            return true;
        }

        public void StartPlayback(float explicitFloorY = 0f)
        {
            if (!IsLoaded)
            {
                return;
            }

            floorY = explicitFloorY;
            ResetCursors();
            _isPlaying = true;
            SampleCurrentFrame(0f);
            ApplyVisibility();
        }

        public void StopPlayback()
        {
            _isPlaying = false;
            _runeGlowRemaining = 0f;
            if (_runeRing != null)
            {
                _runeRing.enabled = false;
            }
            ApplyVisibility();
        }

        public void Seek(float timeSeconds)
        {
            if (!IsLoaded)
            {
                return;
            }

            float clamped = Mathf.Clamp(timeSeconds, 0f, _track.TotalDurationSeconds);
            _playbackTime = clamped;
            _evCursor = _track.FindEventCursor(clamped);
            SampleCurrentFrame(0f);
        }

        public void Advance(float deltaTime)
        {
            if (!_isPlaying || !IsLoaded || deltaTime < 0f)
            {
                return;
            }

            _playbackTime += deltaTime;
            SampleCurrentFrame(deltaTime);

            if (_playbackTime >= _track.TotalDurationSeconds && _evCursor >= _track.EventCount)
            {
                _isPlaying = false;
            }
        }

        private void ResetCursors()
        {
            _kfCursor = 0;
            _evCursor = 0;
            _playbackTime = 0f;
            _runeGlowRemaining = 0f;
            EmittedRuneEventCount = 0;
            LastEmittedGlyphId = 255;
        }

        private void SampleCurrentFrame(float deltaTime)
        {
            if (_track.SampleAt(_playbackTime, ref _kfCursor, out Vector3 sampledPos, out float yaw))
            {
                sampledPos.y = floorY;
                _currentPosition = sampledPos;
                _currentYaw = yaw;
                transform.position = sampledPos;
                transform.rotation = Quaternion.Euler(0f, yaw, 0f);
            }

            while (_track.TryDequeueEvent(_playbackTime, ref _evCursor, out SoulEchoEvent ev))
            {
                if (ev.Kind == SoulEchoEventKind.RuneCast || ev.Kind == SoulEchoEventKind.PerfectInkCast)
                {
                    EmittedRuneEventCount++;
                    LastEmittedGlyphId = ev.GlyphId;
                    _runeGlowRemaining = RuneGlowDuration;
                    UpdateRuneRing(ev.Kind == SoulEchoEventKind.PerfectInkCast);
                }
            }

            if (_runeGlowRemaining > 0f)
            {
                _runeGlowRemaining = Mathf.Max(0f, _runeGlowRemaining - deltaTime);
                if (_runeRing != null)
                {
                    _runeRing.enabled = GameSettings.SoulEchoGhostEnabled && _runeGlowRemaining > 0f;
                    if (_runeRing.enabled)
                    {
                        UpdateRuneRingPositions(0.8f + (1f - _runeGlowRemaining / RuneGlowDuration) * 0.9f);
                    }
                }
            }
        }

        private void EnsureSubscribed()
        {
            GameSettings.Changed -= HandleSettingsChanged;
            GameSettings.Changed += HandleSettingsChanged;
        }

        private void HandleSettingsChanged()
        {
            if (this == null)
            {
                GameSettings.Changed -= HandleSettingsChanged;
                return;
            }
            ApplyVisibility();
        }

        private void ApplyVisibility()
        {
            EnsureVisuals();
            bool shouldShow = GameSettings.SoulEchoGhostEnabled && IsLoaded;
            if (_visualRoot != null)
            {
                _visualRoot.SetActive(shouldShow);
            }
            if (_runeRing != null && !shouldShow)
            {
                _runeRing.enabled = false;
            }
        }

        private void EnsureVisuals()
        {
            if (_visualRoot != null)
            {
                return;
            }

            _visualRoot = new GameObject("SpectralEchoVisual");
            _visualRoot.transform.SetParent(transform, false);

            GameObject body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            body.name = "EchoBody";
            body.transform.SetParent(_visualRoot.transform, false);
            body.transform.localPosition = new Vector3(0f, bodyHeight * 0.5f, 0f);
            body.transform.localScale = new Vector3(0.55f, bodyHeight * 0.45f, 0.55f);

            Collider bodyCol = body.GetComponent<Collider>();
            if (bodyCol != null)
            {
                bodyCol.enabled = false;
                SafeDestroy(bodyCol);
            }

            Shader shader = Shader.Find("Sprites/Default");
            if (shader == null)
            {
                shader = Shader.Find("Standard");
            }

            _ghostMaterial = new Material(shader);
            _ghostMaterial.color = new Color(0.45f, 0.88f, 1.0f, 0.36f);
            Renderer bodyRenderer = body.GetComponent<Renderer>();
            if (bodyRenderer != null)
            {
                bodyRenderer.sharedMaterial = _ghostMaterial;
                bodyRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                bodyRenderer.receiveShadows = false;
            }

            GameObject ringGo = new GameObject("EchoRuneRing");
            ringGo.transform.SetParent(_visualRoot.transform, false);
            ringGo.transform.localPosition = new Vector3(0f, 0.15f, 0f);
            _runeRing = ringGo.AddComponent<LineRenderer>();
            _runeRing.useWorldSpace = false;
            _runeRing.loop = true;
            _runeRing.positionCount = TrailSegments;
            _runeRing.startWidth = 0.08f;
            _runeRing.endWidth = 0.08f;
            _ringMaterial = new Material(shader);
            _ringMaterial.color = new Color(0.45f, 0.96f, 1.0f, 0.9f);
            _runeRing.sharedMaterial = _ringMaterial;
            _runeRing.enabled = false;
            UpdateRuneRingPositions(0.8f);
        }

        private static void SafeDestroy(Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        private void UpdateRuneRing(bool isPerfectInk)
        {
            if (_runeRing == null || _ringMaterial == null)
            {
                return;
            }

            _ringMaterial.color = isPerfectInk
                ? new Color(1.0f, 0.86f, 0.35f, 0.95f)
                : new Color(0.45f, 0.96f, 1.0f, 0.9f);
            _runeRing.enabled = GameSettings.SoulEchoGhostEnabled;
            UpdateRuneRingPositions(0.85f);
        }

        private void UpdateRuneRingPositions(float radius)
        {
            if (_runeRing == null)
            {
                return;
            }

            float step = (Mathf.PI * 2f) / TrailSegments;
            for (int i = 0; i < TrailSegments; i++)
            {
                float angle = i * step;
                _ringPoints[i] = new Vector3(Mathf.Cos(angle) * radius, 0f, Mathf.Sin(angle) * radius);
            }
            _runeRing.SetPositions(_ringPoints);
        }
    }
}
