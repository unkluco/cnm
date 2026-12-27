using System;
using LightSouls.Common;
using UnityEngine;
using UnityEngine.UI;

namespace LightSouls.UI
{
    /// <summary>
    /// Màn Thua trong Scene Game. GameBootstrap gọi ShowDefeat() khi người chơi chết.
    /// Màn Qua màn cũ vẫn giữ để thử UI; luồng vượt ngục hiện chuyển qua cổng bí ẩn.
    /// "Chơi lại" bắt đầu lượt mới ở sảnh hoặc đấu trường AR. "Về sảnh" sau khi qua màn giữ nguyên lượt chơi.
    /// </summary>
    public class GameResultScreen : MonoBehaviour
    {
        [SerializeField] private GameObject defeatPanel;
        [SerializeField] private Button defeatRetryButton;
        [SerializeField] private Button defeatMainMenuButton;
        [SerializeField] private GameObject victoryPanel;
        [SerializeField] private Button victoryRetryButton;
        [SerializeField] private Button victoryMainMenuButton;
        [SerializeField] private Text chronicleSummaryText;

        private Text runtimeChronicleText;
        private float timeScaleBeforeShow = 1f;
        private CursorState cursorBeforeShow;

        /// <summary>True khi một màn kết quả đang hiện. Menu tạm dừng không mở được lúc này.</summary>
        public static bool IsOpen { get; private set; }

        /// <summary>Opt-in hook fired whenever defeat or victory screen is presented (isVictory).</summary>
        public static event Action<GameResultScreen, bool> ResultShown;

        public string CurrentChronicleSummary { get; private set; } = string.Empty;

        private void Awake()
        {
            if (defeatPanel != null) defeatPanel.SetActive(false);
            if (victoryPanel != null) victoryPanel.SetActive(false);
            if (defeatRetryButton != null)
            {
                if (gameObject.scene.name == SceneNames.ARArena)
                    defeatRetryButton.onClick.AddListener(SceneLoader.StartARArena);
                else
                    defeatRetryButton.onClick.AddListener(SceneLoader.StartNewRun);
            }
            // Qua màn: về sảnh, giữ xu và túi đồ để mua thêm rồi vào ngục tiếp.
            if (victoryRetryButton != null)
            {
                victoryRetryButton.onClick.AddListener(SceneLoader.LoadLobby);
            }
            if (defeatMainMenuButton != null)
            {
                defeatMainMenuButton.onClick.AddListener(SceneLoader.LoadMainMenu);
            }
            if (victoryMainMenuButton != null)
            {
                victoryMainMenuButton.onClick.AddListener(SceneLoader.LoadMainMenu);
            }
        }

        private void OnDestroy()
        {
            if (IsOpen)
            {
                IsOpen = false;
                Time.timeScale = 1f;
            }
        }

        public void SetChronicleSummary(string summaryText)
        {
            CurrentChronicleSummary = summaryText ?? string.Empty;
            ApplyChronicleText(victoryPanel != null && victoryPanel.activeSelf ? victoryPanel : defeatPanel);
        }

        public void ClearChronicleSummary()
        {
            CurrentChronicleSummary = string.Empty;
            if (chronicleSummaryText != null)
            {
                chronicleSummaryText.text = string.Empty;
                chronicleSummaryText.gameObject.SetActive(false);
            }
            if (runtimeChronicleText != null)
            {
                runtimeChronicleText.text = string.Empty;
                runtimeChronicleText.gameObject.SetActive(false);
            }
        }

        [ContextMenu("Show Defeat")]
        public void ShowDefeat() => Show(defeatPanel, defeatRetryButton, false);

        [ContextMenu("Show Victory")]
        public void ShowVictory() => Show(victoryPanel, victoryRetryButton, true);

        [ContextMenu("Hide")]
        public void Hide()
        {
            if (!IsOpen)
            {
                return;
            }

            IsOpen = false;
            if (defeatPanel != null) defeatPanel.SetActive(false);
            if (victoryPanel != null) victoryPanel.SetActive(false);
            Time.timeScale = timeScaleBeforeShow;
            cursorBeforeShow.Restore();
        }

        private void Show(GameObject panel, Button firstSelected, bool isVictory)
        {
            Hide();
            IsOpen = true;
            timeScaleBeforeShow = Time.timeScale;
            Time.timeScale = 0f;
            cursorBeforeShow = CursorState.CaptureAndRelease();
            if (panel != null)
            {
                panel.SetActive(true);
            }
            ApplyChronicleText(panel);
            if (firstSelected != null)
            {
                MenuUtility.Select(firstSelected);
            }
            ResultShown?.Invoke(this, isVictory);
        }

        private void ApplyChronicleText(GameObject targetPanel)
        {
            bool hasText = !string.IsNullOrEmpty(CurrentChronicleSummary);
            if (chronicleSummaryText != null)
            {
                chronicleSummaryText.text = CurrentChronicleSummary;
                chronicleSummaryText.gameObject.SetActive(hasText);
                return;
            }

            if (!hasText)
            {
                if (runtimeChronicleText != null)
                {
                    runtimeChronicleText.text = string.Empty;
                    runtimeChronicleText.gameObject.SetActive(false);
                }
                return;
            }

            if (targetPanel == null)
            {
                return;
            }

            if (runtimeChronicleText == null)
            {
                var go = new GameObject("ChronicleSummaryOptIn", typeof(RectTransform), typeof(Text));
                go.transform.SetParent(targetPanel.transform, false);
                var rt = go.GetComponent<RectTransform>();
                rt.anchorMin = new Vector2(0.15f, 0.04f);
                rt.anchorMax = new Vector2(0.85f, 0.28f);
                rt.offsetMin = Vector2.zero;
                rt.offsetMax = Vector2.zero;
                runtimeChronicleText = go.GetComponent<Text>();
                runtimeChronicleText.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                runtimeChronicleText.fontSize = 18;
                runtimeChronicleText.alignment = TextAnchor.MiddleCenter;
                runtimeChronicleText.color = new Color(0.95f, 0.90f, 0.78f, 1f);
            }
            else if (runtimeChronicleText.transform.parent != targetPanel.transform)
            {
                runtimeChronicleText.transform.SetParent(targetPanel.transform, false);
            }

            runtimeChronicleText.text = CurrentChronicleSummary;
            runtimeChronicleText.gameObject.SetActive(true);
        }
    }
}
