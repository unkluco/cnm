using LightSouls.Common;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LightSouls.UI
{
    /// <summary>
    /// Chuyển Scene từ giao diện. Luôn trả Time.timeScale về 1 trước khi chuyển, vì menu tạm dừng
    /// và màn kết quả đặt timeScale = 0.
    /// </summary>
    public static class SceneLoader
    {
        public const float DefaultFixedDeltaTime = 0.02f;

        public static void LoadMainMenu()
        {
            RunState.EndRun(RunEndReason.Abandoned);
            RunState.RequestCloudSave();
            Load(SceneNames.MainMenu);
        }

        public static void LoadGame() => Load(SceneNames.Game);

        public static void LoadARArena() => Load(SceneNames.ARArena);

        /// <summary>Về sảnh, giữ nguyên lượt chơi (xu, túi đồ) và đồng bộ bản lưu nếu đã đăng nhập.</summary>
        public static void LoadLobby()
        {
            RunState.RequestCloudSave();
            Load(SceneNames.Lobby);
        }

        /// <summary>
        /// Bắt đầu lượt chơi mới từ đầu: xóa xu, túi đồ và ngục đã chọn trong RunState (nạp lại bản lưu cloud nếu đã đăng nhập) rồi vào sảnh.
        /// Dùng cho nút Chơi ở menu chính và nút Chơi lại ở màn Thua.
        /// </summary>
        public static void StartNewRun()
        {
            RunState.Reset();
            RunState.NotifyNewRunStarting();
            Load(SceneNames.Lobby);
        }

        public static void StartARArena()
        {
            RunState.Reset();
            LoadARArena();
        }

        public static void QuitGame()
        {
            Time.timeScale = 1f;
            Time.fixedDeltaTime = DefaultFixedDeltaTime;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }

        private static void Load(string sceneName)
        {
            Time.timeScale = 1f;
            Time.fixedDeltaTime = DefaultFixedDeltaTime;
            SceneManager.LoadScene(sceneName);
        }
    }
}
