using UnityEngine;

namespace LightSouls.Account
{
    /// <summary>
    /// Cấu hình kết nối tới API hồ sơ người chơi (không ghi cứng URL trong code).
    /// Đặt asset tại Assets/ScriptableObjects/Account/Resources/ProfileApiConfig.asset
    /// để AccountService tự nạp khi game khởi động.
    /// </summary>
    [CreateAssetMenu(fileName = "ProfileApiConfig", menuName = "LightSouls/Account/Profile API Config")]
    public class ProfileApiConfigSO : ScriptableObject
    {
        [Tooltip("Base URL HTTPS của API (ví dụ https://localhost:8443 hoặc https://<IP-LAN>:8443).")]
        [SerializeField] private string baseUrl = "https://localhost:8443";

        [Tooltip("Thời gian chờ tối đa mỗi yêu cầu HTTP (giây).")]
        [SerializeField] private float requestTimeoutSeconds = 10f;

        [Header("Ghim chứng chỉ Caddy (chỉ Editor & Development Build)")]
        [Tooltip("SHA-256 fingerprint (64 ký tự hex) của Caddy local root CA. Để trống nếu đã cài root CA vào hệ điều hành.")]
        [SerializeField] private string pinnedRootCaSha256 = string.Empty;

        [Tooltip("Nội dung PEM của Caddy local root CA (tùy chọn, dùng kèm SHA-256 để kiểm tra chuỗi ký trong Development Build).")]
        [TextArea(3, 8)]
        [SerializeField] private string pinnedRootCaPem = string.Empty;

        public string BaseUrl => string.IsNullOrWhiteSpace(baseUrl) ? "https://localhost:8443" : baseUrl.Trim().TrimEnd('/');
        public float RequestTimeoutSeconds => Mathf.Max(2f, requestTimeoutSeconds);
        public string PinnedRootCaSha256 => pinnedRootCaSha256;
        public string PinnedRootCaPem => pinnedRootCaPem;

        public void ConfigureForTesting(string url, float timeoutSeconds = 10f, string rootCaSha256 = "", string rootCaPem = "")
        {
            baseUrl = url;
            requestTimeoutSeconds = timeoutSeconds;
            pinnedRootCaSha256 = rootCaSha256;
            pinnedRootCaPem = rootCaPem;
        }
    }
}
