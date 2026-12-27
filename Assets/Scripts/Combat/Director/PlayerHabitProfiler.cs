using System;
using LightSouls.Combat.Effects;
using LightSouls.Combat.Runes;
using LightSouls.Combat.Weapons;
using LightSouls.Common;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LightSouls.Combat.Director
{
    public readonly struct PlayerHabitSnapshot
    {
        public readonly int TotalSamples;
        public readonly float FireShare;
        public readonly float FrostShare;
        public readonly float StormShare;
        public readonly CombatVfxElement DominantElement;
        public readonly int DashCountRecent;
        public readonly float DashFrequencyPerMinute;
        public readonly float DashHabitScore;
        public readonly float MeleeShare;
        public readonly float RangedShare;
        public readonly int MeleeCount;
        public readonly int RangedCount;
        public readonly RuneGlyph DominantGlyph;
        public readonly float RepeatedGlyphRatio;
        public readonly int GlyphSampleCount;

        public PlayerHabitSnapshot(
            int totalSamples,
            float fireShare,
            float frostShare,
            float stormShare,
            CombatVfxElement dominantElement,
            int dashCountRecent,
            float dashFrequencyPerMinute,
            float dashHabitScore,
            float meleeShare,
            float rangedShare,
            int meleeCount,
            int rangedCount,
            RuneGlyph dominantGlyph,
            float repeatedGlyphRatio,
            int glyphSampleCount)
        {
            TotalSamples = totalSamples;
            FireShare = fireShare;
            FrostShare = frostShare;
            StormShare = stormShare;
            DominantElement = dominantElement;
            DashCountRecent = dashCountRecent;
            DashFrequencyPerMinute = dashFrequencyPerMinute;
            DashHabitScore = dashHabitScore;
            MeleeShare = meleeShare;
            RangedShare = rangedShare;
            MeleeCount = meleeCount;
            RangedCount = rangedCount;
            DominantGlyph = dominantGlyph;
            RepeatedGlyphRatio = repeatedGlyphRatio;
            GlyphSampleCount = glyphSampleCount;
        }
    }

    /// <summary>
    /// Lightweight zero-GC player habit telemetry tracker with EWMA half-life decay
    /// and fixed ring buffers for dash frequency and repeated-glyph detection.
    /// </summary>
    public sealed class PlayerHabitProfiler
    {
        public const float DefaultHalfLifeSeconds = 45f;
        public const float DashWindowSeconds = 30f;
        private const int GlyphBufferCapacity = 12;
        private const int DashBufferCapacity = 16;
        private const float DashHighRatePerMinute = 24f;
        private const int GlyphEnumBuckets = 16;

        private static PlayerHabitProfiler _runInstance;
        private static bool _hooksRegistered;

        private readonly float _halfLifeSeconds;
        private readonly RuneGlyph[] _glyphBuffer = new RuneGlyph[GlyphBufferCapacity];
        private readonly float[] _glyphTimestamps = new float[GlyphBufferCapacity];
        private readonly float[] _dashTimestamps = new float[DashBufferCapacity];
        private readonly int[] _glyphCountsScratch = new int[GlyphEnumBuckets];

        private int _glyphHead;
        private int _glyphCount;
        private int _dashHead;
        private int _dashCount;

        private float _fireWeight;
        private float _frostWeight;
        private float _stormWeight;
        private float _meleeWeight;
        private float _rangedWeight;
        private float _dashWeight;
        private int _meleeCount;
        private int _rangedCount;
        private int _totalSamples;
        private float _lastDecayTime;
        private bool _hasLastDecayTime;

        private PlayerController _boundPlayer;
        private PlayerMovement _boundMovement;
        private PlayerCombat _boundCombat;

        public static PlayerHabitProfiler RunInstance
        {
            get
            {
                if (_runInstance == null)
                {
                    _runInstance = new PlayerHabitProfiler();
                }
                return _runInstance;
            }
        }

        public float HalfLifeSeconds => _halfLifeSeconds;
        public int TotalSamples => _totalSamples;

        public PlayerHabitProfiler(float halfLifeSeconds = DefaultHalfLifeSeconds)
        {
            _halfLifeSeconds = Mathf.Max(1f, halfLifeSeconds);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetOnSubsystemRegistration()
        {
            UnregisterStaticHooks();
            if (_runInstance != null)
            {
                _runInstance.UnbindPlayer();
                _runInstance.Reset();
            }
            _runInstance = new PlayerHabitProfiler();
            RegisterStaticHooks();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void EnsureHooksAfterRunStateInit()
        {
            UnregisterStaticHooks();
            RegisterStaticHooks();
        }

        private static void RegisterStaticHooks()
        {
            if (_hooksRegistered) return;
            RunState.NewRunStarted += HandleNewRunStarted;
            RunState.RunEnded += HandleRunEnded;
            SceneManager.sceneLoaded += HandleSceneLoaded;
            _hooksRegistered = true;
        }

        private static void UnregisterStaticHooks()
        {
            if (!_hooksRegistered) return;
            RunState.NewRunStarted -= HandleNewRunStarted;
            RunState.RunEnded -= HandleRunEnded;
            SceneManager.sceneLoaded -= HandleSceneLoaded;
            _hooksRegistered = false;
        }

        private static void HandleNewRunStarted() => RunInstance.Reset();
        private static void HandleRunEnded(RunSummary _) => RunInstance.Reset();

        private static void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (scene.name == SceneNames.Lobby || scene.name == SceneNames.MainMenu)
            {
                RunInstance.UnbindPlayer();
                RunInstance.Reset();
            }
        }

        public void Reset()
        {
            _fireWeight = 0f;
            _frostWeight = 0f;
            _stormWeight = 0f;
            _meleeWeight = 0f;
            _rangedWeight = 0f;
            _dashWeight = 0f;
            _meleeCount = 0;
            _rangedCount = 0;
            _totalSamples = 0;
            _glyphHead = 0;
            _glyphCount = 0;
            _dashHead = 0;
            _dashCount = 0;
            _lastDecayTime = 0f;
            _hasLastDecayTime = false;
            Array.Clear(_glyphBuffer, 0, _glyphBuffer.Length);
            Array.Clear(_glyphTimestamps, 0, _glyphTimestamps.Length);
            Array.Clear(_dashTimestamps, 0, _dashTimestamps.Length);
        }

        public void BindPlayer(PlayerController player)
        {
            if (_boundPlayer == player) return;
            UnbindPlayer();
            if (player == null) return;

            _boundPlayer = player;
            _boundMovement = player.Movement != null ? player.Movement : player.GetComponent<PlayerMovement>();
            _boundCombat = player.Combat != null ? player.Combat : player.GetComponent<PlayerCombat>();

            if (_boundMovement != null)
            {
                _boundMovement.OnDashExecuted += HandlePlayerDash;
            }
            if (_boundCombat != null)
            {
                _boundCombat.OnAttackExecuted += HandlePlayerAttack;
                _boundCombat.OnRuneCast += HandlePlayerRuneCast;
            }
        }

        public void UnbindPlayer()
        {
            if (_boundMovement != null)
            {
                _boundMovement.OnDashExecuted -= HandlePlayerDash;
                _boundMovement = null;
            }
            if (_boundCombat != null)
            {
                _boundCombat.OnAttackExecuted -= HandlePlayerAttack;
                _boundCombat.OnRuneCast -= HandlePlayerRuneCast;
                _boundCombat = null;
            }
            _boundPlayer = null;
        }

        private void HandlePlayerDash()
        {
            RecordDash(Time.time);
        }

        private void HandlePlayerAttack()
        {
            if (_boundPlayer == null) return;
            WeaponDataSO weapon = _boundPlayer.CurrentWeapon;
            if (weapon == null) return;
            bool isRanged = weapon.Type == WeaponType.Ranged;
            RecordAttack(isRanged, Time.time);
            RecordElementalUse(weapon.Vfx.element, Time.time);
        }

        private void HandlePlayerRuneCast(RuneSkill skill)
        {
            if (skill == null) return;
            float now = Time.time;
            RecordRuneCast(skill.Glyph, now);

            CombatVfxElement element = CombatVfxElement.Steel;
            if (skill.Effect == RuneEffect.Burn) element = CombatVfxElement.Ember;
            else if (skill.Effect == RuneEffect.Freeze || skill.Effect == RuneEffect.Slow) element = CombatVfxElement.Frost;
            else if (skill.Effect == RuneEffect.Chain) element = CombatVfxElement.Storm;
            else if (_boundPlayer != null && _boundPlayer.CurrentWeapon != null)
            {
                element = _boundPlayer.CurrentWeapon.Vfx.element;
            }

            RecordElementalUse(element, now);
        }

        public void RecordElementalUse(CombatVfxElement element, float timestamp = -1f)
        {
            if (element != CombatVfxElement.Ember &&
                element != CombatVfxElement.Frost &&
                element != CombatVfxElement.Storm)
            {
                return;
            }

            float now = ResolveTimestamp(timestamp);
            ApplyDecay(now);
            switch (element)
            {
                case CombatVfxElement.Ember: _fireWeight += 1f; break;
                case CombatVfxElement.Frost: _frostWeight += 1f; break;
                case CombatVfxElement.Storm: _stormWeight += 1f; break;
            }
            _totalSamples++;
        }

        public void RecordDash(float timestamp = -1f)
        {
            float now = ResolveTimestamp(timestamp);
            ApplyDecay(now);
            _dashWeight += 1f;
            _dashTimestamps[_dashHead] = now;
            _dashHead = (_dashHead + 1) % DashBufferCapacity;
            if (_dashCount < DashBufferCapacity) _dashCount++;
            _totalSamples++;
        }

        public void RecordAttack(bool isRanged, float timestamp = -1f)
        {
            float now = ResolveTimestamp(timestamp);
            ApplyDecay(now);
            if (isRanged)
            {
                _rangedWeight += 1f;
                _rangedCount++;
            }
            else
            {
                _meleeWeight += 1f;
                _meleeCount++;
            }
            _totalSamples++;
        }

        public void RecordRuneCast(RuneGlyph glyph, float timestamp = -1f)
        {
            float now = ResolveTimestamp(timestamp);
            ApplyDecay(now);
            _glyphBuffer[_glyphHead] = glyph;
            _glyphTimestamps[_glyphHead] = now;
            _glyphHead = (_glyphHead + 1) % GlyphBufferCapacity;
            if (_glyphCount < GlyphBufferCapacity) _glyphCount++;
            _totalSamples++;
        }

        public PlayerHabitSnapshot CaptureSnapshot(float now = -1f)
        {
            float resolvedNow = ResolveTimestamp(now);
            ApplyDecay(resolvedNow);

            float elemSum = _fireWeight + _frostWeight + _stormWeight;
            float fireShare = 0f;
            float frostShare = 0f;
            float stormShare = 0f;
            CombatVfxElement domElement = CombatVfxElement.Steel;
            if (elemSum > 0.0001f)
            {
                fireShare = _fireWeight / elemSum;
                frostShare = _frostWeight / elemSum;
                stormShare = _stormWeight / elemSum;
                if (_fireWeight >= _frostWeight && _fireWeight >= _stormWeight) domElement = CombatVfxElement.Ember;
                else if (_frostWeight >= _stormWeight) domElement = CombatVfxElement.Frost;
                else domElement = CombatVfxElement.Storm;
            }

            int recentDashes = 0;
            for (int i = 0; i < _dashCount; i++)
            {
                float dt = resolvedNow - _dashTimestamps[i];
                if (dt >= 0f && dt <= DashWindowSeconds)
                {
                    recentDashes++;
                }
            }
            float dashPerMin = recentDashes * (60f / DashWindowSeconds);
            float dashScore = Mathf.Clamp01(Mathf.Max(dashPerMin / DashHighRatePerMinute, _dashWeight / 14f));

            float styleSum = _meleeWeight + _rangedWeight;
            float meleeShare = styleSum > 0.0001f ? _meleeWeight / styleSum : 0f;
            float rangedShare = styleSum > 0.0001f ? _rangedWeight / styleSum : 0f;

            Array.Clear(_glyphCountsScratch, 0, _glyphCountsScratch.Length);
            int validGlyphs = 0;
            int maxGlyphHits = 0;
            RuneGlyph domGlyph = RuneGlyph.Slash;
            for (int i = 0; i < _glyphCount; i++)
            {
                float dt = resolvedNow - _glyphTimestamps[i];
                if (dt < 0f || dt > _halfLifeSeconds * 2.5f) continue;
                int bucket = (int)_glyphBuffer[i];
                if (bucket < 0 || bucket >= GlyphEnumBuckets) continue;
                validGlyphs++;
                int next = ++_glyphCountsScratch[bucket];
                if (next > maxGlyphHits)
                {
                    maxGlyphHits = next;
                    domGlyph = _glyphBuffer[i];
                }
            }

            float repeatedRatio = validGlyphs > 0 ? (float)maxGlyphHits / validGlyphs : 0f;

            return new PlayerHabitSnapshot(
                _totalSamples,
                fireShare,
                frostShare,
                stormShare,
                domElement,
                recentDashes,
                dashPerMin,
                dashScore,
                meleeShare,
                rangedShare,
                _meleeCount,
                _rangedCount,
                domGlyph,
                repeatedRatio,
                validGlyphs);
        }

        private void ApplyDecay(float now)
        {
            if (!_hasLastDecayTime)
            {
                _lastDecayTime = now;
                _hasLastDecayTime = true;
                return;
            }

            float dt = now - _lastDecayTime;
            if (dt <= 0f) return;

            _lastDecayTime = now;
            float factor = Mathf.Pow(0.5f, dt / _halfLifeSeconds);
            _fireWeight *= factor;
            _frostWeight *= factor;
            _stormWeight *= factor;
            _meleeWeight *= factor;
            _rangedWeight *= factor;
            _dashWeight *= factor;
        }

        private static float ResolveTimestamp(float timestamp)
        {
            return timestamp >= 0f ? timestamp : Time.time;
        }
    }
}
