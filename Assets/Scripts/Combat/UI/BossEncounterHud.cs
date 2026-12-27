using System.Collections.Generic;
using LightSouls.Combat.Bosses;
using LightSouls.Common;
using UnityEngine;
using UnityEngine.UI;

namespace LightSouls.Combat.UI
{
    /// <summary>Large, non-interactive encounter bar below the existing coin panel on landscape mobile screens.</summary>
    public sealed class BossEncounterHud : MonoBehaviour
    {
        private static readonly List<BossEncounterHud> ActiveHuds = new List<BossEncounterHud>(4);

        private BossEnemy boss;
        private HealthComponent health;
        private DarkVitalityBar bar;
        private Canvas canvas;
        private RectTransform panelRect;
        private GameObject adaptationPlate;
        private Image adaptationBack;
        private Text phaseText, skillText, hpText, adaptationText;

        public BossEnemy Boss => boss;
        public float HealthRatio => bar != null ? bar.Ratio : 0f;
        public bool IsAdaptationBannerVisible => adaptationPlate != null && adaptationPlate.activeSelf;
        public string AdaptationBannerText => adaptationText != null ? adaptationText.text : string.Empty;
        public float PanelAnchoredY => panelRect != null ? panelRect.anchoredPosition.y : 0f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetActiveHuds()
        {
            ActiveHuds.Clear();
        }

        public static BossEncounterHud Create(BossEnemy boss)
        {
            if (boss == null) return null;
            var go = new GameObject("BossEncounterHUD", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
            var hud = go.AddComponent<BossEncounterHud>();
            hud.Build(boss);
            return hud;
        }

        private static void RepositionActiveHuds()
        {
            for (int i = ActiveHuds.Count - 1; i >= 0; i--)
            {
                if (ActiveHuds[i] == null)
                {
                    ActiveHuds.RemoveAt(i);
                }
            }

            for (int i = 0; i < ActiveHuds.Count; i++)
            {
                BossEncounterHud hud = ActiveHuds[i];
                if (hud.panelRect != null)
                {
                    hud.panelRect.anchoredPosition = new Vector2(0f, -65f - i * 104f);
                }
            }
        }

        private void Build(BossEnemy owner)
        {
            boss = owner;
            health = owner.GetComponent<HealthComponent>();
            canvas = GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 16;
            var scaler = GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1366, 768);
            scaler.matchWidthOrHeight = .5f;

            panelRect = DarkVitalityBar.Rect(transform, "BossPlate", Vector2.zero, new Vector2(532, 76));
            panelRect.anchorMin = panelRect.anchorMax = new Vector2(.5f, 1f);
            panelRect.pivot = new Vector2(.5f, 1f);
            var back = DarkVitalityBar.Image(panelRect, "PanelFrame", Vector2.zero, new Vector2(532, 76), new Color(1, 1, 1, .96f));
            DarkFantasyTheme.SetFrame(back, DarkFantasyTheme.PanelFrame, new Color(1, 1, 1, .96f), Image.Type.Sliced);
            Color accent = owner.Definition.Accent;
            // A restrained elemental crest at both ends of the nameplate.
            foreach (int s in new[] { -1, 1 })
            {
                var rim = DarkVitalityBar.Image(panelRect, "Crest", new Vector2(s * 239, 21), new Vector2(15, 15), DarkFantasyTheme.Gold);
                rim.rectTransform.localRotation = Quaternion.Euler(0, 0, 45);
                var gem = DarkVitalityBar.Image(panelRect, "Crest_Gem", new Vector2(s * 239, 21), new Vector2(9, 9), accent);
                gem.rectTransform.localRotation = Quaternion.Euler(0, 0, 45);
            }
            DarkVitalityBar.Label(panelRect, "BossName", owner.DisplayName, new Vector2(0, 21), new Vector2(452, 25), 21, DarkFantasyTheme.Ivory, bold: true);
            bar = DarkVitalityBar.Create(panelRect, new Vector2(0, -1), new Vector2(478, 19), accent, true);
            phaseText = DarkVitalityBar.Label(panelRect, "Phase", "GIAI ĐOẠN I", new Vector2(-162, -23), new Vector2(155, 20), 13, DarkFantasyTheme.Gold, TextAnchor.MiddleLeft, true);
            skillText = DarkVitalityBar.Label(panelRect, "CastName", "", new Vector2(0, -23), new Vector2(220, 20), 15, Color.Lerp(accent, DarkFantasyTheme.Ivory, .27f), bold: true);
            hpText = DarkVitalityBar.Label(panelRect, "HitPoints", "", new Vector2(176, -23), new Vector2(128, 20), 13, DarkFantasyTheme.Ivory, TextAnchor.MiddleRight);

            RectTransform adaptRect = DarkVitalityBar.Rect(panelRect, "AdaptationPlate", new Vector2(0f, -54f), new Vector2(532f, 24f));
            adaptationPlate = adaptRect.gameObject;
            adaptationBack = DarkVitalityBar.Image(adaptRect, "AdaptBg", Vector2.zero, new Vector2(532f, 24f), new Color(0.08f, 0.09f, 0.14f, 0.90f));
            adaptationText = DarkVitalityBar.Label(adaptRect, "AdaptLabel", string.Empty, Vector2.zero, new Vector2(512f, 22f), 12, DarkFantasyTheme.Gold, TextAnchor.MiddleCenter, true);
            adaptationPlate.SetActive(false);

            if (!ActiveHuds.Contains(this))
            {
                ActiveHuds.Add(this);
            }
            RepositionActiveHuds();

            health.OnHealthChanged += HandleHealth;
            health.Died += HandleDied;
            boss.StateChanged += HandleState;
            bar.SetHealth(health.CurrentHealth, health.MaxHealth, true);
            HandleHealth(health.CurrentHealth, health.MaxHealth);
            HandleState(boss);
        }

