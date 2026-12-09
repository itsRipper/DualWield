using System;
using System.Numerics;

namespace DualWieldLab;

// Unity composition order: a * b applies b first, then a.
internal readonly struct RigidPose
{
    internal static readonly RigidPose Identity = new RigidPose(Vector3.Zero, Quaternion.Identity);

    internal readonly Vector3 Position;
    internal readonly Quaternion Rotation;

    internal RigidPose(Vector3 position, Quaternion rotation) { Position = position; Rotation = rotation; }

    internal RigidPose Inverse()
    {
        Quaternion inverse = Quaternion.Inverse(Rotation);
        return new RigidPose(Vector3.Transform(-Position, inverse), inverse);
    }

    internal Vector3 Transform(Vector3 point) => Position + Vector3.Transform(point, Rotation);

    public static RigidPose operator *(RigidPose parent, RigidPose child)
        => new RigidPose(parent.Transform(child.Position), Quaternion.Normalize(parent.Rotation * child.Rotation));
}

internal struct RestSample
{
    internal bool Valid;
    internal RigidPose Pose;

    internal void Update(RigidPose sample, float dt, float seconds)
    {
        if (!Valid) { Pose = sample; Valid = true; return; }
        float k = !(dt > 0f) ? 0f : 1f - (float)Math.Exp(-dt / seconds);
        Pose = new RigidPose(Vector3.Lerp(Pose.Position, sample.Position, k),
            Quaternion.Normalize(Quaternion.Slerp(Pose.Rotation, sample.Rotation, k)));
    }
}

// The focus stance at full weight, in the stance frame C (origin at the rendering camera, rotation of the hands' look
// direction; +x right, +y up, +z forward). Sight frames: +z along the bore, +y up.
internal readonly struct StanceShape
{
    internal readonly Vector3 Shift;
    internal readonly RigidPose RightSight, LeftSight;
    internal readonly float ReachClamp;

    internal StanceShape(Vector3 shift, RigidPose rightSight, RigidPose leftSight, float reachClamp)
    { Shift = shift; RightSight = rightSight; LeftSight = leftSight; ReachClamp = reachClamp; }
}

internal readonly struct StanceArm
{
    internal readonly Vector3 GripInSight, Shoulder;
    internal readonly float Length;

    internal StanceArm(Vector3 gripInSight, Vector3 shoulder, float length) { GripInSight = gripInSight; Shoulder = shoulder; Length = length; }
}

internal static class ArcadeStancePose
{
    // More forward stretches EFT's right arm until the sleeve swings up in front of the camera.
    internal const float AimLift = .025f, AimPush = .05f;
    internal const float ReachFactor = .97f;

    internal static float ClampSeparation(float value)
        => float.IsNaN(value) ? ArcadeFocus.DefaultSeparation : Math.Max(ArcadeFocus.MinSeparation, Math.Min(ArcadeFocus.MaxSeparation, value));

    internal static float ClampOffset(float value, float limit)
        => float.IsNaN(value) ? 0f : Math.Max(-limit, Math.Min(limit, value));

    internal static Quaternion LookRotation(Vector3 forward, Vector3 up)
    {
        Vector3 f = Vector3.Normalize(forward);
        Vector3 r = Vector3.Cross(up, f);
        r = r.LengthSquared() < 1e-12f ? Vector3.Cross(Vector3.UnitZ, f) : Vector3.Normalize(r);
        Vector3 u = Vector3.Cross(f, r);
        var m = new Matrix4x4(r.X, r.Y, r.Z, 0f, u.X, u.Y, u.Z, 0f, f.X, f.Y, f.Z, 0f, 0f, 0f, 0f, 1f);
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }

    private static readonly Vector3[] CardinalAxes =
        { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };

    internal static Vector3 SnapUp(Vector3 upInNode, Vector3 boreInNode)
    {
        Vector3 best = Vector3.UnitY;
        float bestDot = float.NegativeInfinity;
        foreach (Vector3 axis in CardinalAxes)
        {
            if (Math.Abs(Vector3.Dot(axis, boreInNode)) > .5f) continue;
            float dot = Vector3.Dot(axis, upInNode);
            if (dot > bestDot) { bestDot = dot; best = axis; }
        }
        return best;
    }

