using System;
using System.Numerics;

namespace DualWieldLab;

internal static class ArmCarry
{
    internal static RigidPose Hold(RigidPose mirroredGun, RigidPose mirroredPalm, RigidPose leftGun)
        => leftGun * (mirroredGun.Inverse() * mirroredPalm);

    internal static (Quaternion Upper, Quaternion Forearm) Aim(Vector3 shoulder, Vector3 elbow, Vector3 palm, Vector3 elbowTarget, Vector3 palmTarget)
    {
        Quaternion upper = FromTo(elbow - shoulder, elbowTarget - shoulder);
        Vector3 movedElbow = shoulder + Vector3.Transform(elbow - shoulder, upper);
        Vector3 movedPalm = movedElbow + Vector3.Transform(palm - elbow, upper);
        return (upper, FromTo(movedPalm - movedElbow, palmTarget - movedElbow));
    }

    internal static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        if (from.LengthSquared() < 1e-12f || to.LengthSquared() < 1e-12f) return Quaternion.Identity;
        Vector3 a = Vector3.Normalize(from), b = Vector3.Normalize(to);
        float dot = Vector3.Dot(a, b);
        if (dot > .999999f) return Quaternion.Identity;
        if (dot < -.999999f)
        {
            Vector3 axis = Vector3.Cross(a, Vector3.UnitX);
            if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(a, Vector3.UnitY);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), (float)Math.PI);
        }
        Vector3 cross = Vector3.Cross(a, b);
        return Quaternion.Normalize(new Quaternion(cross.X, cross.Y, cross.Z, 1f + dot));
    }
}
