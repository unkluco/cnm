using System;
using System.Collections.Generic;
using LightSouls.Combat.Juice;
using LightSouls.Combat.Runes;
using LightSouls.Combat.Weapons;
using LightSouls.Common;
using LightSouls.Common.Localization;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace LightSouls.Combat.UI
{
    /// <summary>One offline model session per game, shared across lobby/dungeon transitions.</summary>
    internal static class RuneInferenceRuntime
    {
        private static RuneClassifier classifier;
        private static bool warmingStarted;
        public static bool Busy=>classifier!=null&&classifier.Busy;
        public static bool IsFloat16Quantized=>classifier!=null&&classifier.IsFloat16Quantized;
        public static RuneClassifier Get()=>classifier??=new RuneClassifier(RuneBackend.Auto,true);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            Dispose();warmingStarted=false;
            RuneCastingHud.ResetActiveInstance();
            Application.quitting-=Dispose;Application.quitting+=Dispose;
        }

        private static void Dispose(){classifier?.Dispose();classifier=null;}

        public static async void WarmUp()
        {
            if(warmingStarted||Application.isBatchMode)return;
            warmingStarted=true;
            try
            {
                await Get().RecognizeAsync(RuneGlyphs.Example(RuneGlyph.Slash),RuneReferenceBank.AllMask,
                    RuneRecognitionDefaults.GameplayThreshold,RuneRecognitionDefaults.Margin);
            }
            catch(Exception ex){Debug.LogWarning("Rune warm-up: "+ex.Message);}
        }
    }

    /// <summary>Touch/mouse casting surface, four weapon skills and one shared dodge reference.</summary>
    public sealed class RuneCastingHud:MonoBehaviour
    {
        private static readonly Color Teal=new Color32(117,232,217,255);
        private static readonly Color Reject=new Color32(248,133,117,255);
        private static readonly Color Accept=new Color32(176,249,185,255);
        // New default matches the tested Rune Lab configuration. Reset the
        // previous experimental preference once, then persist player choices.
        private const string SensitivityKey="lightsouls.rune.flexible.v2";
        private PlayerController player;
        private WeaponDataSO shownWeapon;
        private IReadOnlyList<RuneSkill> shownKit=Array.Empty<RuneSkill>();
        private RectTransform root,interact,useRect;
        private GameObject useButton;
        private Image useIcon;
        private Vector2 interactOriginal;
        private Text useLabel,title,status,sensitivityLabel,padHint,soulLightLabel;
        private Image padFrame,soulLightFill;
        private SoulLightController soulLight;
        private RuneGesturePad pad;
        private readonly Card[] cards=new Card[RuneSkillCatalog.SkillsPerWeapon];
        private bool flexible,processing,hadSurface;
        private bool useOpenSetProfile=true,openSetProfileAttempted;
        private LoadedOpenSetProfile loadedOpenSetProfile;
        private bool personalSigilAttempted;
        private PersonalSigilRecord enrolledPersonalSigil;
        private float messageUntil,lastRefresh,nextLiveHintTime;
        private string lastLiveHintTitle=string.Empty;
        private int lastClashTenths=-1;
        private RuneGlyph lastClashGlyph;
        private bool lastClashShown,lastIdleBusyShown;
        private int requestToken,pendingRevision;
        private WeaponDataSO pendingWeapon;
        private bool pendingCanceled;

        public static RuneCastingHud ActiveInstance{get;private set;}
        internal static void ResetActiveInstance(){ActiveInstance=null;}

        private sealed class Card
        {
            public Image Frame,Shade;
            public RawImage Glyph;
            public Text Name,Cooldown;
            public RuneSkill Skill;
            public int LastCooldownTenths=-1;
        }

        private PlayerCombat Combat=>player!=null?player.Combat:null;
        public RectTransform Panel=>root;
        public RuneGesturePad Pad=>pad;
        public int VisibleSkillCount=>shownKit.Count;
        public bool IsProcessing=>processing;
        public RuneMatch LastMatch{get;private set;}
        public RuneFeedbackMessage LastFeedback{get;private set;}
        public string CurrentStatusText=>status!=null?status.text:string.Empty;
        public bool LastCastSucceeded{get;private set;}
        public bool UseOpenSetProfile=>useOpenSetProfile;
        public bool OpenSetProfileActive=>useOpenSetProfile&&loadedOpenSetProfile.IsValid;
        public bool IsFloat16Quantized=>RuneInferenceRuntime.Get().IsFloat16Quantized;
        public float Threshold=>flexible?RuneRecognitionDefaults.FlexibleThreshold:RuneRecognitionDefaults.StrictThreshold;
        public bool CanBeginStroke=>Combat!=null&&Combat.RuneInputReady&&!processing&&!RuneInferenceRuntime.Busy;

        private void Awake()
        {
            ActiveInstance=this;
            if(useOpenSetProfile)EnsureOpenSetProfileLoaded();
        }
        private void OnEnable(){ActiveInstance=this;}

        public void SetOpenSetProfileEnabled(bool enabled)
        {
            useOpenSetProfile=enabled;
            if(enabled&&!openSetProfileAttempted)EnsureOpenSetProfileLoaded();
        }

        private bool EnsureOpenSetProfileLoaded()
        {
            if(loadedOpenSetProfile.IsValid)return true;
            if(openSetProfileAttempted)return false;
            openSetProfileAttempted=true;
            if(!RuneOpenSetProfileLoader.TryLoadFromResources(out loadedOpenSetProfile,out string err))
            {
                Debug.LogWarning("Rune open-set profile unavailable: "+err);
                return false;
            }
            return loadedOpenSetProfile.IsValid;
        }

        private bool EnsurePersonalSigilLoaded()
        {
            if(enrolledPersonalSigil!=null&&enrolledPersonalSigil.IsValid)return true;
            if(personalSigilAttempted)return false;
            personalSigilAttempted=true;
            var store=new PersonalSigilStore();
            if(store.TryLoad(out var record,out _))
            {
                enrolledPersonalSigil=record;
                return true;
            }
            return false;
        }

        private static string FormatFeedbackText(RuneFeedbackMessage fb)=>
            string.IsNullOrEmpty(fb.Hint)?fb.Title:fb.Title+" · "+fb.Hint;

        public static RuneCastingHud Create(Transform safeArea,GameObject attack,Text attackLabel,RectTransform dash,RectTransform interact)
        {
            var host=new GameObject("RuneCastingHUD",typeof(RectTransform),typeof(RuneCastingHud));
            host.transform.SetParent(safeArea,false);
            var hud=host.GetComponent<RuneCastingHud>();
            hud.Build(attack,attackLabel,dash,interact);
            return hud;
        }

        private void Build(GameObject attack,Text attackLabel,RectTransform dashButton,RectTransform interactButton)
        {
            if(useOpenSetProfile)EnsureOpenSetProfileLoaded();
            useButton=attack;useLabel=attackLabel;interact=interactButton;
            useRect=attack!=null?attack.transform as RectTransform:null;
            useIcon=attack!=null?attack.transform.Find("Icon")?.GetComponent<Image>():null;
            if(dashButton!=null)dashButton.gameObject.SetActive(false);
            if(interact!=null)interactOriginal=interact.anchoredPosition;
            flexible=PlayerPrefs.GetInt(SensitivityKey,RuneRecognitionDefaults.DefaultFlexible?1:0)==1;
            // Keep this on the right thumb side, above and outside the central hotbar.
            root=DarkVitalityBar.Rect(transform,"RuneSurface",Vector2.zero,new Vector2(560,610));
            root.anchorMin=root.anchorMax=root.pivot=new Vector2(1,0);
            root.anchoredPosition=new Vector2(-24,106);
            RectTransform host=(RectTransform)transform;
            host.anchorMin=Vector2.zero;host.anchorMax=Vector2.one;host.offsetMin=host.offsetMax=Vector2.zero;

            var header=DarkVitalityBar.Image(root,"RuneHeader",new Vector2(0,281),new Vector2(552,42),DarkFantasyTheme.Ink);
            DarkFantasyTheme.FramePanel(header,new Color32(26,35,47,242));
            var soulBg=DarkVitalityBar.Image(root,"SoulLightBar",new Vector2(0,313),new Vector2(552,18),new Color32(16,22,30,235));
            DarkFantasyTheme.FramePanel(soulBg,new Color32(22,30,42,240));
            soulLightFill=DarkVitalityBar.Image(soulBg.transform,"SoulLightFill",Vector2.zero,new Vector2(544,12),DarkFantasyTheme.Gold);
            soulLightFill.type=Image.Type.Filled;
            soulLightFill.fillMethod=Image.FillMethod.Horizontal;
            soulLightFill.fillOrigin=0;
            soulLightFill.fillAmount=0.4f;
            soulLightLabel=DarkVitalityBar.Label(soulBg.transform,"SoulLightLabel","Hồn Quang",Vector2.zero,new Vector2(536,16),12,DarkFantasyTheme.Ivory,bold:true);
            title=DarkVitalityBar.Label(header.transform,"WeaponRunes","ẤN THUẬT",new Vector2(-48,0),new Vector2(430,33),20,DarkFantasyTheme.Gold,TextAnchor.MiddleLeft,true);
            var sensitivity=DarkVitalityBar.Image(header.transform,"Sensitivity",new Vector2(222,0),new Vector2(96,31),DarkFantasyTheme.Action);
            sensitivity.raycastTarget=true;
            var button=sensitivity.gameObject.AddComponent<Button>();button.targetGraphic=sensitivity;DarkFantasyTheme.FrameButton(button,DarkFantasyTheme.Action);
            sensitivityLabel=DarkVitalityBar.Label(sensitivity.transform,"Mode","",Vector2.zero,new Vector2(94,27),15,DarkFantasyTheme.Ivory,bold:true);
            button.onClick.AddListener(()=>{if(processing||(pad!=null&&pad.IsDrawing))return;flexible=!flexible;PlayerPrefs.SetInt(SensitivityKey,flexible?1:0);UpdateSensitivity();ShowStatus(flexible?"Thoáng · ngưỡng 80%":"Chặt · ngưỡng 90%",Teal,2f);});
            UpdateSensitivity();

            for(int i=0;i<cards.Length;i++)
            {
                var frame=DarkVitalityBar.Image(root,"RuneSkill"+i,new Vector2(-222f+i*111,210),new Vector2(107,99),DarkFantasyTheme.Slot);
                DarkFantasyTheme.FrameSlot(frame,DarkFantasyTheme.Slot);
                var iconRect=DarkVitalityBar.Rect(frame.transform,"Glyph",new Vector2(0,19),new Vector2(53,53));
                var icon=iconRect.gameObject.AddComponent<RawImage>();icon.raycastTarget=false;
                var name=DarkVitalityBar.Label(frame.transform,"Name","",new Vector2(0,-22),new Vector2(98,32),16,DarkFantasyTheme.Ivory,bold:true);
                var shade=DarkVitalityBar.Image(frame.transform,"CooldownShade",new Vector2(0,19),new Vector2(93,51),new Color(.04f,.07f,.10f,.80f));shade.gameObject.SetActive(false);
                var cd=DarkVitalityBar.Label(shade.transform,"Seconds","",Vector2.zero,new Vector2(90,38),22,DarkFantasyTheme.Gold,bold:true);
                cards[i]=new Card{Frame=frame,Glyph=icon,Name=name,Shade=shade,Cooldown=cd};
            }

            padFrame=DarkVitalityBar.Image(root,"RunePad",new Vector2(64,-58),new Vector2(420,420),new Color32(29,50,61,191));
            DarkFantasyTheme.FramePanel(padFrame,new Color32(29,50,61,205));padFrame.raycastTarget=true;
            // Decorative seal is deliberately dim; only the freehand mesh becomes bright.
            var seal=DarkVitalityBar.Image(padFrame.transform,"Seal",Vector2.zero,new Vector2(349,349),new Color(1,.79f,.43f,.29f));
            if(DarkFantasyTheme.JoystickRing!=null)seal.sprite=DarkFantasyTheme.JoystickRing;
            for(int i=0;i<4;i++)
            {
                float a=i*Mathf.PI*.5f;
                var node=DarkVitalityBar.Image(padFrame.transform,"SealPoint"+i,new Vector2(Mathf.Cos(a)*156,Mathf.Sin(a)*156),new Vector2(10,10),new Color32(218,180,103,163));
                node.rectTransform.localRotation=Quaternion.Euler(0,0,45);
            }
            padHint=DarkVitalityBar.Label(padFrame.transform,"PadHint","VẼ CỔ NGỮ\nThả tay để thi triển",new Vector2(0,-2),new Vector2(310,82),25,new Color32(205,223,223,142),bold:true);
            var inkRect=DarkVitalityBar.Rect(padFrame.transform,"Ink",Vector2.zero,new Vector2(420,420));
            var ink=inkRect.gameObject.AddComponent<RuneInkGraphic>();ink.raycastTarget=false;
            pad=padFrame.gameObject.AddComponent<RuneGesturePad>();pad.Initialize(this,ink);
            status=DarkVitalityBar.Label(root,"RuneStatus","Vẽ một nét theo mẫu",new Vector2(62,-284),new Vector2(420,31),19,DarkFantasyTheme.Muted,bold:true);
            root.gameObject.SetActive(false);
        }

        public void SetPlayer(PlayerController next)
        {
            if(player!=next)
            {
                EndBulletTime();
                UnhookSoulLight();
                requestToken++;pad?.Cancel();player=next;shownWeapon=null;shownKit=Array.Empty<RuneSkill>();
                HookSoulLight();
            }
            if(Combat!=null)Combat.SetRuneInputMode(true);
            Refresh(true);
            if(Combat!=null)RuneInferenceRuntime.WarmUp();
        }

        private void HookSoulLight()
        {
            if(player==null)return;
            soulLight=SoulLightController.GetOrAdd(player.gameObject);
            if(soulLight!=null)
            {
                soulLight.SoulLightChanged+=HandleSoulLightChanged;
                soulLight.BulletTimeChanged+=HandleBulletTimeChanged;
                HandleSoulLightChanged(soulLight.CurrentSoulLight,SoulLightController.MaxSoulLight);
                HandleBulletTimeChanged(soulLight.IsBulletTimeActive);
            }
            player.OnWeaponChanged+=HandlePlayerWeaponChanged;
        }

        private void UnhookSoulLight()
        {
            if(soulLight!=null)
            {
                soulLight.SoulLightChanged-=HandleSoulLightChanged;
                soulLight.BulletTimeChanged-=HandleBulletTimeChanged;
                soulLight=null;
            }
            if(player!=null)player.OnWeaponChanged-=HandlePlayerWeaponChanged;
        }

        private void HandleSoulLightChanged(float current,float max)
        {
            if(soulLightFill!=null)soulLightFill.fillAmount=max>0f?Mathf.Clamp01(current/max):0f;
            if(soulLightLabel!=null)
                soulLightLabel.text=LocalizationService.Format("combat.soul_light","Hồn Quang {0}/{1}",Mathf.RoundToInt(current),Mathf.RoundToInt(max));
        }

        private void HandleBulletTimeChanged(bool active)
        {
            if(soulLightFill!=null)soulLightFill.color=active?Teal:DarkFantasyTheme.Gold;
        }

        private void HandlePlayerWeaponChanged(WeaponDataSO weapon)=>EndBulletTime();

        internal void EndBulletTime()
        {
            if(soulLight!=null)soulLight.EndBulletTime();
        }

        private void OnDisable()
        {
            EndBulletTime();
        }

        private void Update()
        {
            if(Combat!=null&&!Combat.RuneInputMode)Combat.SetRuneInputMode(true);
            if(pad.IsDrawing&&!CanContinueStroke(pad.Revision,pad.Weapon))pad.Cancel();
            if(processing&&!pendingCanceled&&!CanContinueStroke(pendingRevision,pendingWeapon))
            {pendingCanceled=true;requestToken++;pad.ClearInk();ShowStatus("Đã hủy cổ ngữ",DarkFantasyTheme.Muted,.7f);}
            Refresh(false);
            if(root.gameObject.activeSelf&&!processing&&!pad.IsDrawing&&Time.unscaledTime>=messageUntil)
            {
                pad.ClearInk();
                if(RuneClashController.HasActiveClashWindow(out _,out RuneGlyph clashGlyph,out float rem))
                {
                    int clashTenths=Mathf.RoundToInt(rem*10f);
                    if(!lastClashShown||lastClashGlyph!=clashGlyph||lastClashTenths!=clashTenths)
                    {
                        lastClashShown=true;lastClashGlyph=clashGlyph;lastClashTenths=clashTenths;
                        status.text=LocalizationService.Format("combat.clash.prompt","PHÁ ẤN: Vẽ {0} ({1:0.0}s)",RuneGlyphs.Name(clashGlyph),rem);
                        status.color=DarkFantasyTheme.Gold;
                    }
                }
                else
                {
                    bool busy=RuneInferenceRuntime.Busy;
                    if(lastClashShown||lastIdleBusyShown!=busy||string.IsNullOrEmpty(status.text))
                    {
                        lastClashShown=false;lastClashTenths=-1;lastIdleBusyShown=busy;
                        status.text=busy?"Đang chuẩn bị cổ ngữ…":"Vẽ một nét theo mẫu";status.color=DarkFantasyTheme.Muted;
                    }
                }
            }
            if(padHint!=null)padHint.enabled=!pad.HasInk&&!processing;
        }

        private void Refresh(bool force)
        {
            if(root==null)return;
            var combat=Combat;var weapon=combat!=null?combat.CurrentWeaponData:null;
            bool consumable=combat!=null&&combat.ConsumableSelected;
            var kit=combat!=null?combat.CurrentRuneSkills:Array.Empty<RuneSkill>();bool show=kit.Count>0;
            bool armed=kit.Count==RuneSkillCatalog.SkillsPerWeapon;
            if(root.gameObject.activeSelf!=show)root.gameObject.SetActive(show);
            if(useButton!=null&&useButton.activeSelf!=consumable)useButton.SetActive(consumable);
            if(useLabel!=null)useLabel.text="DÙNG";
            if(consumable&&useIcon!=null)useIcon.sprite=player.Inventory?.SelectedItem?.Icon;
            if(useRect!=null&&consumable){useRect.anchoredPosition=new Vector2(-520,145);useRect.sizeDelta=new Vector2(150,150);}
            if(force||show!=hadSurface)
            {
                hadSurface=show;
                if(interact!=null)interact.anchoredPosition=show?new Vector2(-520,298):interactOriginal;
            }
            if(force||weapon!=shownWeapon||shownKit.Count!=kit.Count)
            {
                shownWeapon=weapon;shownKit=show?kit:Array.Empty<RuneSkill>();
                if(show)
                {
                    title.text=armed?"ẤN THUẬT · "+weapon.WeaponName:"ẤN THUẬT · LƯỚT NÉ";
                    for(int i=0;i<cards.Length;i++)
                    {
                        var skill=armed?kit[i]:i==cards.Length-1?RuneSkillCatalog.DashSkill:null;
                        var card=cards[i];card.Skill=skill;card.Frame.gameObject.SetActive(skill!=null);
                        if(skill==null)continue;
                        card.Glyph.texture=RuneGlyphs.Icon(skill.Glyph);card.Name.text=skill.Name;
                        card.Frame.color=skill.Form==RuneForm.Dash?DarkFantasyTheme.Action:skill.Basic?new Color32(101,78,48,255):DarkFantasyTheme.Slot;
                        card.Glyph.color=skill.Form==RuneForm.Dash?Teal:Color.white;
                        card.Shade.gameObject.SetActive(false);
                        card.LastCooldownTenths=-1;
                    }
                    if(!processing&&!pad.IsDrawing)ShowStatus("Vẽ một nét theo mẫu",DarkFantasyTheme.Muted,.2f);
                }
            }
            if(!show||combat==null)return;
            if(!force&&Time.unscaledTime<lastRefresh)return;
            lastRefresh=Time.unscaledTime+.08f;
            for(int i=0;i<cards.Length;i++)
            {
                var card=cards[i];if(card.Skill==null)continue;
                float remaining=combat.RuneCooldownRemaining(card.Skill);bool cooling=remaining>.035f;
                if(card.Shade.gameObject.activeSelf!=cooling)card.Shade.gameObject.SetActive(cooling);
                if(cooling)
                {
                    int tenths=Mathf.RoundToInt(remaining*10f);
                    if(tenths!=card.LastCooldownTenths)
                    {
                        card.LastCooldownTenths=tenths;
                        card.Cooldown.text=remaining.ToString("0.0")+"s";
                    }
                }
                else card.LastCooldownTenths=-1;
            }
        }

        private void UpdateSensitivity(){if(sensitivityLabel!=null)sensitivityLabel.text=flexible?"THOÁNG":"CHẶT";}
        private void ShowStatus(string message,Color color,float seconds)
        {status.text=message;status.color=color;messageUntil=Time.unscaledTime+seconds;lastClashShown=false;lastClashTenths=-1;lastIdleBusyShown=!RuneInferenceRuntime.Busy;}

        internal bool TryBeginStroke(out int revision,out WeaponDataSO weapon)
        {
            revision=Combat!=null?Combat.RuneContextVersion:-1;weapon=Combat!=null?Combat.CurrentWeaponData:null;
            if(!CanBeginStroke)
            {
                ShowStatus(RuneInferenceRuntime.Busy||processing?"Đang đọc ấn…":"Chưa thể thi triển",DarkFantasyTheme.Muted,.5f);return false;
            }
            if(player!=null&&player.InLockedCombat)
            {
                if(soulLight==null)soulLight=SoulLightController.GetOrAdd(player.gameObject);
                if(soulLight!=null)soulLight.TryBeginBulletTime();
            }
            lastLiveHintTitle=string.Empty;nextLiveHintTime=0f;
            LastCastSucceeded=false;ShowStatus("Thả tay để thi triển",Teal,10f);return true;
        }

        internal void ResetLiveStrokeHint(){lastLiveHintTitle=string.Empty;nextLiveHintTime=0f;}

        internal void UpdateLiveStrokeHint(IReadOnlyList<Vector2> points)
        {
            if(points==null||points.Count<6||Combat==null||processing||Time.unscaledTime<nextLiveHintTime)return;
            nextLiveHintTime=Time.unscaledTime+.12f;
            RuneFeedbackMessage hint=RuneFeedbackFormatter.FormatLiveStrokeHint(points,RuneReferenceBank.Mask(Combat.CurrentRuneSkills));
            if(!string.IsNullOrEmpty(hint.Title)&&hint.Title!=lastLiveHintTitle)
            {
                lastLiveHintTitle=hint.Title;
                ShowStatus(FormatFeedbackText(hint),Teal,10f);
            }
        }

        internal bool CanContinueStroke(int revision,WeaponDataSO weapon)=>Combat!=null&&Combat.RuneInputReady&&
            revision==Combat.RuneContextVersion&&weapon==Combat.CurrentWeaponData;

        // Also used by automated PlayMode tests. The actual input comes from RuneGesturePad.
        public bool SubmitStroke(IReadOnlyList<Vector2> points)
        {
            if(!TryBeginStroke(out var revision,out var weapon))return false;
            pad.SetInk(points,RuneInkSkinCatalog.ActiveDefinition.GlowColor);return SubmitStroke(points,revision,weapon);
        }

        internal bool SubmitStroke(IReadOnlyList<Vector2> points,int revision,WeaponDataSO weapon)
        {
            EndBulletTime();
            LastCastSucceeded=false;
            if(!CanContinueStroke(revision,weapon)||processing||RuneInferenceRuntime.Busy){pad.ClearInk();return false;}
            if(!RuneRasterizer.IsValid(points))
            {
                LastMatch=new RuneMatch(RuneRecognitionStatus.TooShort);
                LastFeedback=RuneFeedbackFormatter.FormatMatch(LastMatch);
                pad.Tint(Reject);ShowStatus(FormatFeedbackText(LastFeedback),Reject,1.4f);return false;
            }
            processing=true;pendingCanceled=false;pendingRevision=revision;pendingWeapon=weapon;int token=++requestToken;
            ShowStatus("Đang đọc ấn…",Teal,10f);
            int allowedMask=RuneReferenceBank.Mask(Combat.CurrentRuneSkills);
            if(RuneClashController.HasActiveClashWindow(out _,out RuneGlyph clashGlyph,out _))
                allowedMask|=1<<(int)clashGlyph;
            Analyze(points,revision,weapon,token,Threshold,allowedMask);return true;
        }

        private async void Analyze(IReadOnlyList<Vector2> points,int revision,WeaponDataSO weapon,int token,float threshold,int allowedMask)
        {
            RuneMatch result;
            PersonalSigilMatchResult sigilResult=default;
            try
            {
                if(RuneClashController.HasActiveClashWindow(out _,out RuneGlyph clashGlyph,out _))
                    allowedMask|=1<<(int)clashGlyph;
                RuneClassifier classifier=RuneInferenceRuntime.Get();
                if(useOpenSetProfile&&EnsureOpenSetProfileLoaded())
                {
                    RuneV2RecognitionOptions baseOpts=loadedOpenSetProfile.RecommendedOptions;
                    RuneOpenSetOptions openSet=baseOpts.OpenSet;
                    openSet.CosineThreshold=threshold;
                    openSet.CosineMargin=RuneRecognitionDefaults.Margin;
                    var options=new RuneV2RecognitionOptions(baseOpts.EnableGeometricPrefilter,baseOpts.MaxGeometricDistance,openSet);
                    result=await classifier.RecognizeAsyncWithPrefilter(points,allowedMask,options,loadedOpenSetProfile.Profile);
                }
                else
                {
                    result=await classifier.RecognizeAsync(points,allowedMask,threshold,RuneRecognitionDefaults.Margin);
                }
                // shortcut: PersonalSigil fallback runs a second encode only when a sigil is enrolled and canonical matching rejects; cache last embedding in RuneClassifier if latency matters.
                if(!result.Accepted&&
                    (result.Status==RuneRecognitionStatus.BelowThreshold||result.Status==RuneRecognitionStatus.Ambiguous)&&
                    EnsurePersonalSigilLoaded())
                {
                    var extracted=await classifier.TryExtractEmbeddingAsync(points);
                    if(extracted.ok)
                    {
                        sigilResult=classifier.MatchOrPersonalSigil(
                            extracted.embedding,allowedMask,threshold,RuneRecognitionDefaults.Margin,
                            enrolledPersonalSigil,PersonalSigilEnrollment.RuntimeMatchThreshold,result.Milliseconds);
                    }
                }
            }
            catch(Exception ex){Debug.LogWarning("Rune recognition unavailable: "+ex.Message);result=new RuneMatch(RuneRecognitionStatus.Unavailable);}
            if(this==null)return;
            processing=false;
            if(token!=requestToken||!CanContinueStroke(revision,weapon))
            {pad.ClearInk();ShowStatus("Đã hủy cổ ngữ",DarkFantasyTheme.Muted,.7f);return;}
            LastMatch=result;
            LastFeedback=RuneFeedbackFormatter.FormatMatch(result);
            if(result.Accepted)
            {
                LastCastSucceeded=Combat.TryCastRune(result.Glyph,result.Score,out string feedback);
                bool isPerfect=LastCastSucceeded&&PerfectInkEvaluator.Evaluate(result).IsPerfect;
                Color tint=isPerfect?DarkFantasyTheme.Gold:LastCastSucceeded?Accept:Reject;
                pad.Tint(tint);
                ShowStatus(LastCastSucceeded?feedback+" · Khớp "+Mathf.RoundToInt(result.Score*100)+"%":feedback,tint,1.35f);
                lastRefresh=0;Refresh(false);
                return;
            }
            if(sigilResult.IsPersonalSigil)
            {
                GameObject owner=player!=null?player.gameObject:gameObject;
                bool triggered=PersonalSigilStore.TryTriggerPersonalSigil(owner,sigilResult.Record,sigilResult.PersonalScore,out float cdRemaining);
                LastCastSucceeded=triggered;
                Color tint=triggered?DarkFantasyTheme.Gold:Reject;
                string label=string.IsNullOrEmpty(sigilResult.Record.sigilName)?"Ấn Cá Nhân":sigilResult.Record.sigilName;
                pad.Tint(tint);
                ShowStatus(triggered?label+" · Khớp "+Mathf.RoundToInt(sigilResult.PersonalScore*100)+"%":label+" · Hồi "+cdRemaining.ToString("0.0")+"s",tint,1.35f);
                lastRefresh=0;Refresh(false);
                return;
            }
            pad.Tint(Reject);ShowStatus(FormatFeedbackText(LastFeedback),Reject,1.65f);
        }

        private void OnDestroy()
        {
            EndBulletTime();
            UnhookSoulLight();
            requestToken++;
            if(ActiveInstance==this)ActiveInstance=null;
        }
    }

    /// <summary>Capture one pointer by ID; another touch remains free for joystick/dash.</summary>
    public sealed class RuneGesturePad:MonoBehaviour,IPointerDownHandler,IDragHandler,IPointerUpHandler,IInitializePotentialDragHandler
    {
        private readonly List<Vector2> points=new List<Vector2>(256);
        private RuneCastingHud owner;
        private RuneInkGraphic ink;
        private RectTransform rect;
        private int pointerId;
        public bool IsDrawing{get;private set;}
        public bool HasInk=>ink!=null&&ink.HasInk;
        public int Revision{get;private set;}
        public WeaponDataSO Weapon{get;private set;}

        internal void Initialize(RuneCastingHud hud,RuneInkGraphic graphic){owner=hud;ink=graphic;rect=(RectTransform)transform;}
        public void OnInitializePotentialDrag(PointerEventData e){e.useDragThreshold=false;}
        public void OnPointerDown(PointerEventData e)
        {
            if(e.button!=PointerEventData.InputButton.Left||IsDrawing||!owner.TryBeginStroke(out int revision,out var weapon))return;
            pointerId=e.pointerId;Revision=revision;Weapon=weapon;IsDrawing=true;points.Clear();
            ink.color=RuneInkSkinCatalog.ActiveDefinition.GlowColor;Append(e);
        }
        public void OnDrag(PointerEventData e)
        {if(IsDrawing&&e.pointerId==pointerId){if(owner.CanContinueStroke(Revision,Weapon))Append(e);else Cancel();}}
        public void OnPointerUp(PointerEventData e)
        {
            if(!IsDrawing||e.pointerId!=pointerId)return;
            Append(e);IsDrawing=false;
            owner.SubmitStroke(points.ToArray(),Revision,Weapon);points.Clear();
        }
        private void Append(PointerEventData e)
        {
            if(!RectTransformUtility.ScreenPointToLocalPointInRectangle(rect,e.position,e.pressEventCamera,out var local))return;
            var r=rect.rect;var p=new Vector2(Mathf.Clamp01((local.x-r.xMin)/r.width),Mathf.Clamp01(1-(local.y-r.yMin)/r.height));
            if(points.Count>0&&(p-points[^1]).sqrMagnitude<.000008f)return;
            if(points.Count>=RuneRasterizer.MaxPoints){Cancel();return;}
            points.Add(p);ink.SetPoints(points);
            if(owner!=null&&points.Count>=6)owner.UpdateLiveStrokeHint(points);
        }
        internal void Cancel(){IsDrawing=false;points.Clear();ClearInk();if(owner!=null){owner.ResetLiveStrokeHint();owner.EndBulletTime();}}
        internal void SetInk(IReadOnlyList<Vector2> path,Color tint){ink.color=tint;ink.SetPoints(path);}
        internal void Tint(Color tint){ink.color=tint;}
        internal void ClearInk(){if(ink!=null)ink.SetPoints(null);}
        private void OnDisable()=>Cancel();
    }

    /// <summary>One small reusable translucent ink texture. Incremental CPU drawing;
    /// the standard uGUI quad renders the glow even on low-end mobile renderers.</summary>
    public sealed class RuneInkGraphic:RawImage
    {
        private const int Size=256;
        private const float Radius=7.5f;
        private readonly Color32[] pixels=new Color32[Size*Size];
        private Texture2D inkTexture;
        private Vector2 first,last;
        private int count;
        private bool dirty;
        public bool HasInk=>count>0;

        protected override void Awake()
        {
            base.Awake();
            inkTexture=new Texture2D(Size,Size,TextureFormat.RGBA32,false){name="Rune Ink (runtime)",wrapMode=TextureWrapMode.Clamp,filterMode=FilterMode.Bilinear};
            inkTexture.SetPixels32(pixels);inkTexture.Apply(false,false);texture=inkTexture;
        }

        public void SetPoints(IReadOnlyList<Vector2> source)
        {
            int length=source?.Count??0;
            if(length==0)
            {
                if(count==0)return;Array.Clear(pixels,0,pixels.Length);count=0;dirty=true;return;
            }
            if(count==0||length<count||source[0]!=first||source[count-1]!=last||length==count)
            {
                Array.Clear(pixels,0,pixels.Length);first=last=source[0];Draw(first,first);count=1;
            }
            for(int i=count;i<length;i++){Draw(last,source[i]);last=source[i];}
            count=length;dirty=true;
        }

        private void Draw(Vector2 a,Vector2 b)
        {
            a=new Vector2(a.x,1-a.y)*(Size-1);b=new Vector2(b.x,1-b.y)*(Size-1);
            Vector2 d=b-a;float inv=d.sqrMagnitude>0?1/d.sqrMagnitude:0;
            int x0=Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(a.x,b.x)-Radius),0,Size-1),x1=Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(a.x,b.x)+Radius),0,Size-1);
            int y0=Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(a.y,b.y)-Radius),0,Size-1),y1=Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(a.y,b.y)+Radius),0,Size-1);
            for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++)
            {
                Vector2 offset=new Vector2(x,y)-a;float t=Mathf.Clamp01(Vector2.Dot(offset,d)*inv);
                float distance=(offset-d*t).magnitude;
                if(distance>=Radius)continue;
                byte alpha=(byte)Mathf.Clamp(Mathf.RoundToInt(distance<=2.2f?255:distance<3.8f?Mathf.Lerp(255,112,(distance-2.2f)/1.6f):Mathf.Lerp(112,0,(distance-3.8f)/(Radius-3.8f))),0,255);
                int index=y*Size+x;if(alpha>pixels[index].a)pixels[index]=new Color32(255,255,255,alpha);
            }
        }

        private void LateUpdate()
        {
            if(!dirty||inkTexture==null)return;
            inkTexture.SetPixels32(pixels);inkTexture.Apply(false,false);dirty=false;
        }
        protected override void OnDestroy()
        {
            if(inkTexture!=null)Destroy(inkTexture);base.OnDestroy();
        }
    }
}
