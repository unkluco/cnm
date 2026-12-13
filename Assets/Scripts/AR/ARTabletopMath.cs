using System.Collections.Generic;
using UnityEngine;

namespace LightSouls.AR
{
    public enum ARArenaTier
    {
        Small = 0,
        Medium = 1,
        Large = 2
    }

    public enum TabletopSurfaceLevel
    {
        SingleOrTabletop = 0,
        ElevatedTabletop = 1,
        LowFloor = 2
    }

    public readonly struct TabletopPlaneCandidate
    {
        public readonly int Id;
        public readonly Vector3 TargetPosition;
        public readonly Quaternion Rotation;
        public readonly Vector2 PlaneSize;
        public readonly float ViewportDistanceFromCenter;
        public readonly bool IsDirectRayHit;

        public TabletopPlaneCandidate(
            int id,
            Vector3 targetPosition,
            Quaternion rotation,
            Vector2 planeSize,
            float viewportDistanceFromCenter,
            bool isDirectRayHit)
        {
            Id = id;
            TargetPosition = targetPosition;
            Rotation = rotation;
            PlaneSize = planeSize;
            ViewportDistanceFromCenter = viewportDistanceFromCenter;
            IsDirectRayHit = isDirectRayHit;
        }
    }

    /// <summary>
    /// Tính toán thuần C# cho AR Tabletop: chấm điểm ưu tiên mặt bàn cao/gần camera/gần tâm màn hình,
    /// chọn cỡ đấu trường và tính hệ số phóng đại XROrigin để giữ nguyên thế giới chiến đấu tỉ lệ 1m = 1 unit.
    /// </summary>
    public static class ARTabletopMath
    {
        public const float MinUserScaleMultiplier = 0.6f;
        public const float MaxUserScaleMultiplier = 1.8f;
        public const float MinOriginScale = 8f;
        public const float MaxOriginScale = 55f;
        public const float MultiLevelHeightThresholdMeters = 0.18f;
        public const float MaxOffCenterAutoSnapViewportDist = 0.42f;

        public static Vector2 SanitizePlaneSize(Vector2 rawPlaneSize)
        {
            float sx = Mathf.Max(0.25f, Mathf.Abs(rawPlaneSize.x));
            float sy = Mathf.Max(0.25f, Mathf.Abs(rawPlaneSize.y));
            return new Vector2(sx, sy);
        }

        public static ARArenaTier SelectArenaTier(Vector2 planeSizeMeters)
        {
            float minEdge = Mathf.Min(Mathf.Abs(planeSizeMeters.x), Mathf.Abs(planeSizeMeters.y));
            if (minEdge < 0.55f) return ARArenaTier.Small;
            if (minEdge < 0.85f) return ARArenaTier.Medium;
            return ARArenaTier.Large;
        }

        public static float ComputeOriginScale(float arenaWorldDiameter, Vector2 detectedPlaneSize, float userScaleMultiplier = 1f)
        {
            float safeDiameter = Mathf.Max(8f, arenaWorldDiameter);
            float minEdge = Mathf.Min(Mathf.Abs(detectedPlaneSize.x), Mathf.Abs(detectedPlaneSize.y));
            if (minEdge <= 0.01f) minEdge = 0.8f;

            float targetTabletopDiameter = Mathf.Clamp(minEdge * 0.85f, 0.35f, 1.35f);
            float baseScale = safeDiameter / targetTabletopDiameter;
            float clampedMult = Mathf.Clamp(userScaleMultiplier, MinUserScaleMultiplier, MaxUserScaleMultiplier);
            return Mathf.Clamp(baseScale / clampedMult, MinOriginScale, MaxOriginScale);
        }

        /// <summary>
        /// Đường kính thực tế (tính bằng mét ngoài đời) mà đấu trường sẽ chiếm trên mặt bàn ứng với XROrigin scale.
        /// Dùng cho vòng tròn ngắm (reticle) để kích thước preview khớp 100% sau khi đặt.
        /// </summary>
        public static float ComputePreviewDiameterMeters(float arenaWorldDiameter, Vector2 detectedPlaneSize, float userScaleMultiplier = 1f)
        {
            float safeDiameter = Mathf.Max(8f, arenaWorldDiameter);
            float originScale = ComputeOriginScale(safeDiameter, detectedPlaneSize, userScaleMultiplier);
            return safeDiameter / Mathf.Max(0.01f, originScale);
        }