    internal static RigidPose AnchorFrame(Vector3 sightInNode, Vector3 boreInNode, Vector3 upInNode)
    {
        Vector3 up = Vector3.Normalize(upInNode - Vector3.Dot(upInNode, boreInNode) * boreInNode);
        return new RigidPose(sightInNode, LookRotation(boreInNode, up));
    }

    internal const float HandRadius = .0125f, Clearance = .01f;

    internal static float Inward(Vector3[] points, int count, Quaternion focusRotation, bool right)
    {
        float inward = 0f;
        for (int i = 0; i < count; i++)
        {
            float x = Vector3.Transform(points[i], focusRotation).X;
            inward = Math.Max(inward, right ? -x : x);
        }
        return inward;
    }

    internal static float MinimumGap(float rightInward, float leftInward) => rightInward + leftInward + Clearance;

    // The push forward is reduced until both grips are within reach, because the left grip IK would otherwise pull that
    // pistol back alone (OffhandHandPose.ApplyGripTarget).
    internal static StanceShape Solve(RigidPose hipSight, in StanceArm right, in StanceArm left, float separation, float minimumGap, float forward, float height)
    {
        float half = Math.Max(ClampSeparation(separation), minimumGap > 0f ? minimumGap : 0f) * .5f;
        var shift = new Vector3(Math.Min(0f, half - hipSight.Position.X),
            AimLift + ClampOffset(height, ArcadeFocus.MaxHeight), AimPush + ClampOffset(forward, ArcadeFocus.MaxForward));
        var sight = new RigidPose(hipSight.Position + shift, hipSight.Rotation);
        float pull = Math.Max(PullBack(sight, right), PullBack(Mirror(sight), left));
        shift.Z -= pull;
        sight = new RigidPose(hipSight.Position + shift, hipSight.Rotation);
        return new StanceShape(shift, sight, Mirror(sight), pull);
    }

    private static float PullBack(RigidPose sight, in StanceArm arm) => PullBack(sight.Transform(arm.GripInSight) - arm.Shoulder, arm.Length);

    internal static RigidPose Mirror(RigidPose pose)
        => new RigidPose(new Vector3(-pose.Position.X, pose.Position.Y, pose.Position.Z),
            new Quaternion(pose.Rotation.X, -pose.Rotation.Y, -pose.Rotation.Z, pose.Rotation.W));

    // Right recoil moves only the right; the left takes the same translation (sway, breath and walk carry both) and the
    // mirrored rotation.
    internal static RigidPose PartnerSight(RigidPose rightSightNoRecoil, in StanceShape shape)
        => new RigidPose(shape.LeftSight.Position + (rightSightNoRecoil.Position - shape.RightSight.Position), Mirror(rightSightNoRecoil).Rotation);

    // EFT's first-person recoil of a weapon root (ProceduralWeaponAnimation.ApplyPosition, ApplyComplexRotation):
    // offset first, then rotated about the recoil pivot, which rides on the offset root.
    internal static RigidPose RootRecoil(RigidPose root, Vector3 pivotInRoot, Quaternion rotation, Vector3 offset)
    {
        Vector3 pivot = root.Position + offset + Vector3.Transform(pivotInRoot, root.Rotation);
        return new RigidPose(pivot + Vector3.Transform(offset - pivot, rotation), rotation);
    }

    internal static RigidPose MirroredRecoilInSight(RigidPose rightSight, RigidPose rightRootRecoil)
        => Mirror(rightSight.Inverse() * rightRootRecoil * rightSight);

    private static float PullBack(Vector3 shoulderToGrip, float armLength)
    {
        float limit = armLength * ReachFactor;
        if (!(limit > 0f) || shoulderToGrip.Length() <= limit) return 0f;
        float lateral = shoulderToGrip.X * shoulderToGrip.X + shoulderToGrip.Y * shoulderToGrip.Y;
        float reachable = limit * limit - lateral;
        return Math.Max(0f, shoulderToGrip.Z - (reachable > 0f ? (float)Math.Sqrt(reachable) : 0f));
    }
}
