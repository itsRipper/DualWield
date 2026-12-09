using System;
using EFT;
using EFT.Animations;
using UnityEngine;
using NQuaternion = System.Numerics.Quaternion;
using NVector3 = System.Numerics.Vector3;
using static DualWieldLab.NumericsConversion;

namespace DualWieldLab;

// The right pistol moves inside EFT's own weapon-root build: ProceduralWeaponAnimation.ApplyPosition rebuilds the
// root's local position from scratch on every arms tick and a postfix adds the stance shift, so nothing has to be
// restored.
public sealed partial class RuntimePlugin
{
    private const float RestSeconds = .2f;
    private const float StanceLogDelaySeconds = .25f;
    private const float ReadinessDiagnosticSeconds = 2f;

    private float _stanceWeight;
    private bool _stanceFaulted;
    private ProceduralWeaponAnimation? _stancePwa;
    private RestSample _stanceRest;
    private NVector3 _stanceRestGrip, _stanceLeftGrip, _stanceLeftHip;
    private NVector3 _stanceRightUp, _stanceLeftUp;
    private bool _stanceRightUpKnown, _stanceLeftUpKnown;
    private OffhandVisualRig? _stanceRig;
    private StanceShape _stanceShape;
    private float _stanceMinimumGap;
    private bool _stanceGeometryKnown;
    private const float MaxPartSize = .5f;

    private int _stanceShiftFrame = -1;
    private RigidPose _stanceRecoilInNode;
    private bool _stancePartnerKnown;

    private StanceBlock _stanceBlock;
    private float _stanceRigSince;
    private bool _stanceStuckLogged, _stanceReadyLogged;
    private float _stanceFullAt, _nextStanceFireLog;
    private bool _stanceHipLogged, _stanceFullLogged, _stanceShotPending;

    private bool StanceReady => !_stanceFaulted && _stanceRest.Valid && _stanceRightUpKnown && _stanceLeftUpKnown;

    // UtilityOperation derives from Idling, so it has to be excluded explicitly.
    private bool RightOperationAllowsStance()
        => _primary?.CurrentOperation is Player.FirearmController.FireOperationBase
            || (_primary?.CurrentOperation is Player.FirearmController.Idling && !(_primary.CurrentOperation is Player.FirearmController.UtilityOperation));

    private bool StanceAllowed()
        => _inspect == InspectPhase.None && _offhandAction == null && _arcadeLowering == null && _shot?.NativeActionActive != true
            && _handPose?.OffhandSelectorActive != true && RightOperationAllowsStance();

    private void UpdateStanceWeight()
    {
        OffhandVisualRig? rig = _visualRig;
        if (!ReferenceEquals(rig, _stanceRig)) ResetStance(rig);
        ProceduralWeaponAnimation? pwa = _player?.ProceduralWeaponAnimation;
        float overlap = pwa?.TurnAway?.OverlapValue ?? 0f;
        _stanceWeight = StanceReady && pwa != null ? ArcadeFocus.StanceWeight(_arcadeActive, _arcadeFocus.Weight, overlap) : 0f;
        if (_stanceWeight > 0f && !SolveStance(pwa!)) _stanceWeight = 0f;
        _stancePwa = _stanceWeight > 0f ? pwa : null;
        if (_stanceWeight <= 0f) _stancePartnerKnown = false;
        if (_stanceWeight < 1f) _stanceFullLogged = false;
        else if (!_stanceFullLogged)
        {
            _stanceFullLogged = true;
            _stanceFullAt = Time.unscaledTime + StanceLogDelaySeconds;
        }
    }