        public static Pose ComputeAlignedOriginPose(Vector3 anchorPos, Quaternion anchorRot, Vector3 contentPivotWorld, float originScale)
        {
            return ComputeAlignedOriginPoseFromTrackables(
                Vector3.zero,
                Quaternion.identity,
                anchorPos,
                anchorRot,
                contentPivotWorld,
                originScale,
                0f);
        }

        /// <summary>
        /// Tính vị trí và góc xoay của XROrigin sao cho điểm neo ARAnchor (con của TrackablesParent)
        /// luôn nằm trùng khít với tâm mô hình (contentPivotWorld) ở mọi tỉ lệ scale, mọi offset của TrackablesParent
        /// và mọi góc xoay chủ động (userYawDegrees) của người chơi.
        /// </summary>
        public static Pose ComputeAlignedOriginPoseFromTrackables(
            Vector3 trackablesLocalPos,
            Quaternion trackablesLocalRot,
            Vector3 anchorLocalPos,
            Quaternion anchorLocalRot,
            Vector3 contentPivotWorld,
            float originScale,
            float userYawDegrees = 0f)
        {
            float safeScale = Mathf.Max(0.01f, originScale);
            Vector3 anchorInOriginPos = trackablesLocalPos + (trackablesLocalRot * anchorLocalPos);
            Quaternion anchorInOriginRot = trackablesLocalRot * anchorLocalRot;

            // Góc xoay mong muốn của đấu trường so với điểm neo ngoài đời thực (cho phép người chơi xoay chủ động quanh trục Y)
            Quaternion desiredWorldRot = Quaternion.Euler(0f, userYawDegrees, 0f);
            Quaternion originRot = desiredWorldRot * Quaternion.Inverse(anchorInOriginRot);
            Vector3 originPos = contentPivotWorld - (originRot * (anchorInOriginPos * safeScale));
            return new Pose(originPos, originRot);
        }

        public static TabletopSurfaceLevel ClassifySurfaceLevel(
            Vector3 cameraPosition,
            Vector3 surfacePosition,
            Vector2 planeSize,
            float minDetectedY,
            float maxDetectedY)
        {
            float heightSpan = maxDetectedY - minDetectedY;
            if (heightSpan >= MultiLevelHeightThresholdMeters)
            {
                if (surfacePosition.y >= maxDetectedY - 0.15f)
                {
                    return TabletopSurfaceLevel.ElevatedTabletop;
                }

                if (surfacePosition.y <= minDetectedY + 0.15f)
                {
                    return TabletopSurfaceLevel.LowFloor;
                }

                return TabletopSurfaceLevel.ElevatedTabletop;
            }

            float dropBelowCamera = cameraPosition.y - surfacePosition.y;
            float area = Mathf.Abs(planeSize.x * planeSize.y);
            if (dropBelowCamera > 1.10f && area > 1.80f)
            {
                return TabletopSurfaceLevel.LowFloor;
            }

            return TabletopSurfaceLevel.SingleOrTabletop;
        }

        /// <summary>
        /// Chọn mặt phẳng đặt đấu trường tốt nhất: ưu tiên mặt bàn cao hơn sàn, gần camera hơn và gần tâm ngắm nhất.
        /// Không bao giờ ưu tiên diện tích lớn (vốn làm đấu trường rơi xuống nền nhà).
        /// </summary>
        public static bool SelectBestTabletopCandidate(
            Vector3 cameraPosition,
            IReadOnlyList<TabletopPlaneCandidate> candidates,
            out TabletopPlaneCandidate bestCandidate,
            out TabletopSurfaceLevel bestLevel)
        {
            bestCandidate = default;
            bestLevel = TabletopSurfaceLevel.SingleOrTabletop;

            if (candidates == null || candidates.Count == 0)
            {
                return false;
            }

            float minY = float.PositiveInfinity;
            float maxY = float.NegativeInfinity;
            int validHeightCount = 0;

            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                if (c.TargetPosition.y > cameraPosition.y - 0.05f) continue;
                if (c.ViewportDistanceFromCenter > 0.85f) continue;

                if (c.TargetPosition.y < minY) minY = c.TargetPosition.y;
                if (c.TargetPosition.y > maxY) maxY = c.TargetPosition.y;
                validHeightCount++;
            }

