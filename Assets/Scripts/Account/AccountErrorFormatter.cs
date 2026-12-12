namespace LightSouls.Account
{
    /// <summary>
    /// Chuyển đổi error.code từ API hoặc lỗi mạng thành thông báo tiếng Việt thân thiện.
    /// </summary>
    public static class AccountErrorFormatter
    {
        public static string Format(string errorCode, int retryAfterSeconds = 0, string fallbackMessage = null)
        {
            switch (errorCode)
            {
                case "INVALID_CREDENTIALS":
                    return "Tên đăng nhập hoặc mật khẩu không đúng.";
                case "USERNAME_TAKEN":
                    return "Tên đăng nhập này đã được sử dụng.";
                case "MISSING_BEARER_TOKEN":
                case "INVALID_TOKEN":
                case "TOKEN_EXPIRED":
                case "PLAYER_NOT_FOUND":
                    return "Phiên đăng nhập đã hết hạn. Vui lòng đăng nhập lại.";
                case "TOO_MANY_LOGIN_ATTEMPTS":
                    return retryAfterSeconds > 0
                        ? $"Bạn đã thử đăng nhập sai quá nhiều lần. Vui lòng đợi {retryAfterSeconds} giây."
                        : "Bạn đã thử đăng nhập sai quá nhiều lần. Vui lòng thử lại sau.";
                case "ADAFRUIT_RATE_LIMITED":
                    return retryAfterSeconds > 0
                        ? $"Hệ thống cloud đang quá tải lượt gọi. Vui lòng thử lại sau {retryAfterSeconds} giây."
                        : "Hệ thống cloud đang quá tải lượt gọi. Vui lòng thử lại sau.";
                case "ADAFRUIT_TIMEOUT":
                case "REQUEST_TIMEOUT":
                    return "Kết nối quá thời gian chờ. Vui lòng thử lại.";
                case "ADAFRUIT_UNAVAILABLE":
                case "NETWORK_UNAVAILABLE":
                    return "Không thể kết nối tới máy chủ. Vui lòng kiểm tra mạng và thử lại.";
                case "ADAFRUIT_NOT_CONFIGURED":
                case "ADAFRUIT_AUTH_FAILED":
                    return "Máy chủ chưa cấu hình đúng khóa Adafruit IO.";
                case "HTTP_422":
                    return "Dữ liệu nhập không hợp lệ. Vui lòng kiểm tra lại.";
                case "SAVE_VERSION_CONFLICT":
                    return "Máy chủ đã có bản lưu mới hơn, đang đồng bộ lại tiến trình.";
                case "CONFIG_MISSING":
                    return "Thiếu cấu hình ProfileApiConfig.";
                default:
                    return string.IsNullOrEmpty(fallbackMessage)
                        ? "Đã xảy ra lỗi không xác định. Vui lòng thử lại."
                        : fallbackMessage;
            }
        }
    }
}
