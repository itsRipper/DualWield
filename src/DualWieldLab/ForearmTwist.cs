using System;
using System.Numerics;

namespace DualWieldLab;

// The wrist bends but cannot twist: the native arm carries the roll on two twist bones between the elbow and the palm
// (Forearm2, Forearm3).
internal static class ForearmTwist
{
    internal const float BoneShare = 1f / 3f;

    // A half-turn swing has no defined twist and gives 0.
    internal static float RollDegrees(Quaternion rotation, Vector3 axis)
    {
        float along = Vector3.Dot(new Vector3(rotation.X, rotation.Y, rotation.Z), axis);
        if (along * along + rotation.W * rotation.W < 1e-12f) return 0f;
        float degrees = 2f * (float)Math.Atan2(along, rotation.W) * 180f / (float)Math.PI;
        if (degrees > 180f) degrees -= 360f;
        else if (degrees <= -180f) degrees += 360f;
        return degrees;
    }
}
