using LightSouls.Combat.Runes;
using LightSouls.Combat.UI;
using LightSouls.Common;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.ARFoundation;

namespace LightSouls.AR
{
    /// <summary>
    /// Giao diện điều khiển chế độ Tabletop AR:
    /// - Dải trạng thái AR trên cùng giữa.
    /// - Dải nút thao tác gọn ở góc trên phải (cao >= 96px, né các vùng Combat HUD).
    /// - Nút CTA đặt đấu trường khi đang quét mặt phẳng.
    /// - Bảng Thông số trực tiếp (FPS, AR Mode, số mặt phẳng, kết quả & độ trễ AI Rune).
    /// </summary>
    public sealed class ARArenaHud : MonoBehaviour
    {
        [SerializeField] private ARTabletopAnchorRig anchorRig;
        [SerializeField] private ARArenaBootstrap bootstrap;

        private Canvas canvas;
        private Text statusLabel;
        private Text modeButtonLabel;
        private Text adjustButtonLabel;
        private Text telemetryLabel;
        private GameObject placeCtaButton;
        private Button placeCtaButtonComp;
        private Text placeCtaLabel;
        private GameObject manipulationToolbar;
        private GameObject telemetryPanel;
        private bool showTelemetry;

        private void Start()
        {
            BuildCanvas();
        }

        private void Update()
        {
            if (anchorRig == null) return;

            if (statusLabel != null)
            {
                statusLabel.text = anchorRig.StatusSummary;
            }

            if (placeCtaButton != null)
            {
                bool shouldShow = !anchorRig.IsPlaced;
                if (placeCtaButton.activeSelf != shouldShow) placeCtaButton.SetActive(shouldShow);

                if (shouldShow && placeCtaLabel != null && placeCtaButtonComp != null)
                {
                    if (anchorRig.Mode == ARTrackingMode.ARCore && !anchorRig.HasValidReticleTarget)
                    {
                        placeCtaButtonComp.interactable = false;
                        placeCtaLabel.text = "ĐANG QUÉT MẶT BÀN...";
                    }
                    else if (anchorRig.Mode == ARTrackingMode.ARCore && anchorRig.CurrentReticleSurfaceLevel == TabletopSurfaceLevel.LowFloor)
                    {
                        placeCtaButtonComp.interactable = true;
                        placeCtaLabel.text = "ĐẶT TẠI VÒNG NGẮM (MẶT SÀN)";
                    }
                    else
                    {
                        placeCtaButtonComp.interactable = true;
                        placeCtaLabel.text = "ĐẶT TẠI VÒNG NGẮM (MẶT BÀN)";
                    }
                }
            }

            if (modeButtonLabel != null && bootstrap != null)
            {
                modeButtonLabel.text = bootstrap.IsBossMode ? "Chế độ: Boss" : "Chế độ: Quái";
            }

            if (adjustButtonLabel != null)
            {
                adjustButtonLabel.transform.parent.gameObject.SetActive(anchorRig.IsPlaced);
                adjustButtonLabel.text = anchorRig.IsManipulationMode ? "Khóa AR" : "Chỉnh AR";
            }

            if (manipulationToolbar != null)
            {
                bool showManip = anchorRig.IsPlaced && anchorRig.IsManipulationMode;
                if (manipulationToolbar.activeSelf != showManip)
                {
                    manipulationToolbar.SetActive(showManip);
                }
            }

            if (showTelemetry && telemetryLabel != null)
            {
                UpdateTelemetryText();
            }
        }

        private void UpdateTelemetryText()
        {
            float fps = bootstrap != null ? bootstrap.CurrentFps : 0f;
            string modeName = anchorRig.Mode.ToString();
            Vector2 plane = anchorRig.LargestPlaneSize;
            string runeInfo = "Chưa vẽ";

            if (bootstrap != null && bootstrap.LatestRuneMatch.HasValue)
            {
                RuneMatch m = bootstrap.LatestRuneMatch.Value;
                runeInfo = $"{m.Status} | {RuneGlyphs.Id(m.Glyph)} ({m.Score:0.00}, {m.Milliseconds:0.0}ms)";
            }

            telemetryLabel.text =
                $"FPS: {fps:0.0}   |   AR: {modeName}   |   Session: {ARSession.state}   |   Anchor: {(anchorRig.HasActiveAnchor ? $"OK ({anchorRig.ActiveAnchorTrackingState})" : "NULL")}\n" +
                $"Mặt phẳng: {anchorRig.DetectedPlaneCount} ({plane.x:0.00}×{plane.y:0.00}m)   |   Scale: {anchorRig.CurrentOriginScale:0.0}x   |   Yaw: {anchorRig.UserYawOffsetDegrees:0}°\n" +
                $"Đấu trường: {(bootstrap != null ? bootstrap.ActiveArenaLabel : "-")}   |   Địch: {(bootstrap != null ? bootstrap.AliveEnemyCount : 0)}\n" +
                $"DL Backend: {(bootstrap != null ? bootstrap.ActiveRuneBackend.ToString() : "-")}   |   Rune: {runeInfo}";
        }

