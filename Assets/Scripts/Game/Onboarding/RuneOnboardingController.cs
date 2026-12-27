using System;
using System.Collections.Generic;
using LightSouls.Combat;
using LightSouls.Combat.Runes;
using UnityEngine;

namespace LightSouls.Game.Onboarding
{
    /// <summary>
    /// Pure C# 4-step interactive onboarding FSM testable in EditMode with zero scene dependencies.
    /// Enforces strict active-step gating so out-of-order actions never skip steps or corrupt state.
    /// </summary>
    public sealed class RuneOnboardingStateMachine
    {
        public const int TotalSteps = 4;
        public const float DefaultRequiredMoveDistance = 1.5f;

        private readonly IOnboardingStore _store;
        private readonly float _requiredMoveDistance;

        public OnboardingStep CurrentStep { get; private set; }
        public bool IsCompleted => CurrentStep == OnboardingStep.Completed;
        public bool WasSkipped { get; private set; }
        public float MovedDistance { get; private set; }
        public float RequiredMoveDistance => _requiredMoveDistance;

        public event Action<OnboardingStep> StepChanged;
        public event Action Completed;
        public event Action Skipped;

        public RuneOnboardingStateMachine(
            IOnboardingStore store = null,
            float requiredMoveDistance = DefaultRequiredMoveDistance)
        {
            _store = store ?? new PlayerPrefsOnboardingStore();
            _requiredMoveDistance = Mathf.Max(0.25f, requiredMoveDistance);
            CurrentStep = _store.IsCompleted() ? OnboardingStep.Completed : OnboardingStep.Move;
        }

        public bool ReportMovedDistance(float deltaDistance)
        {
            if (CurrentStep != OnboardingStep.Move)
            {
                return false;
            }

            if (deltaDistance <= 0f || float.IsNaN(deltaDistance) || float.IsInfinity(deltaDistance))
            {
                return false;
            }

            MovedDistance += deltaDistance;
            if (MovedDistance >= _requiredMoveDistance)
            {
                TransitionTo(OnboardingStep.DrawDash);
                return true;
            }

            return false;
        }

        public bool ReportDashExecuted()
        {
            if (CurrentStep != OnboardingStep.DrawDash)
            {
                return false;
            }

            TransitionTo(OnboardingStep.CastBasicRune);
            return true;
        }

        public bool ReportRuneCast(RuneSkill skill)
        {
            if (skill == null)
            {
                return false;
            }

            return ReportRuneCast(skill.Glyph, skill.Basic, skill.Form);
        }

        public bool ReportRuneCast(RuneGlyph glyph, bool isBasic, RuneForm form)
        {
            if (CurrentStep == OnboardingStep.DrawDash && form == RuneForm.Dash)
            {
                TransitionTo(OnboardingStep.CastBasicRune);
                return true;
            }

            if (CurrentStep == OnboardingStep.CastBasicRune && form != RuneForm.Dash && (isBasic || glyph == RuneGlyph.Slash))
            {
                TransitionTo(OnboardingStep.CastSpecialRune);
                return true;
            }

            if (CurrentStep == OnboardingStep.CastSpecialRune && form != RuneForm.Dash && !isBasic)
            {
                MarkCompleted(skipped: false);
                return true;
            }

            return false;
        }

        public void SkipOnboarding()
        {
            if (IsCompleted)
            {
                return;
            }

            MarkCompleted(skipped: true);
        }

        public void ResetOnboarding()
        {
            MovedDistance = 0f;
            WasSkipped = false;
            CurrentStep = OnboardingStep.Move;
            _store.SetCompleted(false);
            StepChanged?.Invoke(CurrentStep);
        }

        public OnboardingPrompt GetCurrentPrompt(IReadOnlyList<RuneSkill> equippedSkills = null)
        {
            switch (CurrentStep)
            {
                case OnboardingStep.Move:
                    return new OnboardingPrompt(
                        OnboardingStep.Move,
                        1,
                        TotalSteps,
                        "Bước 1/4 · Di chuyển",
                        "Dùng phím WASD hoặc cần gạt để bước đi một đoạn ngắn.",
                        null,
                        MovedDistance / _requiredMoveDistance);
                case OnboardingStep.DrawDash:
                    return new OnboardingPrompt(
                        OnboardingStep.DrawDash,
                        2,
                        TotalSteps,
                        "Bước 2/4 · Lướt Né",
                        "Vẽ nét chéo (/) trong ô Cổ Ngữ rồi thả tay để Lướt Né.",
                        RuneGlyph.Diagonal,
                        0.25f);
                case OnboardingStep.CastBasicRune:
                    return new OnboardingPrompt(
                        OnboardingStep.CastBasicRune,
                        3,
                        TotalSteps,
                        "Bước 3/4 · Đòn cơ bản",
                        "Vẽ nét ngang (—) để tung chiêu tấn công cơ bản.",
                        RuneGlyph.Slash,
                        0.50f);
                case OnboardingStep.CastSpecialRune:
                {
                    RuneGlyph specialGlyph = FindFirstSpecialGlyph(equippedSkills, out string skillName);
                    string instruction = string.IsNullOrEmpty(skillName)
                        ? $"Vẽ {RuneGlyphs.Name(specialGlyph)} để thi triển tuyệt kỹ đặc biệt."
                        : $"Vẽ {RuneGlyphs.Name(specialGlyph)} để tung tuyệt kỹ {skillName}.";
                    return new OnboardingPrompt(
                        OnboardingStep.CastSpecialRune,
                        4,
                        TotalSteps,
                        "Bước 4/4 · Tuyệt kỹ cổ ngữ",
                        instruction,
                        specialGlyph,
                        0.75f);
                }
                default:
                    return new OnboardingPrompt(
                        OnboardingStep.Completed,
                        TotalSteps,
                        TotalSteps,
                        "Hoàn tất hướng dẫn",
                        "Sẵn sàng chinh phục hầm ngục Light Souls!",
                        null,
                        1f);
            }
        }

