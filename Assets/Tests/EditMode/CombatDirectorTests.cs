using System.Collections.Generic;
using LightSouls.Combat.Director;
using NUnit.Framework;
using UnityEngine;

namespace LightSouls.MapGeneration.Tests
{
    public class CombatDirectorTests
    {
        [Test]
        public void DefaultTokenCostsMatchRoleWeights()
        {
            Assert.AreEqual(1, CombatDirectorConfig.GetDefaultTokenCost(CombatRole.MeleeFodder));
            Assert.AreEqual(1, CombatDirectorConfig.GetDefaultTokenCost(CombatRole.Ranged));
            Assert.AreEqual(2, CombatDirectorConfig.GetDefaultTokenCost(CombatRole.Elite));
            Assert.AreEqual(3, CombatDirectorConfig.GetDefaultTokenCost(CombatRole.Boss));
        }

        [Test]
        public void TokenPoolEnforcesBudgetAndWeightedCosts()
        {
            var config = new CombatDirectorConfig
            {
                MaxTokenBudget = 4,
                DefaultLeaseSeconds = 3f,
                UnitCooldownSeconds = 1f
            };
            var pool = new AttackTokenPool(config);

            var eliteReq = new TokenRequest(1, CombatRole.Elite, CombatDirectorConfig.GetDefaultTokenCost(CombatRole.Elite), 3f, true, 0f);
            var fodder1 = new TokenRequest(2, CombatRole.MeleeFodder, CombatDirectorConfig.GetDefaultTokenCost(CombatRole.MeleeFodder), 2f, true, 0f);
            var fodder2 = new TokenRequest(3, CombatRole.MeleeFodder, CombatDirectorConfig.GetDefaultTokenCost(CombatRole.MeleeFodder), 2f, true, 0f);
            var fodder3 = new TokenRequest(4, CombatRole.MeleeFodder, CombatDirectorConfig.GetDefaultTokenCost(CombatRole.MeleeFodder), 1f, true, 0f);

            Assert.IsTrue(pool.TryRequestToken(eliteReq, 0f, out AttackTokenLease eliteLease));
            Assert.AreEqual(2, eliteLease.Cost);
            Assert.AreEqual(2, pool.UsedBudget);
            Assert.AreEqual(2, pool.AvailableBudget);

            Assert.IsTrue(pool.TryRequestToken(fodder1, 0f, out _));
            Assert.IsTrue(pool.TryRequestToken(fodder2, 0f, out _));
            Assert.AreEqual(4, pool.UsedBudget);
            Assert.AreEqual(0, pool.AvailableBudget);

            // Budget exhausted: third fodder must be denied.
            Assert.IsFalse(pool.TryRequestToken(fodder3, 0f, out AttackTokenLease denied));
            Assert.IsFalse(denied.IsValid);
            Assert.AreEqual(3, pool.ActiveLeaseCount);
        }

        [Test]
        public void TokenPoolBossOverrideGrantsWithoutBudgetLeak()
        {
            var config = new CombatDirectorConfig { MaxTokenBudget = 2, DefaultLeaseSeconds = 3f, UnitCooldownSeconds = 0.5f };
            var pool = new AttackTokenPool(config);

            var fodder = new TokenRequest(10, CombatRole.Elite, 2, 2f, true, 0f);
            var boss = new TokenRequest(99, CombatRole.Boss, 3, 5f, true, 0f, isBossImmune: true);

            Assert.IsTrue(pool.TryRequestToken(fodder, 0f, out AttackTokenLease fodderLease));
            Assert.AreEqual(2, pool.UsedBudget);

            Assert.IsTrue(pool.TryRequestToken(boss, 0f, out AttackTokenLease bossLease));
            Assert.IsTrue(bossLease.IsBossOverride);
            Assert.AreEqual(2, pool.ActiveLeaseCount);
            Assert.AreEqual(2, pool.UsedBudget);

            // Releasing the overridden boss lease must not subtract from the fodder's charged budget.
            Assert.IsTrue(pool.ReleaseToken(bossLease.LeaseId, 0.5f, false));
            Assert.AreEqual(2, pool.UsedBudget);
            Assert.AreEqual(0, pool.AvailableBudget);

            Assert.IsTrue(pool.ReleaseToken(fodderLease.LeaseId, 0.5f, false));
            Assert.AreEqual(0, pool.UsedBudget);
            Assert.AreEqual(2, pool.AvailableBudget);
        }