        private void BuildCanvas()
        {
            var canvasGo = new GameObject("UI_ARArenaOverlay", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasGo.transform.SetParent(transform, false);
            canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 7;

            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;

            var safeGo = new GameObject("SafeArea", typeof(RectTransform), typeof(SafeAreaFitter));
            safeGo.transform.SetParent(canvasGo.transform, false);
            var safeRect = (RectTransform)safeGo.transform;
            safeRect.anchorMin = Vector2.zero;
            safeRect.anchorMax = Vector2.one;
            safeRect.offsetMin = Vector2.zero;
            safeRect.offsetMax = Vector2.zero;

            // Banner trạng thái đặt dưới dải nút trên phải (tránh đè thanh máu góc trên trái và dải nút trên phải)
            var statusImg = DarkVitalityBar.Image(safeRect, "AR_StatusBanner", new Vector2(0f, -124f), new Vector2(780f, 56f), DarkFantasyTheme.Panel);
            statusImg.rectTransform.anchorMin = statusImg.rectTransform.anchorMax = new Vector2(0.5f, 1f);
            statusImg.rectTransform.pivot = new Vector2(0.5f, 1f);
            DarkFantasyTheme.FramePanel(statusImg, DarkFantasyTheme.Panel);
            statusLabel = DarkVitalityBar.Label(statusImg.transform, "Text", "Đang khởi tạo AR...", Vector2.zero, new Vector2(750f, 46f), 22, DarkFantasyTheme.Ivory, TextAnchor.MiddleCenter, true);

            // Dải nút thao tác trên cùng bên phải (cao 96px theo chuẩn mobile Conventions)
            var barGo = new GameObject("AR_TopRightControls", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            barGo.transform.SetParent(safeRect, false);
            var barRect = (RectTransform)barGo.transform;
            barRect.anchorMin = barRect.anchorMax = barRect.pivot = new Vector2(1f, 1f);
            barRect.anchoredPosition = new Vector2(-178f, -20f);
            barRect.sizeDelta = new Vector2(960f, 96f);

            var layout = barGo.GetComponent<HorizontalLayoutGroup>();
            layout.spacing = 10f;
            layout.childAlignment = TextAnchor.MiddleRight;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = true;

            adjustButtonLabel = CreateButton(barRect, "Chỉnh AR", 130f, DarkFantasyTheme.Selected, () => anchorRig?.ToggleManipulationMode());
            CreateButton(barRect, "Đặt lại AR", 145f, DarkFantasyTheme.Action, () => anchorRig?.Reanchor());
            CreateButton(barRect, "−", 96f, DarkFantasyTheme.Slot, () => anchorRig?.AdjustScale(-0.15f));
            CreateButton(barRect, "+", 96f, DarkFantasyTheme.Slot, () => anchorRig?.AdjustScale(0.15f));
            modeButtonLabel = CreateButton(barRect, "Chế độ: Boss", 170f, DarkFantasyTheme.Selected, () => bootstrap?.ToggleEncounterMode());
            CreateButton(barRect, "Thông số", 130f, DarkFantasyTheme.Panel, ToggleTelemetry);
            CreateButton(barRect, "Menu", 105f, DarkFantasyTheme.Danger, () => bootstrap?.ReturnToMainMenu());

            // Thanh công cụ Di chuyển / Xoay / Thu phóng chủ động (chỉ bật khi người chơi bấm Chỉnh AR)
            var manipGo = new GameObject("AR_ManipulationToolbar", typeof(RectTransform), typeof(HorizontalLayoutGroup));
            manipGo.transform.SetParent(safeRect, false);
            var manipRect = (RectTransform)manipGo.transform;
            manipRect.anchorMin = manipRect.anchorMax = new Vector2(0.5f, 0f);
            manipRect.pivot = new Vector2(0.5f, 0f);
            manipRect.anchoredPosition = new Vector2(0f, 150f);
            manipRect.sizeDelta = new Vector2(920f, 96f);

            var manipLayout = manipGo.GetComponent<HorizontalLayoutGroup>();
            manipLayout.spacing = 12f;
            manipLayout.childAlignment = TextAnchor.MiddleCenter;
            manipLayout.childForceExpandWidth = false;
            manipLayout.childForceExpandHeight = true;

            CreateButton(manipRect, "Xoay -15°", 150f, DarkFantasyTheme.Slot, () => anchorRig?.RotateArena(-15f));
            CreateButton(manipRect, "Xoay +15°", 150f, DarkFantasyTheme.Slot, () => anchorRig?.RotateArena(15f));
            CreateButton(manipRect, "Thu nhỏ −", 145f, DarkFantasyTheme.Slot, () => anchorRig?.AdjustScale(-0.15f));
            CreateButton(manipRect, "Phóng to +", 145f, DarkFantasyTheme.Slot, () => anchorRig?.AdjustScale(0.15f));
            CreateButton(manipRect, "Khóa vị trí", 175f, DarkFantasyTheme.Success, () => anchorRig?.SetManipulationMode(false));
            manipulationToolbar = manipGo;
            manipulationToolbar.SetActive(false);

            // Nút CTA lớn chính giữa đáy khi đang quét bàn
            var ctaBtn = CreateStandaloneButton(safeRect, "Button_PlaceArena", "ĐẶT TẠI VÒNG NGẮM (MẶT BÀN)", new Vector2(0f, 160f), new Vector2(520f, 108f), DarkFantasyTheme.Success, () => anchorRig?.PlaceAtBestSurfaceOrCenter(), out placeCtaLabel);
            var ctaRect = (RectTransform)ctaBtn.transform;
            ctaRect.anchorMin = ctaRect.anchorMax = new Vector2(0.5f, 0f);
            ctaRect.pivot = new Vector2(0.5f, 0f);
            placeCtaButton = ctaBtn;
            placeCtaButtonComp = ctaBtn.GetComponent<Button>();

            // Bảng thông số benchmark (ẩn mặc định)
            var telImg = DarkVitalityBar.Image(safeRect, "AR_TelemetryPanel", new Vector2(0f, -190f), new Vector2(820f, 148f), DarkFantasyTheme.Ink);
            telImg.rectTransform.anchorMin = telImg.rectTransform.anchorMax = new Vector2(0.5f, 1f);
            telImg.rectTransform.pivot = new Vector2(0.5f, 1f);
            DarkFantasyTheme.FramePanel(telImg, DarkFantasyTheme.Ink);
            telemetryLabel = DarkVitalityBar.Label(telImg.transform, "TelemetryText", "", Vector2.zero, new Vector2(780f, 128f), 20, DarkFantasyTheme.Gold, TextAnchor.MiddleLeft, false);
            telemetryPanel = telImg.gameObject;
            telemetryPanel.SetActive(false);
        }

        private void ToggleTelemetry()
        {
            showTelemetry = !showTelemetry;
            if (telemetryPanel != null) telemetryPanel.SetActive(showTelemetry);
        }

        private static Text CreateButton(RectTransform parent, string text, float width, Color tint, UnityEngine.Events.UnityAction onClick)
        {
            var go = new GameObject($"Btn_{text}", typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            var le = go.GetComponent<LayoutElement>();
            le.preferredWidth = width;
            le.minHeight = 96f;

            var img = go.GetComponent<Image>();
            img.raycastTarget = true;
            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            DarkFantasyTheme.FrameButton(btn, tint);
            btn.onClick.AddListener(onClick);

            return DarkVitalityBar.Label(go.transform, "Label", text, Vector2.zero, new Vector2(width - 14f, 80f), 22, DarkFantasyTheme.Ivory, TextAnchor.MiddleCenter, true);
        }

        private static GameObject CreateStandaloneButton(RectTransform parent, string name, string text, Vector2 pos, Vector2 size, Color tint, UnityEngine.Events.UnityAction onClick, out Text label)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            var rt = (RectTransform)go.transform;
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;

            var img = go.GetComponent<Image>();
            img.raycastTarget = true;
            var btn = go.GetComponent<Button>();
            btn.targetGraphic = img;
            DarkFantasyTheme.FrameButton(btn, tint);
            btn.onClick.AddListener(onClick);

            label = DarkVitalityBar.Label(go.transform, "Label", text, Vector2.zero, size - new Vector2(24f, 16f), 25, DarkFantasyTheme.Ivory, TextAnchor.MiddleCenter, true);
            return go;
        }
    }
}
