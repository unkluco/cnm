using LightSouls.Combat.Runes;
using UnityEngine;

namespace LightSouls.Game.Onboarding
{
    public enum OnboardingStep
    {
        Move = 0,
        DrawDash = 1,
        CastBasicRune = 2,
        CastSpecialRune = 3,
        Completed = 4
    }

    public readonly struct OnboardingPrompt
    {
        public readonly OnboardingStep Step;
        public readonly int StepNumber;
        public readonly int TotalSteps;
        public readonly string Title;
        public readonly string Instruction;
        public readonly RuneGlyph? GlyphHint;
        public readonly float Progress01;

        public OnboardingPrompt(
            OnboardingStep step,
            int stepNumber,
            int totalSteps,
            string title,
            string instruction,
            RuneGlyph? glyphHint,
            float progress01)
        {
            Step = step;
            StepNumber = stepNumber;
            TotalSteps = totalSteps;
            Title = title ?? string.Empty;
            Instruction = instruction ?? string.Empty;
            GlyphHint = glyphHint;
            Progress01 = Mathf.Clamp01(progress01);
        }
    }

    public interface IOnboardingStore
    {
        bool IsCompleted();
        void SetCompleted(bool completed);
    }

    public sealed class PlayerPrefsOnboardingStore : IOnboardingStore
    {
        public const string CompletedPrefKey = "onboarding.v1.completed";

        public bool IsCompleted()
        {
            return PlayerPrefs.GetInt(CompletedPrefKey, 0) == 1;
        }

        public void SetCompleted(bool completed)
        {
            PlayerPrefs.SetInt(CompletedPrefKey, completed ? 1 : 0);
            PlayerPrefs.Save();
        }
    }

    public sealed class InMemoryOnboardingStore : IOnboardingStore
    {
        private bool _completed;

        public InMemoryOnboardingStore(bool initialCompleted = false)
        {
            _completed = initialCompleted;
        }

        public bool IsCompleted() => _completed;
        public void SetCompleted(bool completed) => _completed = completed;
    }
}