    private bool SolveStance(ProceduralWeaponAnimation pwa)
    {
        NativeArmRetarget? arms = _handPose?.Arms;
        if (arms == null) return false;
        RigidPose c = StanceFrame(pwa, _player!);
        var right = new StanceArm(_stanceRestGrip, InFrame(c, arms.RightUpperArm.position), ArmLength(arms.RightUpperArm, arms.RightElbow, arms.RightPalm));
        var left = new StanceArm(_stanceLeftGrip, InFrame(c, arms.LeftUpperArm.position), ArmLength(arms.LeftUpperArm, arms.LeftElbow, arms.LeftPalm));
        _stanceShape = ArcadeStancePose.Solve(_stanceRest.Pose, right, left, _settings.ArcadeFocusSeparation.Value,
            _stanceGeometryKnown ? _stanceMinimumGap : 0f, _settings.ArcadeFocusForward.Value, _settings.ArcadeFocusHeight.Value);
        return true;
    }

    private void ResetStance(OffhandVisualRig? rig)
    {
        _stanceRig = rig;
        _stanceRest = default;
        _stanceRightUpKnown = _stanceLeftUpKnown = _stanceGeometryKnown = false;
        _stanceHipLogged = _stanceFullLogged = false;
        _stanceBlock = StanceBlock.None;
        _stanceRigSince = Time.unscaledTime;
        _stanceStuckLogged = _stanceReadyLogged = false;
        _stanceWeight = 0f;
        _stancePwa = null;
        _stancePartnerKnown = false;
    }

    // Postfix of ProceduralWeaponAnimation.ApplyPosition, which runs for every player. The root position is
    // rebuilt from scratch each tick, so the shift never accumulates.
    private static void AfterApplyPosition(ProceduralWeaponAnimation __instance)
    {
        RuntimePlugin? self = Instance;
        if (self == null || !ReferenceEquals(__instance, self._stancePwa)) return;
        try { self.ShiftWeaponRoot(__instance); }
        catch (Exception e)
        {
            self._stanceFaulted = true;
            self._stancePwa = null;
            self.Logger.LogError("Arcade stance disabled after a failure: " + e);
        }
    }

    private void ShiftWeaponRoot(ProceduralWeaponAnimation pwa)
    {
        Transform? root = pwa.HandsContainer?.WeaponRootAnim;
        if (root == null || root.parent == null || _player == null) return;
        Vector3 shift = _player.TargetHandsRotation * FromNumerics(_stanceShape.Shift * _stanceWeight);
        root.localPosition += root.parent.InverseTransformVector(shift);
        _stanceShiftFrame = Time.frameCount;
    }

    // Sampled at settled hip idle in a pass after EFT's root build. EFT never returns recoil to zero, so
    // the recoil is taken off the sample instead of waiting for it to vanish.
    private void SampleStanceRest(OffhandVisualRig rig)
    {
        ProceduralWeaponAnimation? pwa = _player?.ProceduralWeaponAnimation;
        Transform? rightNode = rig.RightNode, rightAnchor = rig.RightAnchor, leftNode = rig.LeftNode, leftAnchor = rig.LeftAnchor, marker = rig.RightGripMarker;
        if (pwa == null || rightNode == null || rightAnchor == null || leftNode == null || leftAnchor == null || marker == null
            || !_stanceLeftUpKnown || !PrimaryRecoilSample.IsCurrent(pwa)) return;
        // IsSprintEnabled ends on key release but the sprint pose keeps blending out; sampling then skews the rest.
        bool sprintPose = _player!.IsSprintEnabled || _handPose!.Arms.NativeLocomotionActive;
        _stanceBlock = StanceReadiness.RestBlock(rig.RightHandsIdle(), sprintPose, _transition.DrawPending, StanceAllowed());
        if (_stanceBlock != StanceBlock.None) return;
        RigidPose c = StanceFrame(pwa, _player);
        RigidPose node = WithoutRightRecoil(rightNode);
        if (!_stanceRightUpKnown)
        {
            NVector3 bore = BoreInNode(rightNode, rig.RightFireport, _player.LocalShotDirection);
            _stanceRightUp = ArcadeStancePose.SnapUp(NodeDirection(node.Rotation, c.Rotation, NVector3.UnitY), bore);
            _stanceRightUpKnown = true;
        }
        RigidPose sightInNode = AnchorInNode(rightNode, rightAnchor, rig.RightFireport, _player.LocalShotDirection, _stanceRightUp);
        RigidPose sight = c.Inverse() * node * sightInNode;
        _stanceRest.Update(sight, Time.deltaTime, RestSeconds);
        _stanceRestGrip = sightInNode.Inverse().Transform(NodeLocal(rightNode, marker.position));
        RigidPose leftSightInNode = AnchorInNode(leftNode, leftAnchor, rig.LeftFireport, _player.LocalShotDirection, _stanceLeftUp);
        _stanceLeftGrip = leftSightInNode.Inverse().Transform(NodeLocal(leftNode, rig.LeftGripPosition));
        _stanceLeftHip = InFrame(c, leftAnchor.position);
        if (!_stanceGeometryKnown) MeasureStanceGeometry(rig, WorldPose(rightNode) * sightInNode, WorldPose(leftNode) * leftSightInNode);
    }

