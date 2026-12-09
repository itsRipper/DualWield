using System;
using System.Text;
using EFT;
using EFT.CameraControl;
using UnityEngine;
using UnityEngine.Rendering;
using NQuaternion = System.Numerics.Quaternion;
using NVector3 = System.Numerics.Vector3;
using static DualWieldLab.NumericsConversion;

namespace DualWieldLab;

// The assembled left-pistol presentation. Never binds the player's animator, changes camera masks or
// creates another weapon or controller.
internal sealed class OffhandVisualRig
{
    private readonly Transform _model;
    // Classic hangs the model under the primary controller, Arcade under the primary weapon instance
    // (FollowFovCompensation).
    private readonly Transform _parent, _compensatedParent;
    private readonly Vector3 _modelScale;
    private bool _followFovCompensation;
    private readonly Transform _root;
    private readonly Transform _primaryRoot;
    private readonly Transform _fireport;
    internal Transform Fireport => _fireport;
    private readonly Transform _primaryFireport;
    private Renderer[] _renderers;
    private int[] _layers;
    private bool[] _forcedOff;
    private ShadowCastingMode[] _shadows;
    private SkinnedMeshRenderer[] _skins;
    private bool[] _offscreen;
    private readonly Camera? _camera;
    private readonly int _nativeLayer;
    private bool _restored;
    private Vector3 _leftGripPositionLocal;
    private Quaternion _leftGripRotationLocal;
    private readonly Vector3 _readyGripPosition;
    private readonly Quaternion _readyGripRotation;
    private readonly Transform _nativeGripDonor;
    private readonly Transform? _animatedWeapon;
    private bool _liveGripAligned;
    private bool _presentationVisible = true;
    internal NativeClipRetarget? NativeClip { get; }
    private Vector3 _gripCorrectionPosition;
    private Quaternion _gripCorrectionRotation = Quaternion.identity;
    // The left side is sampled once from the offhand prefab's idle; the right marker only at native idle,
    // because EFT animates the IK markers in every action clip.
    private Matrix4x4 _leftMarkerIdle, _leftPalmIdle;
    private Transform? _rightMarker, _rightGun;
    private readonly Transform? _rightVisibleGun;
    private readonly Player.FirearmController _primary;
    private bool _gripCorrectionSettled;
    private static readonly System.Collections.Generic.Dictionary<string, Matrix4x4> IdleRightMarkers = new();
    private Vector3 _appliedCorrectionPosition;
    private Quaternion _appliedCorrectionRotation = Quaternion.identity;
    private bool _correctionApplied;
    private static readonly System.Collections.Generic.Dictionary<string, (Vector3 Position, Quaternion Rotation)> MirrorOffsets = new();
    private readonly string _pairKey;
    internal bool MirrorAboutCamera { get; set; }
    private string MirrorKey => MirrorAboutCamera ? _pairKey + "|camera" : _pairKey;
    private readonly string _rightKey;
    internal bool GripCorrectionSettled => _gripCorrectionSettled;
    internal string GripCorrectionSummary { get; private set; } = "";

    internal string DiagnosticSummary { get; }

