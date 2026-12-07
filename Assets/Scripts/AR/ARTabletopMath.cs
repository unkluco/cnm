using UnityEngine;

namespace LightSouls.AR
{
    public enum ARArenaTier
    {
        Small = 0,
        Medium = 1,
        Large = 2
    }

    /// <summary>
    /// Tính toán thuần C# cho AR Tabletop: chọn cỡ đấu trường theo kích thước mặt bàn
    /// và tính hệ số phóng đại XROrigin để giữ nguyên thế giới chiến đấu tỉ lệ 1m = 1 unit.
    /// </summary>
    public static class ARTabletopMath
    {
        public const float MinUserScaleMultiplier = 0.6f;
        public const float MaxUserScaleMultiplier = 1.8f;
        public const float MinOriginScale = 8f;
        public const float MaxOriginScale = 55f;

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

            float targetTabletopDiameter = Mathf.Clamp(minEdge * 0.85f, 0.45f, 1.35f);
            float baseScale = safeDiameter / targetTabletopDiameter;
            float clampedMult = Mathf.Clamp(userScaleMultiplier, MinUserScaleMultiplier, MaxUserScaleMultiplier);
            return Mathf.Clamp(baseScale / clampedMult, MinOriginScale, MaxOriginScale);
        }

        public static Pose ComputeAlignedOriginPose(Vector3 anchorPos, Quaternion anchorRot, Vector3 contentPivotWorld, float originScale)
        {
            float safeScale = Mathf.Max(0.01f, originScale);
            Quaternion invRot = Quaternion.Inverse(anchorRot);
            Vector3 originPos = contentPivotWorld - (invRot * anchorPos) * safeScale;
            return new Pose(originPos, invRot);
        }

        public static string FormatPlacementStatus(bool isARCore, bool hasActiveAnchor, Vector2 planeSizeMeters, float originScale)
        {
            if (!isARCore)
                return $"Camera + Gyro Fallback · Scale {originScale:0.0}x";

            return hasActiveAnchor
                ? $"ARCore đã neo ({planeSizeMeters.x:0.00}m×{planeSizeMeters.y:0.00}m) · Scale {originScale:0.0}x"
                : $"ARCore chưa tạo được neo (tạm đặt tại điểm chạm) · Scale {originScale:0.0}x";
        }
    }
}
