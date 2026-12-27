using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace LightSouls.Combat.UI
{
    /// <summary>
    /// Hiệu ứng số sát thương bay lên (Floating Damage Text) khi mục tiêu bị đánh trúng.
    /// Dùng chung một World-Space Canvas và pool tĩnh để tránh tạo/hủy Canvas & Outline mỗi đòn.
    /// </summary>
    public class DamagePopup : MonoBehaviour
    {
        [SerializeField] private Text damageText;
        [SerializeField] private float floatSpeed = 1.6f;
        [SerializeField] private float fadeDuration = 0.75f;
        [SerializeField] private Vector3 randomOffsetRange = new Vector3(0.4f, 0.2f, 0.4f);

        private static readonly Stack<DamagePopup> Pool = new Stack<DamagePopup>(16);
        private static Canvas _sharedCanvas;
        private static Camera _cachedCamera;
        private static Font _cachedFont;
        private static GameObject _pooledPrefab;

        private float _spawnTime;
        private Color _initialColor;
        private Camera _mainCamera;
        private Outline _outline;
        private Vector3 _initialLocalScale;
        private Vector3 _baseScale;
        private bool _scaleCaptured;
        private bool _isPooled;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetPool()
        {
            Pool.Clear();
            _sharedCanvas = null;
            _cachedCamera = null;
            _cachedFont = null;
            _pooledPrefab = null;
        }

        private static Canvas GetSharedCanvas()
        {
            if (_sharedCanvas == null)
            {
                var canvasObj = new GameObject("DamagePopupSharedCanvas");
                _sharedCanvas = canvasObj.AddComponent<Canvas>();
                _sharedCanvas.renderMode = RenderMode.WorldSpace;
                var rt = canvasObj.GetComponent<RectTransform>();
                rt.position = Vector3.zero;
                rt.localScale = Vector3.one;
                rt.sizeDelta = Vector2.zero;
            }
            return _sharedCanvas;
        }

        private static DamagePopup PopPooled(GameObject popupPrefab)
        {
            if (_sharedCanvas == null || _pooledPrefab != popupPrefab)
            {
                while (Pool.Count > 0)
                {
                    var stale = Pool.Pop();
                    if (stale != null) Destroy(stale.gameObject);
                }
                _pooledPrefab = popupPrefab;
            }

            while (Pool.Count > 0)
            {
                var candidate = Pool.Pop();
                if (candidate != null) return candidate;
            }
            return null;
        }

        public static DamagePopup Create(GameObject popupPrefab, Vector3 worldPosition, float damageAmount)
        {
            Canvas sharedCanvas = GetSharedCanvas();
            DamagePopup dp = PopPooled(popupPrefab);
            if (dp != null)
            {
                dp.transform.position = worldPosition;
                dp.transform.rotation = Quaternion.identity;
                dp.gameObject.SetActive(true);
                dp.Setup(damageAmount);
                return dp;
            }

            if (popupPrefab != null)
            {
                GameObject obj = Instantiate(popupPrefab, worldPosition, Quaternion.identity);
                Canvas innerCanvas = obj.GetComponent<Canvas>();
                if (innerCanvas != null) Destroy(innerCanvas);
                obj.transform.SetParent(sharedCanvas.transform, true);
                dp = obj.GetComponent<DamagePopup>();
                if (dp != null)
                {
                    dp._isPooled = true;
                    dp._initialLocalScale = obj.transform.localScale;
                    dp._scaleCaptured = true;
                    dp.Setup(damageAmount);
                }
                return dp;
            }

            var fallback = new GameObject("DamagePopup", typeof(RectTransform));
            fallback.transform.SetParent(sharedCanvas.transform, false);
            fallback.transform.position = worldPosition;
            RectTransform rt = fallback.GetComponent<RectTransform>();
            rt.sizeDelta = new Vector2(140f, 60f);
            fallback.transform.localScale = Vector3.one * 0.02f;

            var textObj = new GameObject("Text", typeof(RectTransform));
            textObj.transform.SetParent(fallback.transform, false);
            RectTransform textRt = textObj.GetComponent<RectTransform>();
            textRt.anchorMin = Vector2.zero;
            textRt.anchorMax = Vector2.one;
            textRt.offsetMin = Vector2.zero;
            textRt.offsetMax = Vector2.zero;

            Text t = textObj.AddComponent<Text>();
            if (_cachedFont == null)
            {
                _cachedFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                if (_cachedFont == null) _cachedFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
            }
            t.font = _cachedFont;
            t.alignment = TextAnchor.MiddleCenter;
            t.horizontalOverflow = HorizontalWrapMode.Overflow;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            t.fontSize = 48;
            t.fontStyle = FontStyle.Bold;

            DamagePopup popup = fallback.AddComponent<DamagePopup>();
            popup.damageText = t;
            popup._isPooled = true;
            popup._initialLocalScale = fallback.transform.localScale;
            popup._scaleCaptured = true;
            popup.Setup(damageAmount);
            return popup;
        }

        public void Setup(float damageAmount)
        {
            _spawnTime = Time.time;
            if (_cachedCamera == null) _cachedCamera = Camera.main;
            _mainCamera = _cachedCamera;

            if (!_scaleCaptured)
            {
                _initialLocalScale = transform.localScale;
                _scaleCaptured = true;
            }
            transform.localScale = _initialLocalScale;

            // Thêm chút ngẫu nhiên vào vị trí bay
            transform.position += new Vector3(
                Random.Range(-randomOffsetRange.x, randomOffsetRange.x),
                Random.Range(0f, randomOffsetRange.y),
                Random.Range(-randomOffsetRange.z, randomOffsetRange.z)
            );

            if (damageText != null)
            {
                int roundedDmg = Mathf.RoundToInt(damageAmount);
                damageText.text = $"-{roundedDmg}";

                // Sát thương lớn (>40) hiện màu cam/vàng chí mạng, thường hiện màu đỏ tươi
                if (roundedDmg >= 40)
                {
                    damageText.color = new Color(1f, 0.7f, 0.1f, 1f);
                    transform.localScale = _initialLocalScale * 1.3f;
                }
                else
                {
                    damageText.color = new Color(1f, 0.25f, 0.25f, 1f);
                }

                _initialColor = damageText.color;
                if (_outline == null)
                {
                    _outline = damageText.GetComponent<Outline>();
                    if (_outline == null) _outline = damageText.gameObject.AddComponent<Outline>();
                    _outline.effectColor = new Color(.055f, .04f, .08f, .94f);
                    _outline.effectDistance = new Vector2(1.6f, -1.6f);
                }
            }
            _baseScale = transform.localScale * .78f;
        }

        private void LateUpdate()
        {
            if (_mainCamera == null)
            {
                if (_cachedCamera == null) _cachedCamera = Camera.main;
                _mainCamera = _cachedCamera;
            }

            // Luôn quay mặt về Camera (Billboard)
            if (_mainCamera != null)
            {
                transform.rotation = _mainCamera.transform.rotation;
            }

            // Bay lên theo trục Y
            transform.position += Vector3.up * (floatSpeed * Time.deltaTime);

            // Mờ dần theo thời gian
            float elapsed = Time.time - _spawnTime;
            float punch = Mathf.Lerp(1.25f, 1f, Mathf.SmoothStep(0f, 1f, elapsed / .17f));
            transform.localScale = _baseScale * punch;
            if (damageText != null && fadeDuration > 0f)
            {
                float alpha = Mathf.Clamp01(1f - (elapsed / fadeDuration));
                damageText.color = new Color(_initialColor.r, _initialColor.g, _initialColor.b, alpha);
            }

            if (elapsed >= fadeDuration)
            {
                if (_isPooled && _sharedCanvas != null)
                {
                    gameObject.SetActive(false);
                    Pool.Push(this);
                }
                else
                {
                    Destroy(gameObject);
                }
            }
        }
    }
}
