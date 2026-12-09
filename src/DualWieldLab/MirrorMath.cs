using System.Numerics;

namespace DualWieldLab;

internal static class MirrorMath
{
    internal static (Vector3 Position, Quaternion Rotation) Reflect(Vector3 position, Quaternion rotation, Vector3 centre, Quaternion look)
    {
        Quaternion inverseLook = Quaternion.Inverse(look);
        Vector3 local = Vector3.Transform(position - centre, inverseLook);
        Quaternion lookRotation = inverseLook * rotation;
        return (centre + Vector3.Transform(new Vector3(-local.X, local.Y, local.Z), look),
            look * new Quaternion(lookRotation.X, -lookRotation.Y, -lookRotation.Z, lookRotation.W));
    }

    internal static (Vector3 Position, Quaternion Rotation) ApplyHipOffset(Vector3 position, Quaternion rotation,
        Vector3 offsetPosition, Quaternion offsetRotation)
        => (position + Vector3.Transform(offsetPosition, rotation), rotation * offsetRotation);

    internal static (Vector3 Position, Quaternion Rotation) RemoveRecoil(Vector3 position, Quaternion rotation,
        Vector3 pivot, Quaternion undo, Vector3 offset)
        => (pivot + Vector3.Transform(position - pivot, undo) - offset, undo * rotation);

    internal static (Vector3 Position, Quaternion Rotation) Kick(Vector3 position, Quaternion rotation, Vector3 gripPivot,
        Quaternion rootRotation, float pitchUpDegrees, float verticalMetres, float forwardMetres)
    {
        Quaternion pitch = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -pitchUpDegrees * (float)(System.Math.PI / 180.0));
        Quaternion kick = rootRotation * pitch * Quaternion.Inverse(rootRotation);
        return (gripPivot + Vector3.Transform(position - gripPivot, kick)
            + Vector3.Transform(new Vector3(0f, verticalMetres, forwardMetres), rootRotation), kick * rotation);
    }
}