    private void MeasureStanceGeometry(OffhandVisualRig rig, RigidPose rightSight, RigidPose leftSight)
    {
        NativeArmRetarget arms = _handPose!.Arms;
        NQuaternion rightFocus = _stanceRest.Pose.Rotation, leftFocus = ArcadeStancePose.Mirror(_stanceRest.Pose).Rotation;
        Renderer[] rightGun = rig.RightGunBase != null ? rig.RightGunBase.GetComponentsInChildren<Renderer>() : Array.Empty<Renderer>();
        float rightInward = Math.Max(GunInward(rightGun, rightSight, rightFocus, right: true), HandInward(arms, false, rightSight, rightFocus));
        float leftInward = Math.Max(GunInward(rig.LeftGunRenderers, leftSight, leftFocus, right: false), HandInward(arms, true, leftSight, leftFocus));
        _stanceMinimumGap = ArcadeStancePose.MinimumGap(rightInward, leftInward);
        _stanceGeometryKnown = true;
    }

    private static float GunInward(Renderer[] renderers, RigidPose sight, NQuaternion focus, bool right)
    {
        var corners = new NVector3[8];
        RigidPose toSight = sight.Inverse();
        float inward = 0f;
        foreach (Renderer renderer in renderers)
        {
            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
            Bounds bounds;
            if (renderer is SkinnedMeshRenderer skinned) bounds = skinned.localBounds;
            else if (renderer is MeshRenderer && renderer.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null) bounds = filter.sharedMesh.bounds;
            else continue;
            Transform t = renderer.transform;
            if (t.TransformVector(bounds.size).magnitude > MaxPartSize) continue;
            for (int i = 0; i < 8; i++)
            {
                Vector3 corner = bounds.center + Vector3.Scale(bounds.extents, new Vector3((i & 1) == 0 ? -1f : 1f, (i & 2) == 0 ? -1f : 1f, (i & 4) == 0 ? -1f : 1f));
                corners[i] = toSight.Transform(ToNumerics(t.TransformPoint(corner)));
            }
            inward = Math.Max(inward, ArcadeStancePose.Inward(corners, 8, focus, right));
        }
        return inward;
    }

    private static float HandInward(NativeArmRetarget arms, bool left, RigidPose sight, NQuaternion focus)
    {
        var joints = new NVector3[arms.HandBoneCount];
        RigidPose toSight = sight.Inverse();
        for (int i = 0; i < joints.Length; i++) joints[i] = toSight.Transform(ToNumerics(arms.HandBone(left, i).position));
        return ArcadeStancePose.Inward(joints, joints.Length, focus, right: !left) + ArcadeStancePose.HandRadius;
    }