    private OffhandVisualRig(GameObject model, WeaponPrefab prefab, Player.FirearmController primary, string rightKey, string pairKey)
    {
        _model = model.transform;
        _primary = primary;
        _pairKey = pairKey;
        _rightKey = rightKey;
        _parent = primary.ControllerGameObject.transform;
        _compensatedParent = primary.HandsHierarchy.Self;
        _modelScale = _model.localScale;
        _root = prefab.Hierarchy.GetTransform(ECharacterWeaponBones.Weapon_root);
        _primaryRoot = primary.HandsHierarchy.GetTransform(ECharacterWeaponBones.Weapon_root);
        _primaryFireport = primary.CurrentFireport.Original;
        if (_root == null || _primaryRoot == null || _primaryFireport == null || _compensatedParent == null)
            throw new InvalidOperationException("Native offhand/primary presentation transforms are missing.");
        _fireport = PrefabProbe.NativeFireport(prefab)
            ?? throw new InvalidOperationException("The assembled offhand has no native fireport.");
        _animatedWeapon = VisibleWeaponNode(_fireport, _root);
        _rightVisibleGun = VisibleWeaponNode(_primaryFireport, _primaryRoot);
        _leftAnchor = FindStanceAnchor(_root, _fireport);
        _rightAnchor = FindStanceAnchor(_primaryRoot, _primaryFireport);
        _camera = CameraManager.Instance?.Camera;

        _nativeLayer = -1;
        if (primary.GunBaseTransform == null)
            throw new InvalidOperationException("The primary has no native gun transform for first-person geometry.");
        foreach (Renderer renderer in primary.GunBaseTransform.GetComponentsInChildren<Renderer>(true))
            if (IsGeometry(renderer) && renderer.enabled && renderer.gameObject.activeInHierarchy)
            { _nativeLayer = renderer.gameObject.layer; break; }
        if (_nativeLayer < 0)
            throw new InvalidOperationException("The primary has no active native geometry renderer to establish its first-person layer.");

        _renderers = Array.FindAll(model.GetComponentsInChildren<Renderer>(true), IsGeometry);
        _layers = new int[_renderers.Length];
        _forcedOff = new bool[_renderers.Length];
        _shadows = new ShadowCastingMode[_renderers.Length];
        for (int i = 0; i < _renderers.Length; i++)
        {
            Renderer renderer = _renderers[i];
            _layers[i] = renderer.gameObject.layer;
            _forcedOff[i] = renderer.forceRenderingOff;
            _shadows[i] = renderer.shadowCastingMode;
        }
        _skins = model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        _offscreen = new bool[_skins.Length];
        for (int i = 0; i < _skins.Length; i++) _offscreen[i] = _skins[i].updateWhenOffscreen;

        // ResetStatesToDefault leaves the animator in SPAWN, so idle is sampled directly: running SpawnOperation
        // could transact chamber ammunition.
        var firearms = prefab.FirearmsAnimator;
        var animator = firearms.Animator;
        animator.enabled = true;
        prefab.ResetStatesToDefault();
        // SpawnOperation.Start would set Active=true; without it the sampled IDLE frame would follow the native hide
        // transition.
        firearms.SetActiveParam(true, resetLeftHand: false);
        firearms.SetFastHide(false);
        animator.Play(firearms.FullIdleStateName, FirearmsAnimator.HANDS_LAYER_INDEX, 0f);
        animator.Update(0f);
        if (!firearms.IsIdling())
            throw new InvalidOperationException("The native offhand animator did not accept its shared hands idle state.");
        try { NativeClip = NativeClipRetarget.Create(prefab); }
        catch (InvalidOperationException) { NativeClip = null; }
        animator.enabled = false;

        Transform donorPalm = prefab.Hierarchy.GetTransform(ECharacterWeaponBones.HumanRPalm);
        if (donorPalm == null)
            throw new InvalidOperationException("The assembled pistol has no native right-palm grip reference.");
        _nativeGripDonor = donorPalm;
        Vector3 rightGrip = _root.InverseTransformPoint(donorPalm.position);
        Quaternion rightGripRotation = Quaternion.Inverse(_root.rotation) * donorPalm.rotation;
        _leftGripPositionLocal = new Vector3(-rightGrip.x, rightGrip.y, rightGrip.z);
        _leftGripRotationLocal = new Quaternion(rightGripRotation.x, -rightGripRotation.y,
            -rightGripRotation.z, rightGripRotation.w) * new Quaternion(0f, 1f, 0f, 0f);
        _readyGripPosition = _leftGripPositionLocal;
        _readyGripRotation = _leftGripRotationLocal;
        MeasureGripCorrection(prefab, primary, rightGrip, rightGripRotation);
        Attach();
        ApplyPresentationFlags();
        DiagnosticSummary = "Native idle sampled; owned animator advances explicitly without gameplay events; geometry=" + _renderers.Length
            + "; native_primary_layer=" + _nativeLayer
            + "; independent secondary prefab under the live primary hands object. No player animator rebind.";
    }

    internal static OffhandVisualRig Create(GameObject model, WeaponPrefab prefab, Player.FirearmController primary, string rightKey, string pairKey)
    {
        if (model == null || prefab == null || primary == null)
            throw new ArgumentNullException("An offhand visual dependency is missing.");
        return new OffhandVisualRig(model, prefab, primary, rightKey, pairKey);
    }

    private static bool IsGeometry(Renderer renderer) => renderer is MeshRenderer || renderer is SkinnedMeshRenderer;

