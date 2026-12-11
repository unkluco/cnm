using System;
using System.Globalization;
using LightSouls.Common;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LightSouls.Account.UI
{
    /// <summary>
    /// Bảng giao diện Tài khoản & Hồ sơ (Canvas sort order 8, SafeAreaFitter, BackButtonStack).
    /// Gồm 3 màn: Đăng nhập, Đăng ký và Hồ sơ thống kê.
    /// </summary>
    public sealed class AccountPanelUI : MonoBehaviour
    {
        [Header("Khung chính")]
        [SerializeField] private GameObject panelRoot;
        [SerializeField] private TMP_Text titleText;
        [SerializeField] private Button closeButton;
        [SerializeField] private bool openOnStart;

        [Header("Thông báo & Thử lại")]
        [SerializeField] private TMP_Text statusText;
        [SerializeField] private Button retryButton;

        [Header("Màn Đăng nhập")]
        [SerializeField] private GameObject loginView;
        [SerializeField] private TMP_InputField loginUsernameInput;
        [SerializeField] private TMP_InputField loginPasswordInput;
        [SerializeField] private Button loginSubmitButton;
        [SerializeField] private Button goToRegisterButton;

        [Header("Màn Đăng ký")]
        [SerializeField] private GameObject registerView;
        [SerializeField] private TMP_InputField registerUsernameInput;
        [SerializeField] private TMP_InputField registerDisplayNameInput;
        [SerializeField] private TMP_InputField registerPasswordInput;
        [SerializeField] private TMP_InputField registerConfirmPasswordInput;
        [SerializeField] private Button registerSubmitButton;
        [SerializeField] private Button goToLoginButton;

        [Header("Màn Hồ sơ")]
        [SerializeField] private GameObject profileView;
        [SerializeField] private TMP_Text profileDisplayNameText;
        [SerializeField] private TMP_Text profileUsernameText;
        [SerializeField] private TMP_Text runsCompletedText;
        [SerializeField] private TMP_Text dungeonsEnteredText;
        [SerializeField] private TMP_Text combatRoomsClearedText;
        [SerializeField] private TMP_Text bossesDefeatedText;
        [SerializeField] private TMP_Text updatedAtText;
        [SerializeField] private Button refreshProfileButton;
        [SerializeField] private Button logoutButton;

        private bool isBusy;
        private Action lastRetryAction;

        public bool IsOpen => panelRoot != null && panelRoot.activeSelf;

        private void Awake()
        {
            if (closeButton != null) closeButton.onClick.AddListener(Close);
            if (retryButton != null) retryButton.onClick.AddListener(OnRetryClicked);

            if (loginSubmitButton != null) loginSubmitButton.onClick.AddListener(OnLoginSubmitted);
            if (goToRegisterButton != null) goToRegisterButton.onClick.AddListener(() => ShowRegisterView());

            if (registerSubmitButton != null) registerSubmitButton.onClick.AddListener(OnRegisterSubmitted);
            if (goToLoginButton != null) goToLoginButton.onClick.AddListener(() => ShowLoginView());

            if (refreshProfileButton != null) refreshProfileButton.onClick.AddListener(OnRefreshProfileClicked);
            if (logoutButton != null) logoutButton.onClick.AddListener(OnLogoutClicked);

            if (panelRoot != null)
            {
                panelRoot.SetActive(false);
            }
        }

        private void Start()
        {
            if (openOnStart)
            {
                Open();
            }
        }

        private void OnEnable()
        {
            AccountSession.Changed += HandleSessionChanged;
            if (AccountService.Instance != null)
            {
                AccountService.Instance.ProfileUpdated += HandleProfileUpdated;
            }
        }

        private void OnDisable()
        {
            AccountSession.Changed -= HandleSessionChanged;
            if (AccountService.Instance != null)
            {
                AccountService.Instance.ProfileUpdated -= HandleProfileUpdated;
            }
            BackButtonStack.Remove(this);
        }

        public void Open()
        {
            if (panelRoot == null)
            {
                return;
            }

            panelRoot.SetActive(true);
            BackButtonStack.Push(this, Close);
            ClearStatus();

            if (AccountSession.IsLoggedIn)
            {
                ShowProfileView();
                OnRefreshProfileClicked();
            }
            else
            {
                ShowLoginView();
                if (loginUsernameInput != null && string.IsNullOrEmpty(loginUsernameInput.text))
                {
                    loginUsernameInput.text = AccountSession.GetRememberedUsername();
                }
            }
        }

        public void Close()
        {
            BackButtonStack.Remove(this);
            if (panelRoot != null)
            {
                panelRoot.SetActive(false);
            }
        }

        private void ShowLoginView()
        {
            if (titleText != null) titleText.text = "ĐĂNG NHẬP";
            if (loginView != null) loginView.SetActive(true);
            if (registerView != null) registerView.SetActive(false);
            if (profileView != null) profileView.SetActive(false);
            if (loginPasswordInput != null) loginPasswordInput.text = string.Empty;
        }

        private void ShowRegisterView()
        {
            ClearStatus();
            if (titleText != null) titleText.text = "ĐĂNG KÝ TÀI KHOẢN";
            if (loginView != null) loginView.SetActive(false);
            if (registerView != null) registerView.SetActive(true);
            if (profileView != null) profileView.SetActive(false);
            if (registerPasswordInput != null) registerPasswordInput.text = string.Empty;
            if (registerConfirmPasswordInput != null) registerConfirmPasswordInput.text = string.Empty;
        }

        private void ShowProfileView()
        {
            if (titleText != null) titleText.text = "HỒ SƠ NGƯỜI CHƠI";
            if (loginView != null) loginView.SetActive(false);
            if (registerView != null) registerView.SetActive(false);
            if (profileView != null) profileView.SetActive(true);
            RenderProfile(AccountService.Instance != null ? AccountService.Instance.LatestProfile : null);
        }

        private async void OnLoginSubmitted()
        {
            if (isBusy) return;

            string username = loginUsernameInput != null ? loginUsernameInput.text.Trim() : string.Empty;
            string password = loginPasswordInput != null ? loginPasswordInput.text : string.Empty;

            string validationError = AccountValidator.ValidateLogin(username, password);
            if (validationError != null)
            {
                ShowError(validationError, false, null);
                return;
            }

            if (AccountService.Instance == null)
            {
                ShowError("Dịch vụ tài khoản chưa sẵn sàng.", false, null);
                return;
            }

            SetBusy(true, "Đang đăng nhập…");
            var result = await AccountService.Instance.LoginAsync(username, password);
            SetBusy(false, null);

            if (loginPasswordInput != null) loginPasswordInput.text = string.Empty;

            if (result.Success)
            {
                ClearStatus();
                ShowProfileView();
            }
            else
            {
                string msg = AccountErrorFormatter.Format(result.ErrorCode, result.RetryAfterSeconds, result.ErrorMessage);
                ShowError(msg, result.Retryable, () => OnLoginSubmitted());
            }
        }

        private async void OnRegisterSubmitted()
        {
            if (isBusy) return;

            string username = registerUsernameInput != null ? registerUsernameInput.text.Trim() : string.Empty;
            string displayName = registerDisplayNameInput != null ? registerDisplayNameInput.text.Trim() : string.Empty;
            string password = registerPasswordInput != null ? registerPasswordInput.text : string.Empty;
            string confirm = registerConfirmPasswordInput != null ? registerConfirmPasswordInput.text : string.Empty;

            string validationError = AccountValidator.ValidateRegistration(username, password, confirm, displayName);
            if (validationError != null)
            {
                ShowError(validationError, false, null);
                return;
            }

            if (AccountService.Instance == null)
            {
                ShowError("Dịch vụ tài khoản chưa sẵn sàng.", false, null);
                return;
            }

            SetBusy(true, "Đang tạo tài khoản…");
            var result = await AccountService.Instance.RegisterAsync(username, password, displayName);
            SetBusy(false, null);

            if (registerPasswordInput != null) registerPasswordInput.text = string.Empty;
            if (registerConfirmPasswordInput != null) registerConfirmPasswordInput.text = string.Empty;

            if (result.Success)
            {
                if (loginUsernameInput != null) loginUsernameInput.text = username;
                ShowLoginView();
                ShowSuccess("Đăng ký thành công! Vui lòng đăng nhập.");
            }
            else
            {
                string msg = AccountErrorFormatter.Format(result.ErrorCode, result.RetryAfterSeconds, result.ErrorMessage);
                ShowError(msg, result.Retryable, () => OnRegisterSubmitted());
            }
        }

        private async void OnRefreshProfileClicked()
        {
            if (isBusy || AccountService.Instance == null) return;

            SetBusy(true, "Đang tải hồ sơ…");
            var result = await AccountService.Instance.RefreshProfileAsync();
            SetBusy(false, null);

            if (result.Success)
            {
                ClearStatus();
                RenderProfile(result.Data);
            }
            else
            {
                if (result.StatusCode == 401)
                {
                    ShowLoginView();
                }

                string msg = AccountErrorFormatter.Format(result.ErrorCode, result.RetryAfterSeconds, result.ErrorMessage);
                ShowError(msg, result.Retryable, OnRefreshProfileClicked);
            }
        }

        private void OnLogoutClicked()
        {
            if (AccountService.Instance != null)
            {
                AccountService.Instance.Logout();
            }
            else
            {
                AccountSession.Clear();
            }

            ClearStatus();
            ShowLoginView();
        }

        private void OnRetryClicked()
        {
            var action = lastRetryAction;
            lastRetryAction = null;
            if (retryButton != null) retryButton.gameObject.SetActive(false);
            action?.Invoke();
        }

        private void HandleSessionChanged()
        {
            if (!IsOpen) return;
            if (!AccountSession.IsLoggedIn && profileView != null && profileView.activeSelf)
            {
                ShowLoginView();
            }
        }

        private void HandleProfileUpdated(PlayerProfileDto profile)
        {
            if (IsOpen && profileView != null && profileView.activeSelf)
            {
                RenderProfile(profile);
            }
        }

        private void RenderProfile(PlayerProfileDto profile)
        {
            if (profileDisplayNameText != null)
            {
                profileDisplayNameText.text = !string.IsNullOrEmpty(profile?.displayName)
                    ? profile.displayName
                    : AccountSession.DisplayName;
            }

            if (profileUsernameText != null)
            {
                profileUsernameText.text = $"@{AccountSession.Username}";
            }

            var s = profile != null && profile.stats != null ? profile.stats : new PlayerStatsDto();
            if (runsCompletedText != null) runsCompletedText.text = s.runsCompleted.ToString();
            if (dungeonsEnteredText != null) dungeonsEnteredText.text = s.dungeonsEntered.ToString();
            if (combatRoomsClearedText != null) combatRoomsClearedText.text = s.combatRoomsCleared.ToString();
            if (bossesDefeatedText != null) bossesDefeatedText.text = s.bossesDefeated.ToString();

            if (updatedAtText != null)
            {
                updatedAtText.text = FormatUpdatedAt(profile?.updatedAt);
            }
        }

        private static string FormatUpdatedAt(string isoTimestamp)
        {
            if (string.IsNullOrWhiteSpace(isoTimestamp))
            {
                return "Cập nhật: Chưa có dữ liệu";
            }

            if (DateTime.TryParse(
                    isoTimestamp,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                    out DateTime utcTime))
            {
                return $"Cập nhật: {utcTime.ToLocalTime():dd/MM/yyyy HH:mm:ss}";
            }

            return $"Cập nhật: {isoTimestamp}";
        }

        private void SetBusy(bool busy, string message)
        {
            isBusy = busy;
            if (loginSubmitButton != null) loginSubmitButton.interactable = !busy;
            if (registerSubmitButton != null) registerSubmitButton.interactable = !busy;
            if (refreshProfileButton != null) refreshProfileButton.interactable = !busy;
            if (logoutButton != null) logoutButton.interactable = !busy;

            if (retryButton != null) retryButton.gameObject.SetActive(false);

            if (!string.IsNullOrEmpty(message) && statusText != null)
            {
                statusText.color = new Color(0.85f, 0.9f, 1f);
                statusText.text = message;
            }
        }

        private void ClearStatus()
        {
            lastRetryAction = null;
            if (statusText != null) statusText.text = string.Empty;
            if (retryButton != null) retryButton.gameObject.SetActive(false);
        }

        private void ShowSuccess(string message)
        {
            lastRetryAction = null;
            if (statusText != null)
            {
                statusText.color = new Color(0.35f, 0.92f, 0.55f);
                statusText.text = message;
            }
            if (retryButton != null) retryButton.gameObject.SetActive(false);
        }

        private void ShowError(string message, bool retryable, Action retryAction)
        {
            lastRetryAction = retryable ? retryAction : null;
            if (statusText != null)
            {
                statusText.color = new Color(1f, 0.42f, 0.42f);
                statusText.text = message;
            }
            if (retryButton != null)
            {
                retryButton.gameObject.SetActive(retryable && retryAction != null);
            }
        }
    }
}
