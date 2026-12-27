using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LightSouls.UI
{
    /// <summary>
    /// Menu chính trong Scene MainMenu: nút Chơi nạp Scene Game, nút Cài đặt mở màn Cài đặt, nút Thoát thoát game.
    /// </summary>
    public class MainMenuController : MonoBehaviour
    {
        [SerializeField] private Button playButton;
        [SerializeField] private Button settingsButton;
        [SerializeField] private Button quitButton;

        [Tooltip("Để trống thì tự tìm SettingsScreen trong Scene.")]
        [SerializeField] private SettingsScreen settingsScreen;

        private void Awake()
        {
            if (settingsScreen == null)
            {
                settingsScreen = FindAnyObjectByType<SettingsScreen>(FindObjectsInactive.Include);
            }

            if (playButton != null)
            {
                playButton.onClick.AddListener(SceneLoader.StartNewRun);
            }
            AddARArenaButton();
            if (quitButton != null)
            {
                quitButton.onClick.AddListener(SceneLoader.QuitGame);
            }
            if (settingsButton != null)
            {
                settingsButton.onClick.AddListener(OpenSettings);
                settingsButton.gameObject.SetActive(settingsScreen != null);
            }
        }

        private void AddARArenaButton()
        {
            if (playButton == null || !Application.CanStreamedLevelBeLoaded(Common.SceneNames.ARArena))
            {
                return;
            }

            var parent = playButton.transform.parent;
            if (parent != null && parent.Find("Button_ARArena") != null)
            {
                return;
            }

            var arGo = Instantiate(playButton.gameObject, parent);
            arGo.name = "Button_ARArena";
            arGo.transform.SetSiblingIndex(playButton.transform.GetSiblingIndex() + 1);

            var arButton = arGo.GetComponent<Button>();
            if (arButton != null)
            {
                arButton.onClick = new Button.ButtonClickedEvent();
                arButton.onClick.AddListener(SceneLoader.StartARArena);
            }

            var tmp = arGo.GetComponentInChildren<TMP_Text>(true);
            if (tmp != null) tmp.text = "ĐẤU TRƯỜNG AR";
            var legacyText = arGo.GetComponentInChildren<Text>(true);
            if (legacyText != null) legacyText.text = "ĐẤU TRƯỜNG AR";
        }

        private void Start()
        {
            Time.timeScale = 1f;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            if (playButton != null)
            {
                MenuUtility.Select(playButton);
            }
        }

        private void OpenSettings()
        {
            if (settingsScreen != null)
            {
                settingsScreen.Open(settingsButton);
            }
        }
    }
}
