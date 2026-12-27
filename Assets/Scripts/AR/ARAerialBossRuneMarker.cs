using LightSouls.Combat.Bosses;
using LightSouls.Combat.Runes;
using LightSouls.Common;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace LightSouls.AR
{
    /// <summary>Floating billboarded 3D rune quad above a boss during Rune Clash windows in AR Arena.</summary>
    public sealed class ARAerialBossRuneMarker : MonoBehaviour
    {
        private const float HeightPadding = 1.35f;
        private const float BaseSize = 1.45f;
        private const float BobAmplitude = 0.14f;
        private const float BobSpeed = 3.2f;
        private const float PulseAmplitude = 0.08f;
        private const float PulseSpeed = 5.5f;

        private static bool _staticHooked;

        private BossEnemy _boss;
        private Camera _camera;
        private GameObject _quadObject;
        private Transform _quadTransform;
        private MeshRenderer _renderer;
        private Mesh _quadMesh;
        private Material _material;
        private float _baseHeight = 4.5f;
        private float _expiresAt = float.PositiveInfinity;

        public bool IsShowing { get; private set; }
        public RuneGlyph ActiveGlyph { get; private set; }
        public Transform QuadTransform => _quadTransform;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticHooks()
        {
            if (_staticHooked)
            {
                BossEnemy.AnyClashWindowOpened -= HandleAnyClashWindowOpened;
                _staticHooked = false;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void InstallStaticHooks()
        {
            if (_staticHooked)
            {
                return;
            }

            BossEnemy.AnyClashWindowOpened += HandleAnyClashWindowOpened;
            _staticHooked = true;
        }

        private static void HandleAnyClashWindowOpened(BossEnemy boss, RuneGlyph glyph, float durationSeconds)
        {
            if (boss == null)
            {
                return;
            }

            if (SceneManager.GetActiveScene().name != SceneNames.ARArena)
            {
                return;
            }

            ARAerialBossRuneMarker marker = boss.GetComponent<ARAerialBossRuneMarker>();
            if (marker == null)
            {
                marker = boss.gameObject.AddComponent<ARAerialBossRuneMarker>();
            }
            marker.BindBoss(boss, Camera.main);
            marker.ShowGlyph(glyph, durationSeconds);
        }

        public void BindBoss(BossEnemy boss, Camera cam = null)
        {
            if (_boss != boss)
            {
                UnhookBoss();
                _boss = boss;
                HookBoss();
            }

            if (cam != null)
            {
                _camera = cam;
            }
            else if (_camera == null)
            {
                _camera = Camera.main;
            }

            if (_boss != null)
            {
                _baseHeight = _boss.Definition.Height + HeightPadding;
            }

            EnsureQuad();
            if (_quadTransform != null)
            {
                _quadTransform.localPosition = new Vector3(0f, _baseHeight, 0f);
            }
        }

        public void ShowGlyph(RuneGlyph glyph, float durationSeconds = 1.25f)
        {
            EnsureQuad();
            ActiveGlyph = glyph;
            IsShowing = true;
            _expiresAt = durationSeconds > 0f ? Time.time + durationSeconds : float.PositiveInfinity;

            if (_material != null)
            {
                Texture2D icon = RuneGlyphs.Icon(glyph);
                if (icon != null)
                {
                    _material.mainTexture = icon;
                }
                SetMaterialColor(DarkFantasyTheme.Gold);
            }

            if (_quadObject != null)
            {
                _quadObject.SetActive(true);
            }

            if (_quadTransform != null)
            {
                _quadTransform.localPosition = new Vector3(0f, _baseHeight, 0f);
                _quadTransform.localScale = Vector3.one * BaseSize;
            }

            UpdateBillboard(_camera != null ? _camera : Camera.main);
        }

        public void Hide()
        {
            IsShowing = false;
            _expiresAt = 0f;
            if (_quadObject != null)
            {
                _quadObject.SetActive(false);
            }
        }

        public void UpdateBillboard(Camera cam)
        {
            if (_quadTransform == null || cam == null)
            {
                return;
            }

            Vector3 toCamera = cam.transform.position - _quadTransform.position;
            if (toCamera.sqrMagnitude > 0.0001f)
            {
                _quadTransform.rotation = Quaternion.LookRotation(toCamera.normalized, cam.transform.up);
            }
        }

        private void Update()
        {
            if (!IsShowing)
            {
                return;
            }

            if (_boss != null && _boss.IsDead)
            {
                Hide();
                return;
            }

            if (Time.time >= _expiresAt)
            {
                Hide();
                return;
            }

            if (_quadTransform != null)
            {
                float t = Time.unscaledTime;
                float bob = Mathf.Sin(t * BobSpeed) * BobAmplitude;
                float pulse = 1f + Mathf.Sin(t * PulseSpeed) * PulseAmplitude;
                _quadTransform.localPosition = new Vector3(0f, _baseHeight + bob, 0f);
                _quadTransform.localScale = Vector3.one * (BaseSize * pulse);
            }

            Camera activeCam = _camera != null ? _camera : Camera.main;
            UpdateBillboard(activeCam);
        }

        private void OnEnable()
        {
            if (_boss != null)
            {
                UnhookBoss();
                HookBoss();
            }
        }

        private void OnDisable()
        {
            UnhookBoss();
        }

        private void OnDestroy()
        {
            UnhookBoss();
            DestroyObjectSafe(_quadObject);
            DestroyObjectSafe(_material);
            DestroyObjectSafe(_quadMesh);
            _quadObject = null;
            _quadTransform = null;
            _renderer = null;
            _material = null;
            _quadMesh = null;
        }

        private void HookBoss()
        {
            if (_boss == null)
            {
                return;
            }

            _boss.ClashWindowOpened += HandleBossClashOpened;
            _boss.ClashWindowEnded += HandleBossClashEnded;
        }

        private void UnhookBoss()
        {
            if (_boss == null)
            {
                return;
            }

            _boss.ClashWindowOpened -= HandleBossClashOpened;
            _boss.ClashWindowEnded -= HandleBossClashEnded;
        }

        private void HandleBossClashOpened(BossEnemy boss, RuneGlyph glyph, float durationSeconds)
        {
            ShowGlyph(glyph, durationSeconds);
        }

        private void HandleBossClashEnded(BossEnemy boss, RuneGlyph glyph, bool succeeded)
        {
            Hide();
        }

        private void EnsureQuad()
        {
            if (_quadObject != null)
            {
                return;
            }

            _quadObject = new GameObject("AerialBossRuneQuad");
            _quadTransform = _quadObject.transform;
            _quadTransform.SetParent(transform, false);
            _quadTransform.localPosition = new Vector3(0f, _baseHeight, 0f);
            _quadTransform.localScale = Vector3.one * BaseSize;

            MeshFilter filter = _quadObject.AddComponent<MeshFilter>();
            _quadMesh = CreateForwardFacingQuadMesh();
            filter.sharedMesh = _quadMesh;

            _renderer = _quadObject.AddComponent<MeshRenderer>();
            _renderer.shadowCastingMode = ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _material = CreateUnlitTransparentMaterial();
            _renderer.sharedMaterial = _material;

            _quadObject.SetActive(false);
        }

        private static Mesh CreateForwardFacingQuadMesh()
        {
            // Front face points along +Z so LookRotation(toCamera) aligns both forward vector and UVs un-mirrored.
            var mesh = new Mesh
            {
                name = "AerialBossRuneQuadMesh"
            };
            mesh.vertices = new[]
            {
                new Vector3(0.5f, -0.5f, 0f),
                new Vector3(-0.5f, -0.5f, 0f),
                new Vector3(-0.5f, 0.5f, 0f),
                new Vector3(0.5f, 0.5f, 0f)
            };
            mesh.uv = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(1f, 0f),
                new Vector2(1f, 1f),
                new Vector2(0f, 1f)
            };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Material CreateUnlitTransparentMaterial()
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null)
            {
                shader = Shader.Find("Sprites/Default");
            }
            if (shader == null)
            {
                shader = Shader.Find("Unlit/Transparent");
            }

            var mat = new Material(shader)
            {
                name = "AerialBossRuneMaterial"
            };
            if (mat.HasProperty("_Surface"))
            {
                mat.SetFloat("_Surface", 1f);
            }
            if (mat.HasProperty("_Blend"))
            {
                mat.SetFloat("_Blend", 0f);
            }
            if (mat.HasProperty("_ZWrite"))
            {
                mat.SetFloat("_ZWrite", 0f);
            }
            if (mat.HasProperty("_SrcBlend"))
            {
                mat.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            }
            if (mat.HasProperty("_DstBlend"))
            {
                mat.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            }
            if (mat.HasProperty("_Cull"))
            {
                mat.SetInt("_Cull", (int)CullMode.Off);
            }
            mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            mat.renderQueue = (int)RenderQueue.Transparent;
            return mat;
        }

        private void SetMaterialColor(Color color)
        {
            if (_material == null)
            {
                return;
            }

            if (_material.HasProperty("_BaseColor"))
            {
                _material.SetColor("_BaseColor", color);
            }
            if (_material.HasProperty("_Color"))
            {
                _material.SetColor("_Color", color);
            }
        }

        private static void DestroyObjectSafe(Object obj)
        {
            if (obj == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                Destroy(obj);
            }
            else
            {
                DestroyImmediate(obj);
            }
        }
    }
}
