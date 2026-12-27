using LightSouls.Combat.Runes;
using LightSouls.Common;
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

        private readonly string _explicitKey;
        private readonly string _playerId;

        public PlayerPrefsOnboardingStore(string key = null, string playerId = null)
        {
            _explicitKey = string.IsNullOrWhiteSpace(key) ? null : key;
            _playerId = playerId;
        }

        public bool IsCompleted()
        {
            if (_explicitKey == null && AccountStorageScope.IsLocalAdmin)
            {
                return false;
            }
            return PlayerPrefs.GetInt(ResolveKey(), 0) == 1;
        }

        public void SetCompleted(bool completed)
        {
            if (_explicitKey == null && AccountStorageScope.IsLocalAdmin)
            {
                return;
            }
            PlayerPrefs.SetInt(ResolveKey(), completed ? 1 : 0);
            PlayerPrefs.Save();
        }

        private string ResolveKey()
        {
            return _explicitKey ?? AccountStorageScope.GetAccountPrefKey(CompletedPrefKey, _playerId);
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