        [Test]
        public void TokenPoolPrioritizesWaitTimeToPreventStarvation()
        {
            var config = new CombatDirectorConfig { MaxTokenBudget = 1, DefaultLeaseSeconds = 2f, UnitCooldownSeconds = 0.5f };
            var pool = new AttackTokenPool(config);

            var closeNewcomer = new TokenRequest(1, CombatRole.MeleeFodder, 1, 1.0f, true, 0.0f);
            var starvedWaiter = new TokenRequest(2, CombatRole.MeleeFodder, 1, 5.0f, true, 3.0f);

            var granted = new List<AttackTokenLease>();
            pool.EvaluatePendingRequests(new[] { closeNewcomer, starvedWaiter }, 10f, granted);

            Assert.AreEqual(1, granted.Count);
            Assert.AreEqual(2, granted[0].AgentId, "Long-waiting enemy should win over freshly arrived closer enemy.");
        }

        [Test]
        public void TokenPoolRevocationAndLeaseExpiryPreventDeadlock()
        {
            var config = new CombatDirectorConfig { MaxTokenBudget = 1, DefaultLeaseSeconds = 2f, UnitCooldownSeconds = 1f };
            var pool = new AttackTokenPool(config);

            var req1 = new TokenRequest(1, CombatRole.MeleeFodder, 1, 2f, true, 0f);
            var req2 = new TokenRequest(2, CombatRole.MeleeFodder, 1, 2f, true, 0f);

            Assert.IsTrue(pool.TryRequestToken(req1, 0f, out _));
            Assert.IsFalse(pool.TryRequestToken(req2, 0.5f, out _));

            // Immediate revocation frees budget cleanly.
            Assert.IsTrue(pool.RevokeAgent(1, 0.5f, applyCooldown: false));
            Assert.IsFalse(pool.HasActiveToken(1));
            Assert.AreEqual(1, pool.AvailableBudget);
            Assert.IsTrue(pool.TryRequestToken(req2, 0.6f, out _));

            // Advance past lease expiry: agent 2 expires automatically and agent 1 can take a new token.
            pool.Tick(3.0f);
            Assert.IsFalse(pool.HasActiveToken(2));
            Assert.AreEqual(0, pool.ActiveLeaseCount);
            Assert.AreEqual(1, pool.AvailableBudget);
            Assert.IsTrue(pool.TryRequestToken(req1, 3.0f, out _));
        }

        [Test]
        public void TacticalTreeRunnerAbortAlwaysInvokesOnEnd()
        {
            int starts = 0;
            int ends = 0;

            var runningAction = new BTActionNode(
                "Channel",
                ctx => BTStatus.Running,
                onStart: ctx => starts++,
                onEnd: ctx => ends++);

            var runner = new TacticalTreeRunner(runningAction);
            var context = new TacticalContext();

            Assert.AreEqual(BTStatus.Running, runner.Tick(context));
            Assert.AreEqual(1, starts);
            Assert.AreEqual(0, ends);
            Assert.AreEqual(1, runner.ActiveActionCount);

            runner.Abort(context);
            Assert.AreEqual(1, ends);
            Assert.AreEqual(0, runner.ActiveActionCount);

            // Second abort is idempotent and must not double-invoke OnEnd.
            runner.Abort(context);
            Assert.AreEqual(1, ends);
        }

