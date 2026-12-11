using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LightSouls.Account.UI
{
    /// <summary>
    /// Nút "Tài khoản" và lời chào đặt ở Menu chính (không sửa MainMenuController).
    /// </summary>
    public sealed class AccountEntryButton : MonoBehaviour
    {
        [SerializeField] private Button accountButton;
        [SerializeField] private TMP_Text greetingText;
        [SerializeField] private AccountPanelUI accountPanel;
        [SerializeField] private AccountPanelUI accountPanelPrefab;

        private void Awake()
        {
            if (accountButton != null)
            {
                accountButton.onClick.AddListener(OnAccountClicked);
            }
        }

        private void OnEnable()
        {
            AccountSession.Changed += RefreshGreeting;
            RefreshGreeting();
        }

        private void OnDisable()
        {
            AccountSession.Changed -= RefreshGreeting;
        }

        private void RefreshGreeting()
        {
            if (greetingText == null)
            {
                return;
            }

            greetingText.text = AccountSession.IsLoggedIn
                ? $"Xin chào, {AccountSession.DisplayName}"
                : "Chưa đăng nhập";
        }

        private void OnAccountClicked()
        {
            if (accountPanel == null)
            {
                accountPanel = FindAnyObjectByType<AccountPanelUI>(FindObjectsInactive.Include);
            }

            if (accountPanel == null && accountPanelPrefab != null)
            {
                accountPanel = Instantiate(accountPanelPrefab);
            }

            if (accountPanel != null)
            {
                accountPanel.Open();
            }
        }
    }
}
