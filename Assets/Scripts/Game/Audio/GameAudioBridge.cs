using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Audio;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Runes;
using LightSouls.MapGeneration;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LightSouls.Game.Audio
{
    /// <summary>
    /// Auto-bootstrapping live gameplay bridge connecting Combat, Rune, and Room lifecycle events
    /// to CombatAudioManager. Disabled in batchmode so automated tests remain isolated.
    /// </summary>
    public sealed class GameAudioBridge : MonoBehaviour
    {
        private static GameAudioBridge instance;

        private CombatAudioManager _audio;
        private PlayerController _player;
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
            CombatImpactFeedback.Impact += HandleImpact;
            SceneManager.sceneLoaded += HandleSceneLoaded;
            BindSceneObjects();
        }

        private void OnDestroy()
        {
            CombatImpactFeedback.Impact -= HandleImpact;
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
            if (_audio != null)
            {
                _audio.SetCombatMusicActive(false);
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

        private void UnbindSceneObjects()
        {
            if (_player != null)
            {
                if (_player.Combat != null)
                {
                    _player.Combat.OnRuneCast -= HandleRuneCast;
                }
                if (_player.Movement != null)
                {
                    _player.Movement.OnDashExecuted -= HandleDash;
                }
                _player = null;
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
            }
            if (_player.Movement != null)
            {
                _player.Movement.OnDashExecuted -= HandleDash;
                _player.Movement.OnDashExecuted += HandleDash;
            }
        }

        private void HandleImpact(Vector3 point, float strength)
        {
            if (_audio != null)
            {
                _audio.PlayCue(SoundCueId.ImpactHit, Mathf.Lerp(0.45f, 1.0f, Mathf.Clamp01(strength)));
            }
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
            if (_audio != null)
            {
                _audio.SetCombatMusicActive(true);
            }
        }

        private void HandleRoomCleared(RoomModule room)
        {
            if (_audio != null)
            {
                _audio.SetCombatMusicActive(false);
                _audio.PlayCue(SoundCueId.Victory, 0.85f);
            }
        }
    }
}