        [Test]
        public void DefaultEnemyTreeUtilityRankingAndTelegraphCancel()
        {
            var runner = new TacticalTreeRunner(TacticalTreeBuilder.CreateDefaultEnemyTree());
            var ctx = new TacticalContext();

            // No token, clear path -> OrbitWait
            ctx.HpRatio = 1f;
            ctx.HasToken = false;
            ctx.InAttackRange = false;
            ctx.HasClearPath = true;
            ctx.IsStalled = false;
            runner.Tick(ctx);
            Assert.AreEqual(TacticalState.OrbitWait, ctx.DesiredState);

            // Has token, out of range -> Engage
            ctx.HasToken = true;
            runner.Tick(ctx);
            Assert.AreEqual(TacticalState.Engage, ctx.DesiredState);

            // Stalled -> Flank outscores Engage
            ctx.IsStalled = true;
            runner.Tick(ctx);
            Assert.AreEqual(TacticalState.Flank, ctx.DesiredState);

            // Has token, in range, clear path -> Telegraph
            ctx.IsStalled = false;
            ctx.InAttackRange = true;
            runner.Tick(ctx);
            Assert.AreEqual(TacticalState.Telegraph, ctx.DesiredState);

            // Stun revokes/aborts active Telegraph and increments TelegraphCanceledCount
            ctx.IsStunned = true;
            runner.Tick(ctx);
            Assert.AreEqual(TacticalState.Idle, ctx.DesiredState);
            Assert.AreEqual(1, ctx.TelegraphCanceledCount);

            // Low HP non-boss retreats even with token
            ctx.IsStunned = false;
            ctx.HpRatio = 0.2f;
            ctx.IsBoss = false;
            runner.Tick(ctx);
            Assert.AreEqual(TacticalState.Retreat, ctx.DesiredState);

            // Boss at low HP never retreats; stays in Telegraph
            ctx.IsBoss = true;
            runner.Tick(ctx);
            Assert.AreEqual(TacticalState.Telegraph, ctx.DesiredState);
        }

        [Test]
        public void SlotPlannerAssignsUniqueNearestAngleSlotsWithoutCrossings()
        {
            Vector3 center = Vector3.zero;
            Vector3[] slots = TacticalSlotPlanner.ComputeRingPositions(center, 2.0f, 8);
            Assert.AreEqual(8, slots.Length);

            var agents = new[]
            {
                new Vector3(3.0f, 0f, 0.1f),   // ~0 deg -> slot 0
                new Vector3(-3.0f, 0f, -0.1f), // ~180 deg -> slot 4
                new Vector3(0.05f, 0f, 3.0f),  // ~90 deg -> slot 2
                new Vector3(0.05f, 0f, -3.0f)  // ~270 deg -> slot 6
            };

            var assigned = new int[agents.Length];
            int count = TacticalSlotPlanner.AssignSlots(center, agents, slots, assigned);

            Assert.AreEqual(4, count);
            Assert.AreEqual(0, assigned[0]);
            Assert.AreEqual(4, assigned[1]);
            Assert.AreEqual(2, assigned[2]);
            Assert.AreEqual(6, assigned[3]);

            // Overflow check: 3 agents with only 2 slots -> one receives -1.
            Vector3[] tinyRing = TacticalSlotPlanner.ComputeRingPositions(center, 2.0f, 2);
            var overflowAssigned = new int[3];
            int tinyCount = TacticalSlotPlanner.AssignSlots(center, new[]
            {
                new Vector3(2f, 0f, 0f),
                new Vector3(-2f, 0f, 0f),
                new Vector3(0f, 0f, 2f)
            }, tinyRing, overflowAssigned);
            Assert.AreEqual(2, tinyCount);
            Assert.IsTrue(overflowAssigned[0] == -1 || overflowAssigned[1] == -1 || overflowAssigned[2] == -1);
        }

        [Test]
        public void StallTrackerDetectsStuckAndResetsOnMovementOrStop()
        {
            var tracker = new StallTracker(stallTimeoutSeconds: 1.0f, minProgressDistance: 0.3f);

            Assert.IsFalse(tracker.Update(Vector3.zero, 0.4f, true));
            Assert.IsFalse(tracker.Update(new Vector3(0.05f, 0f, 0.05f), 0.4f, true));
            Assert.IsFalse(tracker.Update(new Vector3(0.1f, 0f, 0f), 0.4f, true));
            Assert.IsTrue(tracker.Update(new Vector3(0.1f, 0f, 0f), 0.3f, true));
            Assert.IsTrue(tracker.IsStalled);

            // Meaningful horizontal progress clears stall.
            Assert.IsFalse(tracker.Update(new Vector3(1.0f, 0f, 0f), 0.1f, true));
            Assert.IsFalse(tracker.IsStalled);

            // Re-stall, then verify stopping clears stall.
            Assert.IsTrue(tracker.Update(new Vector3(1.0f, 0f, 0f), 1.2f, true));
            Assert.IsFalse(tracker.Update(new Vector3(1.0f, 0f, 0f), 0.1f, false));
            Assert.IsFalse(tracker.IsStalled);
        }