            if (validHeightCount == 0)
            {
                return false;
            }

            float heightSpan = Mathf.Max(0f, maxY - minY);
            bool hasMultiLevel = heightSpan >= MultiLevelHeightThresholdMeters;
            float bestScore = float.NegativeInfinity;
            bool found = false;

            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                if (c.TargetPosition.y > cameraPosition.y - 0.05f) continue;
                if (!c.IsDirectRayHit && c.ViewportDistanceFromCenter > MaxOffCenterAutoSnapViewportDist) continue;
                if (c.ViewportDistanceFromCenter > 0.85f) continue;

                TabletopSurfaceLevel level = ClassifySurfaceLevel(cameraPosition, c.TargetPosition, c.PlaneSize, minY, maxY);
                float normalizedHeight = heightSpan > 0.02f ? Mathf.Clamp01((c.TargetPosition.y - minY) / heightSpan) : 0.5f;
                float distToCamera = Vector3.Distance(cameraPosition, c.TargetPosition);
                float area = Mathf.Abs(c.PlaneSize.x * c.PlaneSize.y);

                float score = 0f;
                // 1. Ưu tiên mặt phẳng cao hơn (mặt bàn/hộp) so với sàn nhà bên dưới
                score += normalizedHeight * 4.5f;
                if (level == TabletopSurfaceLevel.ElevatedTabletop)
                {
                    score += 3.8f;
                }
                else if (level == TabletopSurfaceLevel.LowFloor)
                {
                    score -= hasMultiLevel ? 4.2f : 1.5f;
                }

                // Phạt mặt phẳng sàn quá rộng khi đã có mặt bàn khác
                if (hasMultiLevel && area > 1.8f)
                {
                    score -= 1.5f;
                }

                // 2. Ưu tiên gần camera hơn (tầm bàn 0.25m - 1.3m)
                score -= distToCamera * 1.85f;

                // 3. Ưu tiên gần tâm màn hình nhất
                score -= c.ViewportDistanceFromCenter * 5.6f;
                if (c.IsDirectRayHit)
                {
                    score += 1.25f;
                }

                if (!found || score > bestScore)
                {
                    bestScore = score;
                    bestCandidate = c;
                    bestLevel = level;
                    found = true;
                }
            }

            return found;
        }

        public static string FormatPlacementStatus(bool isARCore, bool hasActiveAnchor, Vector2 planeSizeMeters, float originScale)
        {
            if (!isARCore)
                return $"Camera + Gyro Fallback · Scale {originScale:0.0}x";

            return hasActiveAnchor
                ? $"ARCore đã neo ({planeSizeMeters.x:0.00}m×{planeSizeMeters.y:0.00}m) · Scale {originScale:0.0}x"
                : $"ARCore chưa tạo được neo (tạm đặt tại điểm chạm) · Scale {originScale:0.0}x";
        }

        public static string FormatReticleAimStatus(TabletopSurfaceLevel level, Vector2 planeSizeMeters, float distanceMeters)
        {
            Vector2 clean = SanitizePlaneSize(planeSizeMeters);
            return level switch
            {
                TabletopSurfaceLevel.ElevatedTabletop =>
                    $"Vòng ngắm: MẶT BÀN CAO ({clean.x:0.00}×{clean.y:0.00}m · cách {distanceMeters:0.00}m) — Chạm hoặc bấm Đặt",
                TabletopSurfaceLevel.LowFloor =>
                    $"Vòng ngắm đang ở MẶT SÀN THẤP (cách {distanceMeters:0.00}m) — Hướng lên mặt bàn cao hơn để đặt",
                _ =>
                    $"Vòng ngắm: Mặt phẳng ({clean.x:0.00}×{clean.y:0.00}m · cách {distanceMeters:0.00}m) — Chạm hoặc bấm Đặt"
            };
        }
    }
}