    private RigidPose WithoutRightRecoil(Transform rightNode)
    {
        NVector3 p = ToNumerics(rightNode.position);
        NQuaternion q = ToNumerics(rightNode.rotation);
        if (_handPose!.Arms.TryPrimaryRecoilUndo(out Vector3 pivot, out Quaternion undo, out Vector3 offset))
            (p, q) = MirrorMath.RemoveRecoil(p, q, ToNumerics(pivot), ToNumerics(undo), ToNumerics(offset));
        return new RigidPose(p, q);
    }

    private void SampleLeftStanceUp(OffhandVisualRig rig)
    {
        Transform? node = rig.LeftNode;
        ProceduralWeaponAnimation? pwa = _player?.ProceduralWeaponAnimation;
        if (_stanceLeftUpKnown || node == null || pwa == null) return;
        RigidPose c = StanceFrame(pwa, _player!);
        NVector3 bore = BoreInNode(node, rig.LeftFireport, _player!.LocalShotDirection);
        _stanceLeftUp = ArcadeStancePose.SnapUp(NodeDirection(ToNumerics(node.rotation), c.Rotation, NVector3.UnitY), bore);
        _stanceLeftUpKnown = true;
    }

    // Computed in every AlignModel pass: EFT moves and scales the hands hierarchy between passes, so a pose
    // kept from an earlier pass would leave the left behind. The right recoil is kept in the right node's
    // frame because it changes only with a root build.
    private bool TryPartnerPlacement(OffhandVisualRig rig, out Vector3 position, out Quaternion rotation)
    {
        position = default; rotation = Quaternion.identity;
        ProceduralWeaponAnimation? pwa = _player?.ProceduralWeaponAnimation;
        Transform? rightNode = rig.RightNode, rightAnchor = rig.RightAnchor, leftNode = rig.LeftNode, leftAnchor = rig.LeftAnchor;
        if (pwa == null || rightNode == null || rightAnchor == null || leftNode == null || leftAnchor == null) return false;
        RigidPose rendered = WorldPose(rightNode);
        if (_stanceShiftFrame == Time.frameCount)
        {
            _stanceRecoilInNode = rendered.Inverse() * WithoutRightRecoil(rightNode);
            _stancePartnerKnown = true;
        }
        if (!_stancePartnerKnown) return false;
        Vector3 shotDirection = _player!.LocalShotDirection;
        RigidPose c = StanceFrame(pwa, _player);
        RigidPose rightSight = c.Inverse() * rendered * _stanceRecoilInNode * AnchorInNode(rightNode, rightAnchor, rig.RightFireport, shotDirection, _stanceRightUp);
        RigidPose leftSight = ArcadeStancePose.PartnerSight(rightSight, _stanceShape);
        RigidPose left = c * leftSight * AnchorInNode(leftNode, leftAnchor, rig.LeftFireport, shotDirection, _stanceLeftUp).Inverse();
        position = FromNumerics(left.Position);
        rotation = FromNumerics(left.Rotation);
        return true;
    }