        [Test]
        public void NotifyAttackCompletedReleasesWithCooldownAndHandsOffToOtherAgent()
        {
            var targetGo = new GameObject("Target");
            var directorGo = new GameObject("Director");
            var goA = new GameObject("AdapterA");
            var goB = new GameObject("AdapterB");

            try
            {
                targetGo.transform.position = Vector3.zero;
                goA.transform.position = new Vector3(2f, 0f, 0f);
                goB.transform.position = new Vector3(-2f, 0f, 0f);

                var director = directorGo.AddComponent<CombatDirector>();
                director.SetConfig(new CombatDirectorConfig
                {
                    MaxTokenBudget = 1,
                    DefaultLeaseSeconds = 5f,
                    UnitCooldownSeconds = 1.0f,
                    ObstacleLayerMask = 0
                });
                director.SetTarget(targetGo.transform);

                var adapterA = goA.AddComponent<DirectedEnemyAdapter>();
                adapterA.ConfigureRole(CombatRole.MeleeFodder);
                adapterA.SetDirector(director);
                director.Register(adapterA);

                var adapterB = goB.AddComponent<DirectedEnemyAdapter>();
                adapterB.ConfigureRole(CombatRole.MeleeFodder);
                adapterB.SetDirector(director);
                director.Register(adapterB);

                director.TickDirector(1.0f, 0.1f);
                DirectedEnemyAdapter firstHolder = adapterA.HasToken ? adapterA : (adapterB.HasToken ? adapterB : null);
                DirectedEnemyAdapter secondAgent = firstHolder == adapterA ? adapterB : adapterA;
                Assert.NotNull(firstHolder);
                Assert.IsFalse(secondAgent.HasToken);
                Assert.AreEqual(1, director.TotalTokensGranted);
                Assert.AreEqual(1, director.DistinctAgentsGrantedCount);
                Assert.AreEqual(1, director.PeakUsedTokenBudget);

                firstHolder.NotifyAttackCompleted();
                Assert.IsFalse(firstHolder.HasToken);
                Assert.AreEqual(0, director.UsedTokenBudget);
                Assert.IsTrue(director.TokenPool.IsOnCooldown(firstHolder.AgentId, 1.0f));

                director.TickDirector(1.1f, 0.1f);
                Assert.IsFalse(firstHolder.HasToken);
                Assert.IsTrue(secondAgent.HasToken, "Completed holder must enter cooldown so waiting agent receives next token.");
                Assert.AreEqual(2, director.TotalTokensGranted);
                Assert.AreEqual(2, director.DistinctAgentsGrantedCount);
                Assert.AreEqual(1, director.PeakUsedTokenBudget);
            }
            finally
            {
                Object.DestroyImmediate(goA);
                Object.DestroyImmediate(goB);
                Object.DestroyImmediate(directorGo);
                Object.DestroyImmediate(targetGo);
            }
        }