    internal void Adopt(GameObject attached)
    {
        if (_restored || attached == null) return;
        Renderer[] renderers = Array.FindAll(attached.GetComponentsInChildren<Renderer>(true), IsGeometry);
        int first = _renderers.Length;
        Array.Resize(ref _renderers, first + renderers.Length);
        Array.Resize(ref _layers, _renderers.Length);
        Array.Resize(ref _forcedOff, _renderers.Length);
        Array.Resize(ref _shadows, _renderers.Length);
        for (int i = 0; i < renderers.Length; i++)
        {
            _renderers[first + i] = renderers[i];
            _layers[first + i] = renderers[i].gameObject.layer;
            _forcedOff[first + i] = renderers[i].forceRenderingOff;
            _shadows[first + i] = renderers[i].shadowCastingMode;
        }
        SkinnedMeshRenderer[] skins = attached.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        int firstSkin = _skins.Length;
        Array.Resize(ref _skins, firstSkin + skins.Length);
        Array.Resize(ref _offscreen, _skins.Length);
        for (int i = 0; i < skins.Length; i++)
        {
            _skins[firstSkin + i] = skins[i];
            _offscreen[firstSkin + i] = skins[i].updateWhenOffscreen;
        }
        ApplyPresentationFlags();
    }

    private void ApplyPresentationFlags()
    {
        if (!_model.gameObject.activeSelf) _model.gameObject.SetActive(true);
        for (int i = 0; i < _renderers.Length; i++)
        {
            Renderer renderer = _renderers[i];
            if (renderer == null) continue;
            renderer.gameObject.layer = _nativeLayer;
            renderer.forceRenderingOff = !_presentationVisible;
            if (renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly)
                renderer.shadowCastingMode = ShadowCastingMode.On;
        }
        for (int i = 0; i < _skins.Length; i++)
            if (_skins[i] != null) _skins[i].updateWhenOffscreen = true;
        // Preserve native enabled states of LODs, alternative magazines and attachments; enabling every child
        // duplicates them.
    }

    internal Vector3 LeftGripPosition => _root.TransformPoint(_leftGripPositionLocal);
    internal Quaternion LeftGripRotation => _root.rotation * _leftGripRotationLocal;
    internal bool HasVisibleGeometry
    {
        get
        {
            if (!_presentationVisible || _model == null || !_model.gameObject.activeInHierarchy) return false;
            for (int i = 0; i < _renderers.Length; i++)
            {
                Renderer renderer = _renderers[i];
                if (renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy
                    && !renderer.forceRenderingOff && (_camera == null || (_camera.cullingMask & (1 << renderer.gameObject.layer)) != 0))
                    return true;
            }
            return false;
        }
    }

    internal void UseNativeActionGrip()
    {
        Vector3 position = _root.InverseTransformPoint(_nativeGripDonor.position);
        Quaternion rotation = Quaternion.Inverse(_root.rotation) * _nativeGripDonor.rotation;
        _leftGripPositionLocal = new Vector3(-position.x, position.y, position.z);
        _leftGripRotationLocal = new Quaternion(rotation.x, -rotation.y, -rotation.z, rotation.w)
            * new Quaternion(0f, 1f, 0f, 0f);
    }

    internal void RestoreReadyGrip()
    {
        _leftGripPositionLocal = _readyGripPosition;
        _leftGripRotationLocal = _readyGripRotation;
    }

    internal void SetPresentationVisible(bool visible)
    {
        if (_restored) return;
        _presentationVisible = visible;
        for (int i = 0; i < _renderers.Length; i++)
            if (_renderers[i] != null) _renderers[i].forceRenderingOff = !visible;
    }

    internal void Align(Vector3 stance, float spacingScale)
    {
        EnsurePresentation();
        if (_liveGripAligned) return;
        Quaternion desired = _primaryRoot.rotation;
        _model.rotation = desired * Quaternion.Inverse(_root.rotation) * _model.rotation;
        stance.x *= spacingScale;
        _model.position += _primaryRoot.TransformPoint(stance) - _root.position;
    }

