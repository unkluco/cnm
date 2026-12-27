using System;
using System.Text;
using System.Threading.Tasks;
using LightSouls.Common;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LightSouls.Account
{
    /// <summary>
    /// Lightweight safe-area-aware panel controller displaying the Daily Run leaderboard
    /// and flushing any pending offline replay submissions on refresh.
    /// </summary>
    public sealed class DailyLeaderboardPanel : MonoBehaviour
    {
        private const int MaxStatusErrorLength = 64;

        [SerializeField] private RectTransform safeAreaContainer;
        [SerializeField] private GameObject panelRoot;
        [SerializeField] private TMP_Text headerText;
        [SerializeField] private TMP_Text rowsText;
        [SerializeField] private TMP_Text statusText;
        [SerializeField] private Button refreshButton;

        private bool isRefreshing;

        public bool IsRefreshing => isRefreshing;

        private void Awake()
        {
            if (safeAreaContainer != null && safeAreaContainer.GetComponent<SafeAreaFitter>() == null)
            {
                safeAreaContainer.gameObject.AddComponent<SafeAreaFitter>();
            }
        }

        public void SetVisible(bool visible)
        {
            if (panelRoot != null)
            {
                panelRoot.SetActive(visible);
            }
        }

        public async Task<bool> RefreshAsync(
            IProfileApi api,
            string accessToken,
            string utcDay = null,
            int limit = 20,
            DailySubmissionQueue queue = null)
        {
            if (api == null)
            {
                ApplyStatus(queue != null ? queue.Count : 0, false, "Chưa cấu hình API");
                return false;
            }

            isRefreshing = true;
            if (refreshButton != null)
            {
                refreshButton.interactable = false;
            }

            ApplyStatus(queue != null ? queue.Count : 0, true, null);

            string flushWarning = null;
            if (queue != null && !string.IsNullOrEmpty(accessToken) && queue.Count > 0)
            {
                DailyQueueFlushReport flush = await queue.FlushPendingAsync(api, accessToken, DateTime.UtcNow, AccountSession.PlayerId);
                if (flush.PausedForAuth && flush.Remaining > 0)
                {
                    flushWarning = "Cần đăng nhập lại";
                }
            }

            ApiResult<DailyLeaderboardResponseDto> response = await api.GetDailyLeaderboardAsync(utcDay, limit);
            if (this == null)
            {
                return response != null && response.Success;
            }

            isRefreshing = false;
            if (refreshButton != null)
            {
                refreshButton.interactable = true;
            }

            int pendingCount = queue != null ? queue.Count : 0;

            if (response == null || !response.Success || response.Data == null)
            {
                string err = response != null && !string.IsNullOrWhiteSpace(response.ErrorMessage)
                    ? response.ErrorMessage
                    : (response != null && !string.IsNullOrWhiteSpace(response.ErrorCode) ? response.ErrorCode : "Lỗi tải bảng xếp hạng");
                ApplyStatus(pendingCount, false, err);
                return false;
            }

            if (headerText != null)
            {
                string prefix = response.Data.experimental
                    ? "Bảng xếp hạng Daily — Thử nghiệm"
                    : "Bảng xếp hạng Daily";
                headerText.text = string.IsNullOrWhiteSpace(response.Data.utcDay)
                    ? prefix
                    : $"{prefix} ({response.Data.utcDay})";
            }

            if (rowsText != null)
            {
                rowsText.text = FormatRows(response.Data, AccountSession.PlayerId);
            }

            ApplyStatus(pendingCount, false, flushWarning);
            return true;
        }

        public static string FormatRows(DailyLeaderboardResponseDto data, string currentPlayerId)
        {
            if (data == null || data.entries == null || data.entries.Count == 0)
            {
                return "Chưa có dữ liệu xếp hạng.";
            }

            var sb = new StringBuilder();
            bool hasLine = false;

            for (int i = 0; i < data.entries.Count; i++)
            {
                DailyLeaderboardEntryDto entry = data.entries[i];
                if (entry == null)
                {
                    continue;
                }

                if (hasLine)
                {
                    sb.Append('\n');
                }

                string rawName = string.IsNullOrWhiteSpace(entry.displayName)
                    ? (entry.playerId ?? "?")
                    : entry.displayName;
                string name = SanitizeRichText(rawName);
                if (string.IsNullOrEmpty(name))
                {
                    name = "?";
                }

                string line = $"#{entry.rank} {name} — {entry.bestScore} ({entry.bestTicks})";
                bool isCurrent = !string.IsNullOrEmpty(currentPlayerId) &&
                                 string.Equals(entry.playerId, currentPlayerId, StringComparison.Ordinal);

                if (isCurrent)
                {
                    sb.Append("<b>► ");
                    sb.Append(line);
                    sb.Append(" [BẠN]</b>");
                }
                else
                {
                    sb.Append(line);
                }

                hasLine = true;
            }

            return hasLine ? sb.ToString() : "Chưa có dữ liệu xếp hạng.";
        }

        public static string FormatSyncStatus(int pendingCount, bool isRefreshing, string lastError)
        {
            if (isRefreshing)
            {
                return "Đang đồng bộ...";
            }

            if (!string.IsNullOrWhiteSpace(lastError))
            {
                string trimmed = lastError.Trim();
                if (trimmed.Length > MaxStatusErrorLength)
                {
                    trimmed = trimmed.Substring(0, MaxStatusErrorLength - 1) + "…";
                }
                return trimmed;
            }

            if (pendingCount > 0)
            {
                return $"Chờ mạng ({pendingCount} lượt)";
            }

            return "Đã cập nhật";
        }

        private void ApplyStatus(int pendingCount, bool refreshing, string lastError)
        {
            if (statusText != null)
            {
                statusText.text = FormatSyncStatus(pendingCount, refreshing, lastError);
            }
        }

        private static string SanitizeRichText(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return string.Empty;
            }

            return raw
                .Replace("<", string.Empty)
                .Replace(">", string.Empty)
                .Replace("\r", string.Empty)
                .Replace("\n", string.Empty)
                .Trim();
        }
    }
}
