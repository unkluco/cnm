using LightSouls.Combat.Runes;
using LightSouls.Game.Onboarding;
using NUnit.Framework;

namespace LightSouls.Onboarding.Tests
{
    public sealed class RuneOnboardingTests
    {
        [Test]
        public void FullFourStepFlow_CompletesAndPersists()
        {
            var store = new InMemoryOnboardingStore(false);
            var fsm = new RuneOnboardingStateMachine(store, 1.5f);
            int transitions = 0;
            bool completedFired = false;
            fsm.StepChanged += _ => transitions++;
            fsm.Completed += () => completedFired = true;

            Assert.AreEqual(OnboardingStep.Move, fsm.CurrentStep);
            Assert.IsFalse(fsm.ReportMovedDistance(0.8f));
            Assert.AreEqual(OnboardingStep.Move, fsm.CurrentStep);
            Assert.IsTrue(fsm.ReportMovedDistance(0.9f));
            Assert.AreEqual(OnboardingStep.DrawDash, fsm.CurrentStep);

            Assert.IsTrue(fsm.ReportDashExecuted());
            Assert.AreEqual(OnboardingStep.CastBasicRune, fsm.CurrentStep);

            Assert.IsTrue(fsm.ReportRuneCast(RuneGlyph.Slash, true, RuneForm.Weapon));
            Assert.AreEqual(OnboardingStep.CastSpecialRune, fsm.CurrentStep);

            Assert.IsTrue(fsm.ReportRuneCast(RuneGlyph.Ring, false, RuneForm.Nova));
            Assert.AreEqual(OnboardingStep.Completed, fsm.CurrentStep);
            Assert.IsTrue(fsm.IsCompleted);
            Assert.IsFalse(fsm.WasSkipped);
            Assert.IsTrue(store.IsCompleted());
            Assert.IsTrue(completedFired);
            Assert.AreEqual(4, transitions);

            // Re-creating with same store starts already completed.
            var reloaded = new RuneOnboardingStateMachine(store);
            Assert.IsTrue(reloaded.IsCompleted);
        }

        [Test]
        public void OutOfOrderAndInvalidEvents_AreSafelyIgnored()
        {
            var store = new InMemoryOnboardingStore(false);
            var fsm = new RuneOnboardingStateMachine(store, 1.5f);

            Assert.IsFalse(fsm.ReportMovedDistance(-2f));
            Assert.IsFalse(fsm.ReportMovedDistance(float.NaN));
            Assert.IsFalse(fsm.ReportDashExecuted());
            Assert.IsFalse(fsm.ReportRuneCast(RuneGlyph.Ring, false, RuneForm.Nova));
            Assert.AreEqual(OnboardingStep.Move, fsm.CurrentStep);

            Assert.IsTrue(fsm.ReportMovedDistance(2.0f));
            Assert.AreEqual(OnboardingStep.DrawDash, fsm.CurrentStep);
            Assert.IsFalse(fsm.ReportRuneCast(RuneGlyph.Slash, true, RuneForm.Weapon));
            Assert.IsTrue(fsm.ReportRuneCast(RuneGlyph.Diagonal, false, RuneForm.Dash));
            Assert.AreEqual(OnboardingStep.CastBasicRune, fsm.CurrentStep);
            Assert.IsFalse(fsm.ReportDashExecuted());
            Assert.IsFalse(fsm.ReportRuneCast(RuneGlyph.Ring, false, RuneForm.Nova));
            Assert.AreEqual(OnboardingStep.CastBasicRune, fsm.CurrentStep);
        }

        [Test]
        public void SkipAndReset_PersistAndRestoreProperly()
        {
            var store = new InMemoryOnboardingStore(false);
            var fsm = new RuneOnboardingStateMachine(store);
            bool skippedFired = false;
            fsm.Skipped += () => skippedFired = true;

            fsm.SkipOnboarding();
            Assert.IsTrue(fsm.IsCompleted);
            Assert.IsTrue(fsm.WasSkipped);
            Assert.IsTrue(skippedFired);
            Assert.IsTrue(store.IsCompleted());

            fsm.ResetOnboarding();
            Assert.IsFalse(fsm.IsCompleted);
            Assert.IsFalse(fsm.WasSkipped);
            Assert.AreEqual(OnboardingStep.Move, fsm.CurrentStep);
            Assert.AreEqual(0f, fsm.MovedDistance);
            Assert.IsFalse(store.IsCompleted());
        }

        [Test]
        public void GetCurrentPrompt_ReturnsVietnameseGuidanceAndDynamicSpecialSkill()
        {
            var fsm = new RuneOnboardingStateMachine(new InMemoryOnboardingStore(false));
            OnboardingPrompt p1 = fsm.GetCurrentPrompt();
            StringAssert.Contains("Di chuyển", p1.Title);

            fsm.ReportMovedDistance(2f);
            OnboardingPrompt p2 = fsm.GetCurrentPrompt();
            Assert.AreEqual(RuneGlyph.Diagonal, p2.GlyphHint);

            fsm.ReportDashExecuted();
            OnboardingPrompt p3 = fsm.GetCurrentPrompt();
            Assert.AreEqual(RuneGlyph.Slash, p3.GlyphHint);

            fsm.ReportRuneCast(RuneGlyph.Slash, true, RuneForm.Weapon);
            var special = new RuneSkill(RuneGlyph.Flame, "Hỏa Vũ", RuneForm.Nova, 4f, 1.5f);
            OnboardingPrompt p4 = fsm.GetCurrentPrompt(new[] { special });
            Assert.AreEqual(RuneGlyph.Flame, p4.GlyphHint);
            StringAssert.Contains("Hỏa Vũ", p4.Instruction);
        }
    }
}