    internal void AlignToPalm(Vector3 palmPosition, Quaternion palmRotation, PistolPoseSample pose)
    {
        EnsurePresentation();
        Quaternion nativeRoot = palmRotation * Quaternion.Inverse(_leftGripRotationLocal);
        Quaternion desired = nativeRoot * Quaternion.Euler(-pose.PitchUpDegrees, 0f, 0f);
        _model.rotation = desired * Quaternion.Inverse(_root.rotation) * _model.rotation;
        Vector3 target = palmPosition + nativeRoot * new Vector3(0f, pose.VerticalMetres, pose.ForwardMetres);
        _model.position += target - LeftGripPosition;
        if (!_gripCorrectionSettled && RightHandsIdle()) MeasureRightGrip(settle: true);
        if (!_correctionApplied)
        {
            _appliedCorrectionPosition = _gripCorrectionPosition;
            _appliedCorrectionRotation = _gripCorrectionRotation;
            _correctionApplied = true;
        }
        else
        {
            float ease = 1f - Mathf.Exp(-12f * Mathf.Max(0f, Time.deltaTime));
            _appliedCorrectionPosition = Vector3.Lerp(_appliedCorrectionPosition, _gripCorrectionPosition, ease);
            _appliedCorrectionRotation = Quaternion.Slerp(_appliedCorrectionRotation, _gripCorrectionRotation, ease);
        }
        Quaternion rootRotation = _root.rotation;
        Vector3 rootPosition = _root.position + rootRotation * _appliedCorrectionPosition;
        Quaternion corrected = rootRotation * _appliedCorrectionRotation;
        _model.rotation = corrected * Quaternion.Inverse(rootRotation) * _model.rotation;
        _model.position += rootPosition - _root.position;
        _liveGripAligned = true;
    }

    private static Transform? VisibleWeaponNode(Transform fireport, Transform root)
    {
        for (Transform? node = fireport; node != null && node != root; node = node.parent)
            if (node.name == "weapon") return node;
        return null;
    }

    // EFT's draw/holster clips rotate the gun relative to the hand (the IK marker is animated), so the left gun follows
    // the mirror of the rendered right gun about NativeArmRetarget.MirrorCentre plus the hip offset recorded at paired
    // idle.
    internal void AlignToMirroredGun(Vector3 centre, Quaternion look, float weight, PistolPoseSample pose, in RecoilUndo recoil, in RigidPose kick)
    {
        if (weight <= 0f || _animatedWeapon == null || !MirroredRightGun(centre, look, recoil, out Vector3 position, out Quaternion rotation)) return;
        if (MirrorOffsets.TryGetValue(MirrorKey, out var offset))
        {
            var placed = MirrorMath.ApplyHipOffset(ToNumerics(position), ToNumerics(rotation), ToNumerics(offset.Position), ToNumerics(offset.Rotation));
            position = FromNumerics(placed.Position);
            rotation = FromNumerics(placed.Rotation);
        }
        RigidPose kicked = new RigidPose(ToNumerics(position), ToNumerics(rotation)) * kick;
        PlaceGun(FromNumerics(kicked.Position), FromNumerics(kicked.Rotation), weight, pose);
    }

    internal void ApplyNodeKick(in RigidPose kick)
    {
        if (_animatedWeapon == null) return;
        RigidPose kicked = new RigidPose(ToNumerics(_animatedWeapon.position), ToNumerics(_animatedWeapon.rotation)) * kick;
        PlaceGun(FromNumerics(kicked.Position), FromNumerics(kicked.Rotation), 1f, default);
    }

    internal void AlignToPartner(Vector3 position, Quaternion rotation, float weight, PistolPoseSample pose)
    {
        if (weight <= 0f || _animatedWeapon == null) return;
        PlaceGun(position, rotation, weight, pose);
    }

    private void PlaceGun(Vector3 position, Quaternion rotation, float weight, PistolPoseSample pose)
    {
        if (pose.PitchUpDegrees != 0f || pose.VerticalMetres != 0f || pose.ForwardMetres != 0f) ApplyLeftKick(ref position, ref rotation, pose);
        if (weight < 1f)
        {
            position = Vector3.Lerp(_animatedWeapon!.position, position, weight);
            rotation = Quaternion.Slerp(_animatedWeapon.rotation, rotation, weight);
        }
        _model.rotation = rotation * Quaternion.Inverse(_animatedWeapon!.rotation) * _model.rotation;
        _model.position += position - _animatedWeapon.position;
    }

    private void ApplyLeftKick(ref Vector3 position, ref Quaternion rotation, PistolPoseSample pose)
    {
        Quaternion toTarget = rotation * Quaternion.Inverse(_animatedWeapon!.rotation);
        Vector3 grip = position + toTarget * (LeftGripPosition - _animatedWeapon.position);
        var kicked = MirrorMath.Kick(ToNumerics(position), ToNumerics(rotation), ToNumerics(grip), ToNumerics(toTarget * _root.rotation),
            pose.PitchUpDegrees, pose.VerticalMetres, pose.ForwardMetres);
        position = FromNumerics(kicked.Position);
        rotation = FromNumerics(kicked.Rotation);
    }

