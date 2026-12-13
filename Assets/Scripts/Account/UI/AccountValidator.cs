using System.Text.RegularExpressions;

namespace LightSouls.Account.UI
{
    /// <summary>Kiểm tra dữ liệu đăng ký/đăng nhập phía client khớp với hợp đồng API.</summary>
    public static class AccountValidator
    {
        private static readonly Regex UsernameRegex = new Regex("^[A-Za-z0-9_.-]{3,32}$", RegexOptions.Compiled);

        public static string ValidateRegistration(string username, string password, string confirmPassword, string displayName)
        {
            string trimmedUser = (username ?? string.Empty).Trim();
            if (!UsernameRegex.IsMatch(trimmedUser))
            {
                return "Tên đăng nhập phải dài 3–32 ký tự và chỉ gồm chữ, số, '_', '.', '-'.";
            }

            string trimmedName = (displayName ?? string.Empty).Trim();
            if (trimmedName.Length < 1 || trimmedName.Length > 40)
            {
                return "Tên hiển thị phải dài từ 1 đến 40 ký tự.";
            }

            if (string.IsNullOrWhiteSpace(password) || password.Length < 8 || password.Length > 128)
            {
                return "Mật khẩu phải dài từ 8 đến 128 ký tự.";
            }

            if (password != confirmPassword)
            {
                return "Mật khẩu nhập lại không khớp.";
            }

            return null;
        }

        public static string ValidateLogin(string username, string password)
        {
            if (string.IsNullOrWhiteSpace(username))
            {
                return "Vui lòng nhập tên đăng nhập.";
            }

            if (string.IsNullOrEmpty(password))
            {
                return "Vui lòng nhập mật khẩu.";
            }

            return null;
        }
    }
}