        private void TransitionTo(OnboardingStep next)
        {
            CurrentStep = next;
            StepChanged?.Invoke(CurrentStep);
        }

        private void MarkCompleted(bool skipped)
        {
            WasSkipped = skipped;
            CurrentStep = OnboardingStep.Completed;
            _store.SetCompleted(true);
            StepChanged?.Invoke(CurrentStep);
            if (skipped)
            {
                Skipped?.Invoke();
            }
            Completed?.Invoke();
        }

        private static RuneGlyph FindFirstSpecialGlyph(IReadOnlyList<RuneSkill> equippedSkills, out string skillName)
        {
            skillName = string.Empty;
            if (equippedSkills != null)
            {
                for (int i = 0; i < equippedSkills.Count; i++)
                {
                    RuneSkill s = equippedSkills[i];
                    if (s != null && !s.Basic && s.Form != RuneForm.Dash)
                    {
                        skillName = s.Name;
                        return s.Glyph;
                    }
                }
            }
            return RuneGlyph.Ring;
        }
    }

    /// <summary>
    /// Thin MonoBehaviour observer binding PlayerController events to RuneOnboardingStateMachine.
    /// Never locks player input and safely detaches on disable/destroy.
    /// </summary>
    public sealed class RuneOnboardingController : MonoBehaviour
    {
        private RuneOnboardingStateMachine _machine;
        private PlayerController _player;
        private Vector3 _lastPosition;
        private bool _hasLastPosition;

        public RuneOnboardingStateMachine StateMachine => EnsureMachine();
        public OnboardingStep CurrentStep => EnsureMachine().CurrentStep;
        public bool IsCompleted => EnsureMachine().IsCompleted;
        public PlayerController BoundPlayer => _player;

        public void Initialize(IOnboardingStore store, float requiredMoveDistance = RuneOnboardingStateMachine.DefaultRequiredMoveDistance)
        {
            _machine = new RuneOnboardingStateMachine(store, requiredMoveDistance);
        }

        public void BindPlayer(PlayerController player)
        {
            UnbindPlayer();
            _player = player;
            if (_player == null)
            {
                return;
            }

            _lastPosition = _player.transform.position;
            _hasLastPosition = true;

            if (_player.Movement != null)
            {
                _player.Movement.OnDashExecuted += HandleDashExecuted;
            }
            if (_player.Combat != null)
            {
                _player.Combat.OnRuneCast += HandleRuneCast;
            }
        }

        public OnboardingPrompt GetCurrentPrompt()
        {
            IReadOnlyList<RuneSkill> skills = _player != null && _player.Combat != null
                ? _player.Combat.CurrentRuneSkills
                : null;
            return EnsureMachine().GetCurrentPrompt(skills);
        }

        public void SkipOnboarding() => EnsureMachine().SkipOnboarding();

        public void ResetOnboarding()
        {
            _hasLastPosition = _player != null;
            if (_player != null)
            {
                _lastPosition = _player.transform.position;
            }
            EnsureMachine().ResetOnboarding();
        }

        private void Update()
        {
            if (_player == null || EnsureMachine().CurrentStep != OnboardingStep.Move)
            {
                return;
            }

            Vector3 current = _player.transform.position;
            if (!_hasLastPosition)
            {
                _lastPosition = current;
                _hasLastPosition = true;
                return;
            }

            float dx = current.x - _lastPosition.x;
            float dz = current.z - _lastPosition.z;
            float delta = Mathf.Sqrt(dx * dx + dz * dz);
            _lastPosition = current;

            // Ignore abrupt teleports larger than a normal single-frame move.
            if (delta > 0.001f && delta < 4f)
            {
                EnsureMachine().ReportMovedDistance(delta);
            }
        }

        private void OnDisable()
        {
            UnbindPlayer();
        }

        private void OnDestroy()
        {
            UnbindPlayer();
        }

        private void HandleDashExecuted()
        {
            EnsureMachine().ReportDashExecuted();
        }

        private void HandleRuneCast(RuneSkill skill)
        {
            EnsureMachine().ReportRuneCast(skill);
        }

        private void UnbindPlayer()
        {
            if (_player == null)
            {
                return;
            }

            if (_player.Movement != null)
            {
                _player.Movement.OnDashExecuted -= HandleDashExecuted;
            }
            if (_player.Combat != null)
            {
                _player.Combat.OnRuneCast -= HandleRuneCast;
            }

            _player = null;
            _hasLastPosition = false;
        }

        private RuneOnboardingStateMachine EnsureMachine()
        {
            if (_machine == null)
            {
                _machine = new RuneOnboardingStateMachine();
            }
            return _machine;
        }
    }
}
