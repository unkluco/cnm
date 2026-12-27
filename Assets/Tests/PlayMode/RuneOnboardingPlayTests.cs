using System.Collections;
using LightSouls.Combat.Runes;
using LightSouls.Game.Onboarding;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace LightSouls.Stability.Tests
{
    public sealed class RuneOnboardingPlayTests
    {
        private GameObject _host;

        [TearDown]
        public void TearDown()
        {
            if (_host != null)
            {
                Object.Destroy(_host);
                _host = null;
            }
        }

        [UnityTest]
        public IEnumerator OnboardingOverlay_GuidesThroughFourStepsSkipAndReset()
        {
            _host = new GameObject("OnboardingPlayTest");
            var controller = _host.AddComponent<RuneOnboardingController>();
            var overlay = _host.AddComponent<RuneOnboardingOverlay>();
            var store = new InMemoryOnboardingStore(false);
            controller.Initialize(store, 1.5f);
            overlay.Bind(controller);
            yield return null;

            Assert.IsTrue(overlay.IsVisible);
            StringAssert.Contains("Bước 1/4", overlay.CurrentTitleText);

            controller.StateMachine.ReportMovedDistance(2.0f);
            yield return null;
            StringAssert.Contains("Bước 2/4", overlay.CurrentTitleText);

            controller.StateMachine.ReportDashExecuted();
            yield return null;
            StringAssert.Contains("Bước 3/4", overlay.CurrentTitleText);

            controller.StateMachine.ReportRuneCast(RuneGlyph.Slash, true, RuneForm.Weapon);
            yield return null;
            StringAssert.Contains("Bước 4/4", overlay.CurrentTitleText);

            controller.StateMachine.ReportRuneCast(RuneGlyph.Ring, false, RuneForm.Nova);
            yield return null;
            Assert.IsTrue(controller.IsCompleted);
            Assert.IsFalse(overlay.IsVisible);

            controller.ResetOnboarding();
            yield return null;
            Assert.IsFalse(controller.IsCompleted);
            Assert.IsTrue(overlay.IsVisible);
            StringAssert.Contains("Bước 1/4", overlay.CurrentTitleText);

            controller.SkipOnboarding();
            yield return null;
            Assert.IsTrue(controller.IsCompleted);
            Assert.IsFalse(overlay.IsVisible);
        }
    }
}