    // The ready pose relative to the mirrored right gun, taken from the last pass of a frame (what renders) and
    // stored only after StableFrames agreeing frames, so a transient frame never becomes the offset.
    internal void RecordMirrorOffset(Vector3 centre, Quaternion look, in RecoilUndo recoil)
    {
        if (_animatedWeapon == null || !RightHandsIdle() || !MirroredRightGun(centre, look, recoil, out Vector3 position, out Quaternion rotation)) return;
        Quaternion inverse = Quaternion.Inverse(rotation);
        var sample = (inverse * (_animatedWeapon.position - position), inverse * _animatedWeapon.rotation);
        int frame = Time.frameCount;
        if (frame != _sampleFrame)
        {
            bool consecutive = _sampleFrame == frame - 1;
            _stableFrames = consecutive && _settledFrames > 0 && Agrees(_frameSample, _settledSample) ? _stableFrames + 1 : 0;
            _settledSample = consecutive ? _frameSample : sample;
            _settledFrames = consecutive ? _settledFrames + 1 : 0;
            if (_stableFrames >= StableFrames) MirrorOffsets[MirrorKey] = _settledSample;
            _sampleFrame = frame;
        }
        _frameSample = sample;
    }

    private const int StableFrames = 10;
    private int _sampleFrame = -1, _stableFrames, _settledFrames;
    private (Vector3 Position, Quaternion Rotation) _frameSample, _settledSample;

    private static bool Agrees((Vector3 Position, Quaternion Rotation) a, (Vector3 Position, Quaternion Rotation) b)
        => Vector3.Distance(a.Position, b.Position) < .003f && Quaternion.Angle(a.Rotation, b.Rotation) < 1f;

    internal bool MirroredRightGun(Vector3 centre, Quaternion look, in RecoilUndo recoil, out Vector3 position, out Quaternion rotation)
    {
        Transform? right = _rightVisibleGun ?? _rightGun;
        position = default; rotation = Quaternion.identity;
        if (right == null) return false;
        NVector3 p = ToNumerics(right.position);
        NQuaternion r = ToNumerics(right.rotation);
        if (recoil.Active) (p, r) = MirrorMath.RemoveRecoil(p, r, ToNumerics(recoil.Pivot), ToNumerics(recoil.Rotation), ToNumerics(recoil.Offset));
        (p, r) = MirrorMath.Reflect(p, r, ToNumerics(centre), ToNumerics(look));
        position = FromNumerics(p);
        rotation = FromNumerics(r);
        return true;
    }


    private readonly Transform? _leftAnchor, _rightAnchor;
    internal Transform? RightNode => _rightVisibleGun ?? _rightGun;
    internal Transform? LeftNode => _animatedWeapon;
    internal Transform? RightAnchor => _rightAnchor;
    internal Renderer[] LeftGunRenderers => _renderers;
    internal Transform? RightGunBase => _primary.GunBaseTransform;
    internal Transform? LeftAnchor => _leftAnchor;
    internal Transform RightFireport => _primaryFireport;
    internal Transform LeftFireport => _fireport;
    internal Transform? RightGripMarker => _rightMarker;

    // EFT aligns the camera to aim_camera on the sight line; mod_sight_rear and the fireport are fallbacks.
    private static Transform? FindStanceAnchor(Transform root, Transform fireport)
    {
        Transform? rear = null;
        foreach (Transform transform in root.GetComponentsInChildren<Transform>(true))
        {
            if (!transform.gameObject.activeInHierarchy) continue;
            if (transform.name == "aim_camera") return transform;
            if (rear == null && transform.name == "mod_sight_rear") rear = transform;
        }
        return rear ?? fireport;
    }