    // The left recoil (OffhandRecoil) as the mirror image of the motion EFT would give the right root, put on
    // the left sight. It must not use the left prefab's Weapon_root axes: its y is the bore and the fire clip
    // moves it against the gun. Identity in Classic, before the pistols are measured and at rest.
    private RigidPose LeftRecoilInNode(OffhandVisualRig rig)
    {
        ProceduralWeaponAnimation? pwa = _player?.ProceduralWeaponAnimation;
        Transform? root = pwa?.HandsContainer?.WeaponRootAnim;
        Transform? rightNode = rig.RightNode, rightAnchor = rig.RightAnchor, leftNode = rig.LeftNode, leftAnchor = rig.LeftAnchor;
        if (!_arcadeActive || !StanceReady || _offhandRecoil == null || _offhandRecoil.Quiet || pwa == null || root == null || root.parent == null
            || rightNode == null || rightAnchor == null || leftNode == null || leftAnchor == null) return RigidPose.Identity;
        _offhandRecoil.Sample(pwa, out Vector3 angles, out Vector3 position);
        Vector3 shot = _player!.LocalShotDirection;
        RigidPose rendered = WorldPose(rightNode);
        RigidPose node = _stancePartnerKnown ? rendered * _stanceRecoilInNode : rendered;
        RigidPose rightRoot = node * (rendered.Inverse() * WorldPose(root));
        Quaternion rotation = Quaternion.Euler(FromNumerics(rightRoot.Rotation) * angles);
        RigidPose motion = ArcadeStancePose.RootRecoil(rightRoot, ToNumerics(pwa.HandsContainer.RecoilPivot), ToNumerics(rotation),
            ToNumerics(root.parent.TransformVector(position)));
        RigidPose rightSight = node * AnchorInNode(rightNode, rightAnchor, rig.RightFireport, shot, _stanceRightUp);
        RigidPose inSight = ArcadeStancePose.MirroredRecoilInSight(rightSight, motion);
        RigidPose leftSightInNode = AnchorInNode(leftNode, leftAnchor, rig.LeftFireport, shot, _stanceLeftUp);
        return leftSightInNode * inSight * leftSightInNode.Inverse();
    }

    private static NVector3 MirroredRight(Vector3 world, in RecoilUndo recoil, Vector3 centre, Quaternion look)
    {
        NVector3 point = ToNumerics(world);
        if (recoil.Active) point = MirrorMath.RemoveRecoil(point, NQuaternion.Identity, ToNumerics(recoil.Pivot), ToNumerics(recoil.Rotation), ToNumerics(recoil.Offset)).Position;
        return MirrorMath.Reflect(point, NQuaternion.Identity, ToNumerics(centre), ToNumerics(look)).Position;
    }

    private static bool IsIdentity(in RigidPose pose) => pose.Position == NVector3.Zero && pose.Rotation == NQuaternion.Identity;

    // C: the camera position oriented by the hands' look direction. The stance is mirrored about C's centre
    // plane, so it is symmetric on screen only if that plane runs through the camera; EFT's CameraOffset rest
    // point sits beside it. The camera is read at the "Cam" bone (Player.CameraPosition) because the camera
    // transform still holds the previous frame during the player's passes, which shook the mirror plane.
    private static RigidPose StanceFrame(ProceduralWeaponAnimation pwa, Player player)
    {
        PlayerSpring hands = pwa.HandsContainer;
        Transform? eye = player.CameraPosition;
        Vector3 origin = eye != null ? eye.position : hands.WeaponRoot.parent.TransformPoint(hands.CameraOffset);
        return new RigidPose(ToNumerics(origin), ToNumerics(player.TargetHandsRotation));
    }

    private static RigidPose WorldPose(Transform t) => new RigidPose(ToNumerics(t.position), ToNumerics(t.rotation));

    private static NVector3 InFrame(RigidPose c, Vector3 world) => c.Inverse().Transform(ToNumerics(world));

    private static NVector3 NodeLocal(Transform node, Vector3 world)
        => ToNumerics(Quaternion.Inverse(node.rotation) * (world - node.position));

    private static NVector3 NodeDirection(NQuaternion nodeRotation, NQuaternion frame, NVector3 axis)
        => NVector3.Transform(NVector3.Transform(axis, frame), NQuaternion.Inverse(nodeRotation));

    private static NVector3 BoreInNode(Transform node, Transform fireport, Vector3 localShotDirection)
        => ToNumerics(Quaternion.Inverse(node.rotation) * fireport.TransformDirection(localShotDirection));

    private static RigidPose AnchorInNode(Transform node, Transform anchor, Transform fireport, Vector3 localShotDirection, NVector3 upInNode)
        => ArcadeStancePose.AnchorFrame(NodeLocal(node, anchor.position), BoreInNode(node, fireport, localShotDirection), upInNode);

