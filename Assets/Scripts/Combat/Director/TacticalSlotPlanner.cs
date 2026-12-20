using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

namespace LightSouls.Combat.Director
{
    /// <summary>
    /// Tracks whether an agent trying to move has failed to make meaningful horizontal progress.
    /// </summary>
    public sealed class StallTracker
    {
        private readonly float _stallTimeoutSeconds;
        private readonly float _minProgressSqr;
        private Vector3 _anchorPos;
        private bool _hasAnchor;

        public bool IsStalled { get; private set; }
        public float StuckDuration { get; private set; }

        public StallTracker(float stallTimeoutSeconds = 1.25f, float minProgressDistance = 0.25f)
        {
            _stallTimeoutSeconds = Math.Max(0.05f, stallTimeoutSeconds);
            float dist = Math.Max(0.01f, minProgressDistance);
            _minProgressSqr = dist * dist;
        }

        public void Reset(Vector3 currentPos)
        {
            _anchorPos = currentPos;
            _hasAnchor = true;
            StuckDuration = 0f;
            IsStalled = false;
        }

        public bool Update(Vector3 pos, float dt, bool wantsMove)
        {
            if (!wantsMove)
            {
                Reset(pos);
                return false;
            }

            if (!_hasAnchor)
            {
                Reset(pos);
                return false;
            }

            float dx = pos.x - _anchorPos.x;
            float dz = pos.z - _anchorPos.z;
            if (dx * dx + dz * dz >= _minProgressSqr)
            {
                _anchorPos = pos;
                StuckDuration = 0f;
                IsStalled = false;
                return false;
            }

            StuckDuration += dt > 0f ? dt : 0f;
            IsStalled = StuckDuration >= _stallTimeoutSeconds;
            return IsStalled;
        }
    }

    /// <summary>
    /// Ring-slot geometry, non-crossing nearest-angle slot assignment, and NavMesh/LOS safety checks.
    /// </summary>
    public static class TacticalSlotPlanner
    {
        public static int ComputeRingPositions(Vector3 targetPos, float radius, int count, Vector3[] buffer, float startAngleRadians = 0f)
        {
            if (buffer == null || count <= 0 || buffer.Length == 0)
            {
                return 0;
            }

            int written = Math.Min(count, buffer.Length);
            float safeRadius = Math.Max(0f, radius);
            float step = (Mathf.PI * 2f) / count;

            for (int i = 0; i < written; i++)
            {
                float angle = startAngleRadians + i * step;
                buffer[i] = new Vector3(
                    targetPos.x + Mathf.Cos(angle) * safeRadius,
                    targetPos.y,
                    targetPos.z + Mathf.Sin(angle) * safeRadius);
            }

            return written;
        }

        public static Vector3[] ComputeRingPositions(Vector3 targetPos, float radius, int count)
        {
            if (count <= 0) return Array.Empty<Vector3>();
            var positions = new Vector3[count];
            ComputeRingPositions(targetPos, radius, count, positions);
            return positions;
        }

        /// <summary>
        /// Assigns unique slots to agents by minimizing angular distance and running a 2-opt uncrossing pass.
        /// Overflow agents (when agentCount &gt; slotCount) receive -1.
        /// </summary>
        public static int AssignSlots(
            Vector3 targetPos,
            IReadOnlyList<Vector3> agentPositions,
            IReadOnlyList<Vector3> slotPositions,
            int[] assignedSlotByAgent)
        {
            if (agentPositions == null || slotPositions == null || assignedSlotByAgent == null)
            {
                return 0;
            }

            int agentCount = Math.Min(agentPositions.Count, assignedSlotByAgent.Length);
            int slotCount = slotPositions.Count;
            if (agentCount == 0 || slotCount == 0)
            {
                for (int i = 0; i < agentCount; i++) assignedSlotByAgent[i] = -1;
                return 0;
            }

            var slotUsed = new bool[slotCount];
            var agentAngles = new float[agentCount];
            var slotAngles = new float[slotCount];

            for (int i = 0; i < agentCount; i++)
            {
                agentAngles[i] = FlatAngle(targetPos, agentPositions[i]);
                assignedSlotByAgent[i] = -1;
            }

            for (int s = 0; s < slotCount; s++)
            {
                slotAngles[s] = FlatAngle(targetPos, slotPositions[s]);
            }

            int assignedCount = 0;
            var agentUsed = new bool[agentCount];
            int limit = Math.Min(agentCount, slotCount);

            // Greedy global-minimum angular pairing picks the tightest free (agent, slot) pairs first.
            for (int k = 0; k < limit; k++)
            {
                int bestAgent = -1;
                int bestSlot = -1;
                float bestCost = float.PositiveInfinity;

                for (int a = 0; a < agentCount; a++)
                {
                    if (agentUsed[a]) continue;
                    for (int s = 0; s < slotCount; s++)
                    {
                        if (slotUsed[s]) continue;
                        float cost = AbsAngleDelta(agentAngles[a], slotAngles[s]);
                        if (cost < bestCost)
                        {
                            bestCost = cost;
                            bestAgent = a;
                            bestSlot = s;
                        }
                    }
                }

                if (bestAgent < 0 || bestSlot < 0) break;
                agentUsed[bestAgent] = true;
                slotUsed[bestSlot] = true;
                assignedSlotByAgent[bestAgent] = bestSlot;
                assignedCount++;
            }

            // 2-opt pass eliminates any remaining angular crossings between assigned pairs.
            bool improved = true;
            int guard = 0;
            while (improved && guard < agentCount * agentCount)
            {
                improved = false;
                guard++;
                for (int a = 0; a < agentCount; a++)
                {
                    int sa = assignedSlotByAgent[a];
                    if (sa < 0) continue;

                    for (int b = a + 1; b < agentCount; b++)
                    {
                        int sb = assignedSlotByAgent[b];
                        if (sb < 0) continue;

                        float current = AbsAngleDelta(agentAngles[a], slotAngles[sa]) +
                                        AbsAngleDelta(agentAngles[b], slotAngles[sb]);
                        float swapped = AbsAngleDelta(agentAngles[a], slotAngles[sb]) +
                                        AbsAngleDelta(agentAngles[b], slotAngles[sa]);

                        if (swapped + 0.0001f < current)
                        {
                            assignedSlotByAgent[a] = sb;
                            assignedSlotByAgent[b] = sa;
                            sa = sb;
                            improved = true;
                        }
                    }
                }
            }

            return assignedCount;
        }