    // The left palm mirrors the right hand, which holds the right pistol at its weapon_R_IK_marker. Hanging the left
    // pistol from that palm by its own grip would leak the right grip into its pose (identical models cancel,
    // different ones rotate the gun). The correction is the difference of the two native grip markers, carried
    // through the left native palm:
    //   W = P_left * K_right^-1 * K_left * P_left^-1
    // P_left: left native idle palm; K: IK markers in their weapon-node frame. The right palm is off the marker
    // outside idle, so the marker is trusted only at native idle; a pair made mid-transition settles on the
    // first idle frame.
    private void MeasureGripCorrection(WeaponPrefab prefab, Player.FirearmController primary, Vector3 palmPosition, Quaternion palmRotation)
    {
        Transform? leftMarker = prefab.Hierarchy.GetTransform(ECharacterWeaponBones.weapon_R_IK_marker);
        Transform? leftGun = prefab.Hierarchy.GetTransform(ECharacterWeaponBones.weapon);
        _rightMarker = primary.HandsHierarchy.GetTransform(ECharacterWeaponBones.weapon_R_IK_marker);
        _rightGun = primary.HandsHierarchy.GetTransform(ECharacterWeaponBones.weapon);
        if (leftMarker == null || leftGun == null || _rightMarker == null || _rightGun == null)
        { GripCorrectionSummary = "grip_correction=unavailable"; _gripCorrectionSettled = true; return; }
        _leftMarkerIdle = RelativePose(leftGun, leftMarker);
        _leftPalmIdle = Matrix4x4.TRS(palmPosition, palmRotation, Vector3.one);
        if (RightHandsIdle()) MeasureRightGrip(settle: true);
        else if (IdleRightMarkers.TryGetValue(_rightKey, out Matrix4x4 known)) ApplyRightGrip(known, settle: true, "cached");
        else
        {
            _gripCorrectionPosition = Vector3.zero;
            _gripCorrectionRotation = Quaternion.identity;
            _gripCorrectionSettled = false;
            GripCorrectionSummary = "grip_correction=pending_idle";
        }
    }

    private static Matrix4x4 RelativePose(Transform frame, Transform bone) => frame.worldToLocalMatrix * bone.localToWorldMatrix;

    internal string IdleMarkerCheck()
    {
        if (_rightMarker == null || _rightGun == null || !RightHandsIdle()
            || !IdleRightMarkers.TryGetValue(_rightKey, out Matrix4x4 recorded)) return "marker_check=n/a";
        Matrix4x4 live = RelativePose(_rightGun, _rightMarker);
        return "marker_recorded_vs_live_m=" + Vector3.Distance(recorded.GetColumn(3), live.GetColumn(3)).ToString("F4")
            + " marker_recorded_vs_live_deg=" + Quaternion.Angle(recorded.rotation, live.rotation).ToString("F2");
    }

    // A controller just created for a draw can report its pooled animator's stale IDLE on the first SpawnOperation
    // frame; the operation check keeps that from being cached as the idle marker.
    internal bool RightHandsIdle()
    {
        var firearms = _primary.FirearmsAnimator;
        return firearms != null && !_primary.Destroyed && !_primary.IsInSpawnOperation()
            && _primary.CurrentOperation is Player.FirearmController.Idling && firearms.IsIdling()
            && !firearms.Animator.IsInTransition(FirearmsAnimator.HANDS_LAYER_INDEX);
    }

    private void MeasureRightGrip(bool settle)
    {
        if (_rightMarker == null || _rightGun == null) return;
        Matrix4x4 kRight = RelativePose(_rightGun, _rightMarker);
        if (settle) IdleRightMarkers[_rightKey] = kRight;
        ApplyRightGrip(kRight, settle, "live");
    }

    private void ApplyRightGrip(Matrix4x4 kRight, bool settle, string source)
    {
        Matrix4x4 w = _leftPalmIdle * kRight.inverse * _leftMarkerIdle * _leftPalmIdle.inverse;
        Vector3 position = w.GetColumn(3);
        Quaternion rotation = w.rotation;
        _gripCorrectionPosition = new Vector3(-position.x, position.y, position.z);
        _gripCorrectionRotation = new Quaternion(rotation.x, -rotation.y, -rotation.z, rotation.w);
        _gripCorrectionSettled = settle;
        GripCorrectionSummary = "grip_correction_m=" + position.magnitude.ToString("F4") + " grip_correction_deg="
            + Quaternion.Angle(Quaternion.identity, rotation).ToString("F2") + " marker_delta_deg="
            + Quaternion.Angle(_leftMarkerIdle.rotation, kRight.rotation).ToString("F2") + " right_idle=" + settle + " source=" + source;
        GripCorrectionChanged = true;
    }

    internal bool GripCorrectionChanged { get; set; }

    private void EnsurePresentation()
    {
        if (_restored || _model == null || _root == null || _primaryRoot == null || _parent == null)
            throw new InvalidOperationException("An offhand presentation transform is unavailable.");
        Attach();
        ApplyPresentationFlags();
    }