    private static float ArmLength(Transform upper, Transform elbow, Transform palm)
        => Vector3.Distance(upper.position, elbow.position) + Vector3.Distance(elbow.position, palm.position);

    private void LogStanceWhenDue()
    {
        OffhandVisualRig? rig = _visualRig;
        if (rig == null || !_arcadeActive) return;
        LogReadinessWhenDue();
        if (!StanceReady) return;
        if (!_stanceHipLogged && _stanceWeight <= 0f)
        {
            _stanceHipLogged = true;
            LogDiagnostic("DW_ARCADE_POSE step=hip" + StanceSummary(rig, hip: true));
        }
        else if (_stanceFullLogged && _stanceFullAt > 0f && Time.unscaledTime >= _stanceFullAt && _stanceWeight >= 1f)
        {
            _stanceFullAt = 0f;
            LogDiagnostic("DW_ARCADE_POSE step=full" + StanceSummary(rig, hip: false));
        }
        else if (_stanceShotPending && _stanceWeight >= 1f && Time.unscaledTime >= _nextStanceFireLog)
        {
            _nextStanceFireLog = Time.unscaledTime + 1f;
            LogDiagnostic("DW_ARCADE_POSE step=fire" + StanceSummary(rig, hip: false));
        }
        _stanceShotPending = false;
    }

    private void LogReadinessWhenDue()
    {
        bool ready = StanceReady;
        if (ready)
        {
            if (_stanceReadyLogged) return;
            _stanceReadyLogged = true;
        }
        else
        {
            if (_stanceStuckLogged || Time.unscaledTime < _stanceRigSince + ReadinessDiagnosticSeconds) return;
            _stanceStuckLogged = true;
        }
        LogDiagnostic("DW_ARCADE_READY state=" + (ready ? "ready" : "stuck")
            + " rest_valid=" + _stanceRest.Valid + " right_up=" + _stanceRightUpKnown + " left_up=" + _stanceLeftUpKnown
            + " faulted=" + _stanceFaulted + " block=" + _stanceBlock);
    }

    private string StanceSummary(OffhandVisualRig rig, bool hip)
    {
        ProceduralWeaponAnimation? pwa = _player?.ProceduralWeaponAnimation;
        Transform? rightAnchor = rig.RightAnchor, leftAnchor = rig.LeftAnchor;
        if (pwa == null || rightAnchor == null || leftAnchor == null) return " unavailable=True";
        RigidPose c = StanceFrame(pwa, _player!);
        NVector3 right = InFrame(c, rightAnchor.position), left = InFrame(c, leftAnchor.position);
        var text = new System.Text.StringBuilder();
        text.Append(" weight=").Append(_stanceWeight.ToString("0.000"))
            .Append(" right_sight_c=").Append(Format(right)).Append(" left_sight_c=").Append(Format(left));
        if (hip) return text.ToString();
        return text.Append(" right_moved_mm=").Append((NVector3.Distance(right, _stanceRest.Pose.Position) * 1000f).ToString("F1"))
            .Append(" left_moved_mm=").Append((NVector3.Distance(left, _stanceLeftHip) * 1000f).ToString("F1"))
            .Append(" target_err_right_mm=").Append((NVector3.Distance(right, _stanceShape.RightSight.Position) * 1000f).ToString("F1"))
            .Append(" target_err_left_mm=").Append((NVector3.Distance(left, _stanceShape.LeftSight.Position) * 1000f).ToString("F1"))
            .Append(" dy_c=").Append((left.Y - right.Y).ToString("F4")).Append(" dz_c=").Append((left.Z - right.Z).ToString("F4"))
            .Append(" separation=").Append((right.X - left.X).ToString("F3")).Append(" reach_clamp_m=").Append(_stanceShape.ReachClamp.ToString("F3"))
            .ToString();
    }

    private static string Format(NVector3 v) => v.X.ToString("F3") + "/" + v.Y.ToString("F3") + "/" + v.Z.ToString("F3");
}
