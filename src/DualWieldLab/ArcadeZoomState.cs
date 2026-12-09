using System;

namespace DualWieldLab;

internal sealed class ArcadeZoomState
{
    internal const float MaxDegrees = 20f;
    // EFT's own lowest setting is 50 degrees; the zoom never goes below 35.
    internal const float MinFov = 35f;

    internal bool Applied { get; private set; }
    internal float BaseFov { get; private set; }

    internal int Update(bool wanted, float baseFov)
    {
        if (wanted == Applied) return 0;
        Applied = wanted;
        if (wanted) BaseFov = baseFov;
        return wanted ? 1 : -1;
    }

    internal static float Target(float baseFov, float degrees)
        => Math.Max(MinFov, baseFov - Math.Max(0f, Math.Min(MaxDegrees, degrees)));
}