        private void HandleHealth(float current, float max)
        {
            bar.SetHealth(current, max);
            hpText.text = $"{Mathf.CeilToInt(current)} / {Mathf.CeilToInt(max)}";
        }

        private void HandleState(BossEnemy current)
        {
            phaseText.text = current.Phase == 2 ? "GIAI ĐOẠN II" : "GIAI ĐOẠN I";
            phaseText.color = current.Phase == 2 ? Color.Lerp(current.Definition.Accent, DarkFantasyTheme.Ivory, .24f) : DarkFantasyTheme.Gold;
            skillText.text = current.IsCasting
                ? current.CurrentSkillName + (current.CurrentStageCount > 1 ? $" · {current.ActiveStage}/{current.CurrentStageCount}" : "")
                : current.IsClashStaggered ? "Choáng · Phá Ấn!" : (current.Phase == 2 ? "Thức tỉnh" : "Đang quan sát");

            if (adaptationPlate != null && adaptationText != null)
            {
                if (current.HasAdaptation)
                {
                    BossAdaptationSpec spec = current.ActiveAdaptation;
                    adaptationPlate.SetActive(true);
                    adaptationText.text = spec.GetLocalizedHudLine();
                    adaptationText.color = Color.Lerp(spec.AccentColor, DarkFantasyTheme.Ivory, 0.35f);
                    if (adaptationBack != null)
                    {
                        Color bg = Color.Lerp(new Color(0.08f, 0.09f, 0.14f, 0.92f), spec.AccentColor, 0.18f);
                        bg.a = 0.92f;
                        adaptationBack.color = bg;
                    }
                }
                else
                {
                    adaptationPlate.SetActive(false);
                }
            }
        }

        private void HandleDied(IDamageable _)
        {
            canvas.enabled = false;
            Destroy(gameObject);
        }

        private void Update()
        {
            if (boss == null || boss.IsDead || !boss.gameObject.activeInHierarchy)
            {
                Destroy(gameObject);
                return;
            }
            if (bar != null) bar.Tick(Time.deltaTime);
        }

        private void OnDestroy()
        {
            ActiveHuds.Remove(this);
            RepositionActiveHuds();
            if (health != null)
            {
                health.OnHealthChanged -= HandleHealth;
                health.Died -= HandleDied;
            }
            if (boss != null)
            {
                boss.StateChanged -= HandleState;
            }
        }
    }
}
