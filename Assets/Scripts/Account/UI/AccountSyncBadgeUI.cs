using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LightSouls.Account.UI
{
    /// <summary>
    /// Huy hiệu trạng thái lưu thống kê nhỏ (Canvas sort order 22, trên màn Thua sort order 20).
    /// Tự động chạy theo unscaledDeltaTime nên hoạt động cả khi Time.timeScale == 0.
    /// </summary>
    public sealed class AccountSyncBadgeUI : MonoBehaviour
    {
        private const string PrefabResourcePath = "UI_AccountSyncBadge";

        [SerializeField] private GameObject badgeRoot;
        [SerializeField] private Image backgroundImage;
        [SerializeField] private TMP_Text messageText;
        [SerializeField] private float autoHideSeconds = 3.5f;

        private float hideTimer = -1f;
        private bool subscribed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureBadgeExists()
        {
            if (FindAnyObjectByType<AccountSyncBadgeUI>(FindObjectsInactive.Include) != null)
            {
                return;
            }

            var prefab = Resources.Load<AccountSyncBadgeUI>(PrefabResourcePath);
            if (prefab == null)
            {
                return;
            }

            var instance = Instantiate(prefab);
            instance.name = "UI_AccountSyncBadge";
            DontDestroyOnLoad(instance.gameObject);
        }

        private void Awake()
        {
            DontDestroyOnLoad(gameObject);
            if (badgeRoot != null)
            {
                badgeRoot.SetActive(false);
            }
        }

        private void OnEnable()
        {
            TrySubscribe();
        }

        private void OnDisable()
        {
            if (subscribed && AccountService.Instance != null)
            {
                AccountService.Instance.SyncStatusChanged -= HandleSyncStatusChanged;
            }
            subscribed = false;
        }

        private void Update()
        {
            if (!subscribed)
            {
                TrySubscribe();
            }

            if (hideTimer > 0f)
            {
                hideTimer -= Time.unscaledDeltaTime;
                if (hideTimer <= 0f && badgeRoot != null)
                {
                    badgeRoot.SetActive(false);
                }
            }
        }

        private void TrySubscribe()
        {
            if (subscribed || AccountService.Instance == null)
            {
                return;
            }

            AccountService.Instance.SyncStatusChanged += HandleSyncStatusChanged;
            subscribed = true;
            HandleSyncStatusChanged(AccountService.Instance.CurrentSyncState, AccountService.Instance.CurrentSyncMessage);
        }

        private void HandleSyncStatusChanged(SyncBadgeState state, string message)
        {
            if (badgeRoot == null)
            {
                return;
            }

            if (state == SyncBadgeState.Hidden || string.IsNullOrEmpty(message))
            {
                badgeRoot.SetActive(false);
                hideTimer = -1f;
                return;
            }

            badgeRoot.SetActive(true);
            if (messageText != null)
            {
                messageText.text = message;
            }

            if (backgroundImage != null)
            {
                backgroundImage.color = state switch
                {
                    SyncBadgeState.Saving => new Color(0.14f, 0.24f, 0.42f, 0.94f),
                    SyncBadgeState.Saved => new Color(0.12f, 0.38f, 0.22f, 0.94f),
                    SyncBadgeState.FailedWillRetry => new Color(0.55f, 0.18f, 0.16f, 0.94f),
                    _ => new Color(0.12f, 0.14f, 0.20f, 0.94f)
                };
            }

            hideTimer = state == SyncBadgeState.Saving ? -1f : autoHideSeconds;
        }
    }
}