    // Arcade hangs the model under the primary weapon instance. EFT's FOV compensation
    // (FirstPersonStrategy.ApplyFovAdjustments, after VisualPass, undone at frame end) compresses that instance and
    // the ribcage along the view, so the left pistol must be compressed with them whichever pass placed it last.
    internal bool FollowFovCompensation
    {
        get => _followFovCompensation;
        set
        {
            _followFovCompensation = value;
            if (!_restored) Attach();
        }
    }

    private Transform Parent => _followFovCompensation ? _compensatedParent : _parent;

    // Keeps the world pose and the model's own scale: keeping world scale under a compressed parent would bake
    // the compression into the model.
    private void Attach()
    {
        Transform parent = Parent;
        if (_model.parent == parent) return;
        _model.SetParent(parent, true);
        _model.localScale = _modelScale;
    }

    internal string CaptureDiagnostic()
    {
        var text = new StringBuilder("DW_VISUAL");
        text.Append(" live_grip=").Append(_liveGripAligned);
        text.Append(" presentation_visible=").Append(_presentationVisible);
        if (_animatedWeapon != null)
            text.Append(" animated_weapon_local_position=").Append(_animatedWeapon.localPosition.ToString("F4"))
                .Append(" animated_weapon_local_rotation=").Append(_animatedWeapon.localRotation.eulerAngles.ToString("F2"));
        text.Append(" active=").Append(_model != null && _model.gameObject.activeInHierarchy);
        text.Append(" parent_ok=").Append(_model != null && _model.parent == Parent)
            .Append(" fov_compensated=").Append(_followFovCompensation);
        text.Append(" renderers=").Append(_renderers.Length);
        int enabled = 0, active = 0, forced = 0, masked = 0;
        for (int i = 0; i < _renderers.Length; i++)
        {
            Renderer renderer = _renderers[i];
            if (renderer == null) continue;
            if (renderer.enabled) enabled++;
            if (renderer.enabled && renderer.gameObject.activeInHierarchy) active++;
            if (renderer.forceRenderingOff) forced++;
            if (_camera != null && (_camera.cullingMask & (1 << renderer.gameObject.layer)) != 0) masked++;
        }
        text.Append(" enabled=").Append(enabled).Append(" active_enabled=").Append(active)
            .Append(" forced_off=").Append(forced).Append(" main_camera_layer_matches=").Append(masked);
        if (_camera != null)
            text.Append(" camera=").Append(_camera.name).Append(" mask=").Append(_camera.cullingMask)
                .Append(" near=").Append(_camera.nearClipPlane.ToString("F4"))
                .Append(" root_camera=").Append(_camera.transform.InverseTransformPoint(_root.position).ToString("F4"))
                .Append(" muzzle_viewport=").Append(_camera.WorldToViewportPoint(_fireport.position).ToString("F4"));
        text.Append(" muzzle_forward_dot=").Append(Vector3.Dot(_fireport.forward, _primaryFireport.forward).ToString("F4"))
            .Append(" muzzle_up_dot=").Append(Vector3.Dot(_fireport.up, _primaryFireport.up).ToString("F4"))
            .Append(" root_position=").Append(_root.position.ToString("F4"))
            .Append(" muzzle_position=").Append(_fireport.position.ToString("F4"));
        return text.ToString();
    }

    internal void Restore()
    {
        if (_restored) return;
        // Back on the controller before pooling: pooling detaches keeping world scale, which must not be under the
        // compressed weapon instance.
        _followFovCompensation = false;
        if (_model != null) Attach();
        for (int i = 0; i < _renderers.Length; i++)
        {
            Renderer renderer = _renderers[i];
            if (renderer == null) continue;
            renderer.gameObject.layer = _layers[i];
            renderer.forceRenderingOff = _forcedOff[i];
            renderer.shadowCastingMode = _shadows[i];
        }
        for (int i = 0; i < _skins.Length; i++)
            if (_skins[i] != null) _skins[i].updateWhenOffscreen = _offscreen[i];
        _restored = true;
    }
}

internal readonly struct RecoilUndo
{
    internal readonly bool Active;
    internal readonly Vector3 Pivot, Offset;
    internal readonly Quaternion Rotation;

    internal RecoilUndo(Vector3 pivot, Quaternion rotation, Vector3 offset)
    { Active = true; Pivot = pivot; Rotation = rotation; Offset = offset; }
}
