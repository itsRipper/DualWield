namespace DualWieldLab;

internal static class NumericsConversion
{
    internal static System.Numerics.Vector3 ToNumerics(UnityEngine.Vector3 v) => new System.Numerics.Vector3(v.x, v.y, v.z);
    internal static System.Numerics.Quaternion ToNumerics(UnityEngine.Quaternion q) => new System.Numerics.Quaternion(q.x, q.y, q.z, q.w);
    internal static UnityEngine.Vector3 FromNumerics(System.Numerics.Vector3 v) => new UnityEngine.Vector3(v.X, v.Y, v.Z);
    internal static UnityEngine.Quaternion FromNumerics(System.Numerics.Quaternion q) => new UnityEngine.Quaternion(q.X, q.Y, q.Z, q.W);
}
