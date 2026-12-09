using System.Numerics;

namespace DualWieldLab;

internal struct ArcadeSelectorHold
{
    private RigidPose _gunInView, _handInGun;
    private Vector3 _elbowInGun;
    private bool _carried, _known;
    private int _frame;

    internal bool Holds(int frame) => _known && _frame >= frame - 1;

    internal void Record(int frame, RigidPose view, RigidPose gun, RigidPose hand, Vector3 elbow, bool carried)
    {
        _gunInView = view.Inverse() * gun;
        RigidPose gunInverse = gun.Inverse();
        _handInGun = gunInverse * hand;
        _elbowInGun = gunInverse.Transform(elbow);
        _carried = carried;
        _known = true;
        _frame = frame;
    }

    internal void Forget() => _known = false;

    internal bool Place(int frame, RigidPose view, out RigidPose gun, out RigidPose hand, out Vector3 elbow)
    {
        _frame = frame;
        gun = view * _gunInView;
        hand = gun * _handInGun;
        elbow = gun.Transform(_elbowInGun);
        return _carried;
    }
}