        public static readonly float[] FlankRecoveryAnglesDegrees = { 45f, -45f, 90f, -90f };

        public static bool TryResolveSafeSlot(
            Vector3 candidate,
            Vector3 targetPos,
            int obstacleMask,
            out Vector3 safePos,
            float sampleRadius = 1.5f)
        {
            if (!NavMesh.SamplePosition(candidate, out NavMeshHit hit, Mathf.Max(0.1f, sampleRadius), NavMesh.AllAreas))
            {
                safePos = candidate;
                return false;
            }

            safePos = hit.position;
            if (obstacleMask == 0)
            {
                return true;
            }

            Vector3 from = safePos + Vector3.up * 0.9f;
            Vector3 to = targetPos + Vector3.up * 0.9f;
            bool blocked = Physics.Linecast(from, to, obstacleMask, QueryTriggerInteraction.Ignore);
            return !blocked;
        }

        /// <summary>
        /// Probes radial flank angles (+45, -45, +90, -90 deg) around targetPos at innerRadius,
        /// falling back to outerRadius if all inner candidates are blocked or off-NavMesh.
        /// </summary>
        public static bool TryFindFlankRecoverySlot(
            Vector3 agentPos,
            Vector3 targetPos,
            float innerRadius,
            float outerRadius,
            int obstacleMask,
            out Vector3 safeSlot,
            float sampleRadius = 1.5f)
        {
            float baseAngle = FlatAngle(targetPos, agentPos);
            float inner = Math.Max(0.25f, innerRadius);
            for (int i = 0; i < FlankRecoveryAnglesDegrees.Length; i++)
            {
                Vector3 candidate = PointOnRing(targetPos, inner, baseAngle + FlankRecoveryAnglesDegrees[i] * Mathf.Deg2Rad);
                if (TryResolveSafeSlot(candidate, targetPos, obstacleMask, out safeSlot, sampleRadius))
                {
                    return true;
                }
            }

            float outer = Math.Max(0.25f, outerRadius);
            if (outer > inner + 0.01f)
            {
                for (int i = 0; i < FlankRecoveryAnglesDegrees.Length; i++)
                {
                    Vector3 candidate = PointOnRing(targetPos, outer, baseAngle + FlankRecoveryAnglesDegrees[i] * Mathf.Deg2Rad);
                    if (TryResolveSafeSlot(candidate, targetPos, obstacleMask, out safeSlot, sampleRadius))
                    {
                        return true;
                    }
                }
            }

            safeSlot = targetPos;
            return false;
        }

        /// <summary>
        /// Pure angle-fallback variant of <see cref="TryFindFlankRecoverySlot"/> for NavMesh-free unit tests.
        /// </summary>
        public static bool TryFindFlankRecoverySlot(
            Vector3 agentPos,
            Vector3 targetPos,
            float innerRadius,
            float outerRadius,
            Func<Vector3, bool> isSlotValid,
            out Vector3 safeSlot)
        {
            if (isSlotValid == null)
            {
                safeSlot = targetPos;
                return false;
            }

            float baseAngle = FlatAngle(targetPos, agentPos);
            float inner = Math.Max(0.25f, innerRadius);
            for (int i = 0; i < FlankRecoveryAnglesDegrees.Length; i++)
            {
                Vector3 candidate = PointOnRing(targetPos, inner, baseAngle + FlankRecoveryAnglesDegrees[i] * Mathf.Deg2Rad);
                if (isSlotValid(candidate))
                {
                    safeSlot = candidate;
                    return true;
                }
            }

            float outer = Math.Max(0.25f, outerRadius);
            if (outer > inner + 0.01f)
            {
                for (int i = 0; i < FlankRecoveryAnglesDegrees.Length; i++)
                {
                    Vector3 candidate = PointOnRing(targetPos, outer, baseAngle + FlankRecoveryAnglesDegrees[i] * Mathf.Deg2Rad);
                    if (isSlotValid(candidate))
                    {
                        safeSlot = candidate;
                        return true;
                    }
                }
            }

            safeSlot = targetPos;
            return false;
        }

        public static float AbsAngleDelta(float a, float b)
        {
            float delta = Mathf.Abs(Mathf.DeltaAngle(a * Mathf.Rad2Deg, b * Mathf.Rad2Deg));
            return delta * Mathf.Deg2Rad;
        }

        private static Vector3 PointOnRing(Vector3 center, float radius, float angleRadians)
        {
            return new Vector3(
                center.x + Mathf.Cos(angleRadians) * radius,
                center.y,
                center.z + Mathf.Sin(angleRadians) * radius);
        }

        private static float FlatAngle(Vector3 origin, Vector3 point)
        {
            return Mathf.Atan2(point.z - origin.z, point.x - origin.x);
        }
    }
}
