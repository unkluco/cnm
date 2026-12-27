using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Audio;
using LightSouls.Combat.Bosses;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Juice;
using LightSouls.Combat.Runes;
using LightSouls.MapGeneration;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LightSouls.Game.Audio
{
    /// <summary>
    /// Auto-bootstrapping live gameplay bridge connecting Combat, Rune, Boss, Soul Light, and Room lifecycle
    /// events to CombatAudioManager, InteractiveCombatAudioDirector, and MobileHapticFeedback.
    /// Disabled in batchmode so automated tests remain isolated.
    /// </summary>
    public sealed class GameAudioBridge : MonoBehaviour
    {
        private static GameAudioBridge instance;

        private CombatAudioManager _audio;
        private InteractiveCombatAudioDirector _director;
        private PlayerController _player;
        private SoulLightController _playerSoulLight;
        private HealthComponent _playerHealth;
        private BossEnemy _boss;
        private bool _inCombatRoom;
        private bool _bossPhase2;
        private float _playerHpRatio = 1f;
        private readonly List<RoomLifecycleController> _rooms = new List<RoomLifecycleController>(16);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            instance = null;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void EnsureInstance()
        {
            if (instance != null || Application.isBatchMode)
            {
                return;
            }

            var host = new GameObject("Audio_CombatAudioSystem");
            instance = host.AddComponent<GameAudioBridge>();
            DontDestroyOnLoad(host);
        }

        private void Awake()
        {
            if (instance != null && instance != this)
            {
                Destroy(gameObject);
                return;
            }

            instance = this;
            DontDestroyOnLoad(gameObject);
            _audio = gameObject.AddComponent<CombatAudioManager>();
            _director = gameObject.AddComponent<InteractiveCombatAudioDirector>();
            _director.EnsureInitialized(_audio);
            CombatImpactFeedback.Impact += HandleImpact;
            PersonalSigilStore.PersonalSigilTriggered += HandlePersonalSigilTriggered;
            SceneManager.sceneLoaded += HandleSceneLoaded;
            BindSceneObjects();
        }

        private void OnDestroy()
        {
            CombatImpactFeedback.Impact -= HandleImpact;
            PersonalSigilStore.PersonalSigilTriggered -= HandlePersonalSigilTriggered;
            SceneManager.sceneLoaded -= HandleSceneLoaded;
            UnbindSceneObjects();
            if (instance == this)
            {
                instance = null;
            }
        }

        private void Update()
        {
            if (_player == null)
            {
                PlayerController found = FindAnyObjectByType<PlayerController>();
                if (found != null)
                {
                    BindPlayer(found);
                }
            }
        }

        private void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            UnbindSceneObjects();
            _inCombatRoom = false;
            _bossPhase2 = false;
            if (_audio != null)
            {
                _audio.SetCombatMusicActive(false);
            }
            if (_director != null)
            {
                _director.UpdateCombatContext(false, false, _playerHpRatio);
            }
            BindSceneObjects();
        }

        private void BindSceneObjects()
        {
            PlayerController player = FindAnyObjectByType<PlayerController>();
            if (player != null)
            {
                BindPlayer(player);
            }

            BindActiveBoss();

            RoomLifecycleController[] rooms = FindObjectsByType<RoomLifecycleController>(FindObjectsSortMode.None);
            for (int i = 0; i < rooms.Length; i++)
            {
                RoomLifecycleController room = rooms[i];
                if (room == null)
                {
                    continue;
                }
                room.OnRoomEnteredCombat += HandleRoomEnteredCombat;
                room.OnRoomCleared += HandleRoomCleared;
                _rooms.Add(room);
            }
        }

        private void BindActiveBoss()
        {
            BossEnemy found = FindAnyObjectByType<BossEnemy>();
            if (found == null || found == _boss)
            {
                return;
            }

            if (_boss != null)
            {
                _boss.StateChanged -= HandleBossStateChanged;
            }
            _boss = found;
            _boss.StateChanged -= HandleBossStateChanged;
            _boss.StateChanged += HandleBossStateChanged;
            _bossPhase2 = _boss.Phase >= 2;
            PushDirectorContext();
        }

        private void UnbindSceneObjects()
        {
            if (_player != null)
            {
                if (_player.Combat != null)
                {
                    _player.Combat.OnRuneCast -= HandleRuneCast;
                    _player.Combat.OnRuneCastDetailed -= HandleRuneCastDetailed;
                }
                if (_player.Movement != null)
                {
                    _player.Movement.OnDashExecuted -= HandleDash;
                }
                _player = null;
            }

            if (_playerSoulLight != null)
            {
                _playerSoulLight.BulletTimeChanged -= HandleBulletTimeChanged;
                _playerSoulLight = null;
            }

            if (_playerHealth != null)
            {
                _playerHealth.OnHealthChanged -= HandlePlayerHealthChanged;
                _playerHealth = null;
            }

            if (_boss != null)
            {
                _boss.StateChanged -= HandleBossStateChanged;
                _boss = null;
            }

            for (int i = 0; i < _rooms.Count; i++)
            {
                RoomLifecycleController room = _rooms[i];
                if (room != null)
                {
                    room.OnRoomEnteredCombat -= HandleRoomEnteredCombat;
                    room.OnRoomCleared -= HandleRoomCleared;
                }
            }
            _rooms.Clear();
        }

        private void BindPlayer(PlayerController next)
        {
            _player = next;
            if (_player.Combat != null)
            {
                _player.Combat.OnRuneCast -= HandleRuneCast;
                _player.Combat.OnRuneCast += HandleRuneCast;
                _player.Combat.OnRuneCastDetailed -= HandleRuneCastDetailed;
                _player.Combat.OnRuneCastDetailed += HandleRuneCastDetailed;
            }
            if (_player.Movement != null)
            {
                _player.Movement.OnDashExecuted -= HandleDash;
                _player.Movement.OnDashExecuted += HandleDash;
            }

            _playerSoulLight = _player.GetComponent<SoulLightController>();
            if (_playerSoulLight != null)
            {
                _playerSoulLight.BulletTimeChanged -= HandleBulletTimeChanged;
                _playerSoulLight.BulletTimeChanged += HandleBulletTimeChanged;
                if (_director != null)
                {
                    _director.SetSlowMoActive(_playerSoulLight.IsBulletTimeActive);
                }
            }

            _playerHealth = _player.GetComponent<HealthComponent>();
            if (_playerHealth != null)
            {
                _playerHealth.OnHealthChanged -= HandlePlayerHealthChanged;
                _playerHealth.OnHealthChanged += HandlePlayerHealthChanged;
                _playerHpRatio = _playerHealth.MaxHealth > 0f ? _playerHealth.CurrentHealth / _playerHealth.MaxHealth : 1f;
            }

            PushDirectorContext();
        }

        private void PushDirectorContext()
        {
            if (_director != null)
            {
                _director.UpdateCombatContext(_inCombatRoom, _bossPhase2, _playerHpRatio);
            }
        }

        private void HandleBulletTimeChanged(bool active)
        {
            if (_director != null)
            {
                _director.SetSlowMoActive(active);
            }
        }

        private void HandlePlayerHealthChanged(float current, float max)
        {
            _playerHpRatio = max > 0f ? Mathf.Clamp01(current / max) : 1f;
            PushDirectorContext();
        }

        private void HandleBossStateChanged(BossEnemy boss)
        {
            if (boss == null)
            {
                return;
            }
            _bossPhase2 = boss.Phase >= 2;
            PushDirectorContext();
        }

        private void HandleRuneCastDetailed(RuneSkill skill, PerfectInkResult perfect)
        {
            if (_director != null)
            {
                _director.RecordPerfectInkCast(perfect.IsPerfect, _audio);
            }
            if (perfect.IsPerfect)
            {
                MobileHapticFeedback.TryTrigger(HapticPattern.PerfectInk);
            }
        }

        private void HandlePersonalSigilTriggered(PersonalSigilActivationEvent evt)
        {
            if (_audio != null)
            {
                _audio.PlayCueWithPitch(SoundCueId.RuneCastSuccess, 0.95f, 1.498f);
                _audio.PlayCue(SoundCueId.ElementVoid, 0.85f);
            }
            MobileHapticFeedback.TryTrigger(HapticPattern.PersonalSigil);
        }

        private void HandleImpact(Vector3 point, float strength)
        {
            float clamped = Mathf.Clamp01(strength);
            if (_audio != null)
            {
                _audio.PlayCue(SoundCueId.ImpactHit, Mathf.Lerp(0.45f, 1.0f, clamped));
            }
            MobileHapticFeedback.TryTrigger(clamped >= 0.65f ? HapticPattern.HeavyClash : HapticPattern.MediumImpact);
        }

        private void HandleDash()
        {
            if (_audio != null)
            {
                _audio.PlayCue(SoundCueId.Dash, 0.85f);
            }
        }

        private void HandleRuneCast(RuneSkill skill)
        {
            if (_audio == null || skill == null)
            {
                return;
            }

            if (skill.Form == RuneForm.Dash)
            {
                _audio.PlayCue(SoundCueId.Dash, 0.85f);
                return;
            }

            _audio.PlayCue(SoundCueId.RuneCastSuccess, 0.8f);
            switch (skill.Effect)
            {
                case RuneEffect.Burn:
                    _audio.PlayCue(SoundCueId.ElementFire, 0.7f);
                    break;
                case RuneEffect.Freeze:
                case RuneEffect.Slow:
                    _audio.PlayCue(SoundCueId.ElementIce, 0.7f);
                    break;
                case RuneEffect.Chain:
                case RuneEffect.Stun:
                    _audio.PlayCue(SoundCueId.ElementLightning, 0.7f);
                    break;
                case RuneEffect.Charm:
                case RuneEffect.Expose:
                    _audio.PlayCue(SoundCueId.ElementVoid, 0.7f);
                    break;
                default:
                    _audio.PlayCue(SoundCueId.SwordSlash, 0.75f);
                    break;
            }
        }

        private void HandleRoomEnteredCombat(RoomModule room)
        {
            _inCombatRoom = true;
            BindActiveBoss();
            if (_audio != null)
            {
                _audio.SetCombatMusicActive(true);
            }
            PushDirectorContext();
        }

        private void HandleRoomCleared(RoomModule room)
        {
            _inCombatRoom = false;
            _bossPhase2 = false;
            if (_audio != null)
            {
                _audio.SetCombatMusicActive(false);
                _audio.PlayCue(SoundCueId.Victory, 0.85f);
            }
            PushDirectorContext();
        }
    }
}