        [Test]
        public void DirectorTracksDiagnosticCountersAcrossGrantRevokeAndExpiry()
        {
            var targetGo = new GameObject("Target");
            var directorGo = new GameObject("Director");
            var goA = new GameObject("AdapterA");
            var goB = new GameObject("AdapterB");

            try
            {
                goA.transform.position = new Vector3(2f, 0f, 0f);
                goB.transform.position = new Vector3(-2f, 0f, 0f);

                var director = directorGo.AddComponent<CombatDirector>();
                director.SetConfig(new CombatDirectorConfig
                {
                    MaxTokenBudget = 2,
                    DefaultLeaseSeconds = 1.0f,
                    UnitCooldownSeconds = 0.5f,
                    ObstacleLayerMask = 0
                });
                director.SetTarget(targetGo.transform);

                var adapterA = goA.AddComponent<DirectedEnemyAdapter>();
                adapterA.ConfigureRole(CombatRole.MeleeFodder);
                adapterA.SetDirector(director);
                director.Register(adapterA);

                var adapterB = goB.AddComponent<DirectedEnemyAdapter>();
                adapterB.ConfigureRole(CombatRole.MeleeFodder);
                adapterB.SetDirector(director);
                director.Register(adapterB);

                director.TickDirector(0.0f, 0.1f);
                Assert.AreEqual(2, director.UsedTokenBudget);
                Assert.AreEqual(2, director.PeakUsedTokenBudget);
                Assert.AreEqual(2, director.TotalTokensGranted);
                Assert.AreEqual(2, director.DistinctAgentsGrantedCount);
                Assert.AreEqual(0, director.TotalTokensRevoked);
                Assert.AreEqual(0, director.TotalLeasesExpired);

                director.ForceRevokeAgent(adapterA.AgentId, false);
                Assert.AreEqual(1, director.TotalTokensRevoked);
                Assert.IsFalse(adapterA.HasToken);

                // Advance past lease expiry for adapterB.
                director.TickDirector(1.05f, 0.1f);
                Assert.GreaterOrEqual(director.TotalLeasesExpired, 1);
                Assert.GreaterOrEqual(director.MaxObservedLeaseAgeSeconds, 1.0f);
                Assert.AreEqual(2, director.PeakUsedTokenBudget);
            }
            finally
            {
                Object.DestroyImmediate(goA);
                Object.DestroyImmediate(goB);
                Object.DestroyImmediate(directorGo);
                Object.DestroyImmediate(targetGo);
            }
        }

        [Test]
        public void TryFindFlankRecoverySlotProbesExpectedAnglesAndFallsBackToOuterRing()
        {
            Vector3 target = Vector3.zero;
            Vector3 agent = new Vector3(4f, 0f, 0f); // baseAngle = 0 deg
            var probed = new List<Vector3>();

            // Case 1: +45 inner blocked, -45 inner valid -> returns -45 deg on inner ring.
            bool foundInner = TacticalSlotPlanner.TryFindFlankRecoverySlot(
                agent,
                target,
                2.0f,
                4.0f,
                candidate =>
                {
                    probed.Add(candidate);
                    return candidate.z < 0f;
                },
                out Vector3 innerSlot);

            Assert.IsTrue(foundInner);
            Assert.AreEqual(2, probed.Count);
            Assert.Greater(probed[0].z, 0f, "First probe must be +45 degrees.");
            Assert.Less(innerSlot.z, 0f, "Second probe must be -45 degrees.");
            Assert.AreEqual(2.0f, new Vector2(innerSlot.x, innerSlot.z).magnitude, 0.01f);

            // Case 2: all 4 inner candidates blocked -> falls back to outer ring (+90 deg).
            probed.Clear();
            bool foundOuter = TacticalSlotPlanner.TryFindFlankRecoverySlot(
                agent,
                target,
                2.0f,
                4.0f,
                candidate =>
                {
                    probed.Add(candidate);
                    float r = new Vector2(candidate.x, candidate.z).magnitude;
                    return r > 3.5f && Mathf.Abs(candidate.x) < 0.05f && candidate.z > 0f;
                },
                out Vector3 outerSlot);

            Assert.IsTrue(foundOuter);
            Assert.AreEqual(7, probed.Count, "Should probe 4 inner then +45, -45, +90 outer.");
            Assert.AreEqual(4.0f, new Vector2(outerSlot.x, outerSlot.z).magnitude, 0.01f);

            // Case 3: all 8 candidates blocked -> returns false.
            probed.Clear();
            bool foundNone = TacticalSlotPlanner.TryFindFlankRecoverySlot(
                agent,
                target,
                2.0f,
                4.0f,
                candidate =>
                {
                    probed.Add(candidate);
                    return false;
                },
                out _);

            Assert.IsFalse(foundNone);
            Assert.AreEqual(8, probed.Count);
        }
    }
}
