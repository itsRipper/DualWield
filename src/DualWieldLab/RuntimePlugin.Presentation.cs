using System;
using EFT;
using EFT.InputSystem;
using EFT.InventoryLogic;
using UnityEngine;
using NVector3 = System.Numerics.Vector3;
using static DualWieldLab.NumericsConversion;

namespace DualWieldLab;

public sealed partial class RuntimePlugin
{
    private static readonly Vector3 HipStanceOffset = new Vector3(-0.30f, 0f, 0f);
    private static readonly Vector3 AimStanceOffset = new Vector3(-0.22f, 0f, 0.04f);
    private int _reportedHoldRejections;

    private static bool IsTwoHandedUtility(Player.FirearmController controller)
        => controller.CurrentOperation is Player.FirearmController.ExamineMalfunctionTypeOperation
            || controller.CurrentOperation is Player.FirearmController.RepairMalfunction
            || (controller.CurrentOperation is Player.FirearmController.UtilityOperation utility
            && utility._utilityOperationType != Player.FirearmController.UtilityOperation.EUtilityType.None
            && utility._utilityOperationType != Player.FirearmController.UtilityOperation.EUtilityType.CheckFireMode);

    private void BeginInspectionCommand(ECommand command)
    {
        if (_arcadeActive && command == ECommand.ExamineWeapon) BeginArcadeExamine(leftOnly: false);
        else BeginInspection(command);
    }

    private void BeginArcadeExamine(bool leftOnly)
    {
        if (_primary == null || _secondary == null) return;
        bool rightJammed = _primary.Item.MalfState.State != Weapon.EMalfunctionState.None;
        bool leftJammed = _secondary.MalfState.State != Weapon.EMalfunctionState.None;
        ExaminePlan plan = leftOnly ? (leftJammed ? ExaminePlan.LeftNative : ExaminePlan.Mirrored)
            : ArcadeExamine.Choose(rightJammed, leftJammed);
        LogDiagnostic("DW_INSPECT step=arcade plan=" + plan + " right_malfunction=" + _primary.Item.MalfState.State
            + " left_malfunction=" + _secondary.MalfState.State);
        if (plan == ExaminePlan.LeftNative) { BeginOffhandService(OffhandShotContext.NativeCheck.Examine); return; }
        // Pending before the right examine starts: without holster/draw clips it can end within this call.
        _arcadeExamine.Begin(plan == ExaminePlan.RightThenLeft);
        if (!BeginInspection(ECommand.ExamineWeapon, mirrored: plan == ExaminePlan.Mirrored)) _arcadeExamine.Cancel();
    }

    private void ContinueArcadeExamine()
    {
        if (!_arcadeExamine.TakeLeft(_player != null, _arcadeActive)) return;
        LogDiagnostic("DW_INSPECT step=arcade_left");
        BeginOffhandService(OffhandShotContext.NativeCheck.Examine);
    }

    // Native magazine/chamber checks animate the magazine along the native left-hand IK path and UtilityOperation
    // derives from Idling, so an "is Idling" pose gate would keep mirroring the right arm onto the left (a floating
    // magazine): the left arm is returned to native here. mirrored (Arcade examine of two working pistols) keeps the
    // left pistol in the left hand.
    private bool BeginInspection(ECommand command, bool mirrored = false)
    {
        if (_player == null || _primary == null || _handPose == null || _visualRig == null
            || _primary.CurrentOperation is not Player.FirearmController.Idling || IsTwoHandedUtility(_primary)
            || _primary.IsTriggerPressed) return false;
        StopPrimaryTrigger(); StopOffhandTrigger();
        _inspectCommand = command;
        _inspectSince = Time.unscaledTime;
        _inspectSeen = _inspectStepDone = false;
        _inspectDone.Reset();
        _holsterPoseCaptured = false;
        _inspectMirrored = mirrored;
        if (mirrored)
        {
            LogDiagnostic("DW_INSPECT step=mirrored command=" + command);
            StartNativeInspection();
            return true;
        }
        bool holstering;
        try { holstering = _handPose.BeginPresentationAction(false, _handoffClip?.Constant("holster_rate", 1f) ?? 1f); }
        catch (Exception e) { Logger.LogWarning("Offhand holster for native check unavailable: " + e.Message); holstering = false; }
        _inspect = InspectPhase.Holstering;
        LogDiagnostic("DW_INSPECT step=holster command=" + command + " native_holster=" + holstering);
        if (holstering) _shot?.PlayHandlingSound("SndHolster");
        else StartNativeInspection();
        return true;
    }

    private void StartNativeInspection()
    {
        if (!_inspectMirrored) _visualRig?.SetPresentationVisible(false);
        _inspect = InspectPhase.Native;
        _inspectSince = Time.unscaledTime;
        bool started = false;
        try
        {
            if (_primary != null)
                started = _inspectCommand == ECommand.CheckAmmo ? _primary.CheckAmmo()
                    : _inspectCommand == ECommand.CheckChamber ? _primary.CheckChamber() : _primary.ExamineWeapon();
        }
        catch (Exception e) { Logger.LogWarning("Native weapon check failed to start: " + e.Message); }
        LogDiagnostic("DW_INSPECT step=native command=" + _inspectCommand + " started=" + started);
        if (!started) BeginInspectionDraw();
    }

    private void BeginInspectionDraw()
    {
        if (_handPose == null || _inspectMirrored) { EndInspection(); return; }
        _inspect = InspectPhase.Drawing;
        _inspectStepDone = false;
        _drawStarted = Time.unscaledTime;
        bool drawing;
        try { drawing = _handPose.BeginPresentationAction(true, _handoffClip?.Constant("draw_rate", 1f) ?? 1f, blendFromNative: _handoffClip != null); }
        catch (Exception e) { Logger.LogWarning("Offhand draw after native check unavailable: " + e.Message); drawing = false; }
        LogDiagnostic("DW_INSPECT step=draw native_draw=" + drawing);
        if (drawing) _shot?.PlayHandlingSound("SndDraw");
        else EndInspection();
    }

    private void EndInspection()
    {
        try { if (_handPose?.PresentationActive == true) _handPose.FinishPresentationAction(); }
        finally
        {
            _visualRig?.RestoreReadyGrip();
            _visualRig?.SetPresentationVisible(true);
            _inspect = InspectPhase.None;
            _inspectMirrored = false;
            LogDiagnostic("DW_INSPECT step=complete paired=" + (_player != null));
        }
        ContinueArcadeExamine();
    }

    private void AdvanceInspection()
    {
        if (_primary == null) return;
        if (_inspect == InspectPhase.None)
        {
            if (_handPose != null && IsTwoHandedUtility(_primary))
            {
                _inspectSeen = true; _inspectStepDone = false;
                _handPose.CopyLeftPose(_holsterPose); _holsterPoseCaptured = true;
                StartNativeInspectionObserved();
            }
            return;
        }
        if (_inspect == InspectPhase.Holstering && (_inspectStepDone || Time.unscaledTime - _inspectSince > 5f)) StartNativeInspection();
        else if (_inspect == InspectPhase.Drawing && (_inspectStepDone || Time.unscaledTime - _drawStarted > 5f)) EndInspection();
        else if (_inspect == InspectPhase.Native)
        {
            bool utility = IsTwoHandedUtility(_primary);
            _inspectSeen |= utility;
            bool idle = !utility && _primary.CurrentOperation is Player.FirearmController.Idling;
            if (idle && (_inspectSeen || Time.unscaledTime - _inspectSince > .75f)) _inspectDone.Mark(Time.frameCount);
            else _inspectDone.Reset();
            if (_inspectDone.Ready(Time.frameCount) || Time.unscaledTime - _inspectSince > 10f) BeginInspectionDraw();
        }
    }

    private void StartNativeInspectionObserved()
    {
        _inspectMirrored = false;
        _visualRig?.SetPresentationVisible(false);
        _inspect = InspectPhase.Native;
        _inspectSince = Time.unscaledTime;
        LogDiagnostic("DW_INSPECT step=native_observed");
    }

    private void PresentLeftHolster(bool drawing)
    {
        var clip = _visualRig!.NativeClip;
        if (_offhandClip == null || clip == null)
        {
            PresentLeftHolsterRaw(drawing);
            return;
        }
        float t = Mathf.Clamp01(_handPose!.PresentationNormalizedTime);
        float frame = drawing
            ? Mathf.Lerp(_offhandClip.Marker("draw_start"), _offhandClip.LastFrame, t)
            : _offhandClip.Marker("holstered") * t;
        bool visible = PlaceLeftOnHolsterCurve(clip, frame, out Vector3 grip, out Quaternion gripRotation);
        if (drawing && _handoffClip != null)
        {
            float capture = _handoffClip.Marker("capture_start") + (Time.unscaledTime - _drawStarted) * _handoffClip.Fps;
            float weight = _handoffClip.Scalar("capture", capture);
            _handPose.BlendDrawFromNative(weight);
            grip = Vector3.Lerp(_handPose.PalmPosition, grip, weight);
            gripRotation = Quaternion.Slerp(_handPose.PalmRotation, gripRotation, weight);
            visible &= capture >= _handoffClip.Marker("gun_show");
        }
        _visualRig.SetPresentationVisible(visible);
        _handPose.ApplyGripTarget(grip, gripRotation);
    }

    private bool PlaceLeftOnHolsterCurve(NativeClipRetarget clip, float frame, out Vector3 grip, out Quaternion gripRotation)
    {
        Quaternion look = _player != null ? _player.TargetHandsRotation : _handPose!.PalmRotation;
        Quaternion inverseLook = Quaternion.Inverse(look);
        Vector3 offset = _offhandClip!.Vector("R.pos", frame);
        Quaternion turn = _offhandClip.Rotation("R.rot", frame);
        Vector3 palm = _handPose!.PalmPosition + look * new Vector3(-offset.x, offset.y, offset.z);
        Quaternion palmRotation = look * new Quaternion(turn.x, -turn.y, -turn.z, turn.w) * inverseLook * _handPose.PalmRotation;
        clip.Sample();
        clip.HoldIdle();
        _visualRig!.RestoreReadyGrip();
        _visualRig.AlignToPalm(palm, palmRotation, default);
        grip = _visualRig.LeftGripPosition;
        gripRotation = _visualRig.LeftGripRotation;
        return _offhandClip.Step("R.vis", frame) >= .5f;
    }

    private void PresentLeftHolsterRaw(bool drawing)
    {
        if (drawing && _handoffClip != null)
        {
            float frame = _handoffClip.Marker("capture_start") + (Time.unscaledTime - _drawStarted) * _handoffClip.Fps;
            _handPose!.BlendDrawFromNative(_handoffClip.Scalar("capture", frame));
            _visualRig!.SetPresentationVisible(frame >= _handoffClip.Marker("gun_show"));
        }
        _visualRig!.UseNativeActionGrip();
        _visualRig.AlignToPalm(_handPose!.PalmPosition, _handPose.PalmRotation, default);
        _handPose.ApplyGripTarget(_visualRig.LeftGripPosition, _visualRig.LeftGripRotation);
    }

    private void PresentMirroredExamine()
    {
        _handPose!.ApplyRetarget();
        _visualRig!.AlignToPalm(_handPose.PalmPosition, _handPose.PalmRotation, default);
        Quaternion look = _player != null ? _player.TargetHandsRotation : Quaternion.identity;
        _visualRig.AlignToMirroredGun(_handPose.Arms.MirrorCentre(), look, 1f, default, default, RigidPose.Identity);
        _handPose.ApplyGripTarget(_visualRig.LeftGripPosition, _visualRig.LeftGripRotation);
        _visualRig.SetPresentationVisible(true);
    }

    private void ApplyInspection()
    {
        if (_handPose == null || _visualRig == null) return;
        if (_inspect == InspectPhase.Native && _inspectMirrored) { PresentMirroredExamine(); return; }
        if (_inspect == InspectPhase.Native)
        {
            if (_holsterPoseCaptured && _handoffClip != null)
            {
                float frame = (Time.unscaledTime - _inspectSince) * _handoffClip.Fps;
                if (frame < _handoffClip.Marker("release_end"))
                    _handPose.Arms.BlendLeftFrom(_holsterPose, _handoffClip.Scalar("release", frame));
            }
            _visualRig.SetPresentationVisible(false);
            return;
        }
        _handPose.ApplyRetarget();
        PresentLeftHolster(_inspect == InspectPhase.Drawing);
        if (_inspect == InspectPhase.Holstering) { _handPose.CopyLeftPose(_holsterPose); _holsterPoseCaptured = true; }
        if (_handPose.PresentationFinished || _handPose.PresentationFailed)
        {
            if (_inspect == InspectPhase.Holstering) _visualRig.SetPresentationVisible(false);
            _inspectStepDone = true;
        }
    }

    private static void AfterVisualPass(Player __instance)
    {
        var self = Instance;
        if (self == null) return;
        if (self._servicePlayer == __instance && self._reloadReturn.Waiting)
        {
            self._reloadReturn.ObserveNativeFrame(Time.frameCount, self.ReloadNativeReady(out _));
            self._arcadeHold?.Apply();
            return;
        }
        if (self._servicePlayer == __instance && (self._reloadService?.Active == true || self.ReloadVisualTransition))
        {
            self._handoff?.Apply();
            self._arcadeHold?.Apply();
            self.ApplyReloadPresentation();
            return;
        }
        if (self._player != __instance) return;
        string? stop = self.PairedStopReason();
        if (stop != null) { self.Unpair(stop); return; }
        try
        {
            self._handPose?.CaptureNativePose();
            self._shot?.PumpEvents();
            if (self._offhandAction != null) self._offhandAction.Apply(self._animation?.Sample() ?? default);
            else if (self._inspect != InspectPhase.None) self.ApplyInspection();
            else if (self._arcadeLowering != null && self._arcadeCarry != null) self.ApplyArcadeLowering();
            else self.AlignModel();
            self._poseRecovery.ObserveValid();
            if (self._handPose?.NativeStateChanged == true && self._settings.Diagnostics.Value)
                self._poseReportPending = true;
            if (self._reloadReturn.Verifying)
                self._reloadReturn.ObserveNativeFrame(Time.frameCount, self.ReloadPairedReady(out _));
            int phase = self._animation == null || self._animation.EnterBlend < .999f ? -1
                : self._animation.LowerBlend > .999f ? 2
                : self._animation.LowerBlend < .001f ? (self._dualAiming ? 1 : 0) : -1;
            if (phase >= 0 && phase != self._reportedVisualPhase)
            { self._reportedVisualPhase = phase; self._poseReportPending = true; }
        }
        catch (NativePoseUnavailableException e)
        {
            // Capture invalidates the snapshot before throwing, so no shot or visual override reuses partial geometry.
            self._handPose?.BeforeNativePose();
            self.StopOffhandTrigger();
            PresentationRecoveryDecision decision = self._poseRecovery.ObserveUnavailable(Time.frameCount);
            if (decision == PresentationRecoveryDecision.Reject)
            {
                self.Logger.LogError("DW_POSE_REJECT frame=" + Time.frameCount + " invariant=" + e.Message);
                self.Unpair("Native pose remained unavailable for 120 evaluated frames.");
            }
            else if (decision == PresentationRecoveryDecision.Report)
                self.Logger.LogWarning("DW_POSE_DEFER frame=" + Time.frameCount + " invariant=" + e.Message);
        }
        catch (Exception e)
        {
            self.Unpair("First-person presentation failed; pair removed safely.");
            self.Logger.LogError(e);
        }
    }

    private static void BeforeVisualPass(Player __instance)
        => BeforeNativeFrame(__instance);

    // Player.ComplexLateUpdate: the late pass. In Player.LateUpdate it runs after EFT's FOV compensation has compressed
    // the hands along the view (FirstPersonStrategy.ApplyFovAdjustments). When the left pistol hangs under the
    // compressed weapon instance (OffhandVisualRig.FollowFovCompensation) the visual pass already poses it compressed
    // like EFT's own; posing again inside the compressed space skews the left arm solve, so that pass is skipped.
    // The late pass of the fixed-update queue is never compressed.
    private static void BeforeLateFrame(Player __instance, out bool __state)
    {
        __state = Instance?.PosedPassIsCompressed(__instance) == true;
        if (!__state) BeforeNativeFrame(__instance);
    }

    private static void AfterLateFrame(Player __instance, bool __state)
    {
        if (!__state) AfterVisualPass(__instance);
    }

    private bool PosedPassIsCompressed(Player player)
        => player == _player && _visualRig?.FollowFovCompensation == true
            && Mathf.Abs(player.PlayerBones.Ribcage.Original.localScale.z - 1f) > 1e-4f;

    private static void BeforeNativeFrame(Player __instance) => ApplyBeforeNativeFrame(__instance);

    private static void ApplyBeforeNativeFrame(Player __instance)
    {
        var self = Instance;
        if (self == null) return;
        if (self._player == __instance)
        {
            self._offhandAction?.BeforeNativePose();
            self._arcadeCarry?.BeforeNativePose();
            self._visualRig?.NativeClip?.BeforeNativePose();
            self._handPose?.BeforeNativePose();
        }
        if (self._servicePlayer == __instance)
        {
            self._handoff?.BeforeNativePose();
            self._arcadeHold?.BeforeNativePose();
        }
    }

    private void AlignModel()
    {
        PistolPoseSample pose = _animation?.Sample() ?? default;
        if (_handPose?.HasSnapshot == true && _visualRig != null)
        {
            _handPose.ApplyRetarget();
            _visualRig.AlignToPalm(_handPose.PalmPosition, _handPose.PalmRotation, pose);
            if (_visualRig.GripCorrectionChanged)
            { _visualRig.GripCorrectionChanged = false; LogDiagnostic("DW_GRIP settled " + _visualRig.GripCorrectionSummary); }
            if (_handPose.Arms.HeldTargetRejections != _reportedHoldRejections)
            {
                _reportedHoldRejections = _handPose.Arms.HeldTargetRejections;
                LogDiagnostic("DW_HOLD_REJECTED count=" + _reportedHoldRejections + " right_operation=" + _primary?.CurrentHandsOperationName);
            }
            Vector3 mirrorCentre = _handPose.Arms.MirrorCentre();
            Quaternion look = _player != null ? _player.TargetHandsRotation : Quaternion.identity;
            RecoilUndo recoil = _arcadeActive && _handPose.Arms.TryPrimaryRecoilUndo(out Vector3 pivot, out Quaternion undo, out Vector3 offset)
                ? new RecoilUndo(pivot, undo, offset) : default;
            float transition = _player != null ? _transition.MirrorPlacementWeight(_visualRig) : 0f;
            RigidPose kick = LeftRecoilInNode(_visualRig);
            if (!IsIdentity(kick)) _visualRig.ApplyNodeKick(kick);
            // The right hand's hold on the right gun, mirrored; read before anything moves the left arm.
            Vector3 mirroredGunPosition = default;
            Quaternion mirroredGunRotation = Quaternion.identity;
            bool mirroredHold = _arcadeActive && _stanceWeight > 0f
                && _visualRig.MirroredRightGun(mirrorCentre, look, recoil, out mirroredGunPosition, out mirroredGunRotation);
            var mirroredGun = new RigidPose(ToNumerics(mirroredGunPosition), ToNumerics(mirroredGunRotation));
            var mirroredPalm = new RigidPose(MirroredRight(_handPose.RightPalm.position, recoil, mirrorCentre, look), ToNumerics(_handPose.PalmRotation));
            NVector3 mirroredElbow = MirroredRight(_handPose.Arms.RightElbow.position, recoil, mirrorCentre, look);
            if (HoldLeftForRightSelector(_visualRig, _handPose)) return;
            Vector3 partnerPosition = default;
            Quaternion partnerRotation = default;
            bool partnered = _arcadeActive && _stanceWeight > 0f && TryPartnerPlacement(_visualRig, out partnerPosition, out partnerRotation);
            if (partnered)
            {
                RigidPose kicked = new RigidPose(ToNumerics(partnerPosition), ToNumerics(partnerRotation)) * kick;
                _visualRig.AlignToPartner(FromNumerics(kicked.Position), FromNumerics(kicked.Rotation), _stanceWeight, pose);
            }
            else _visualRig.AlignToMirroredGun(mirrorCentre, look, ArcadeFocus.Clamp01(transition), _arcadeActive ? pose : default, recoil, kick);
            Vector3 leftGrip = _visualRig.LeftGripPosition;
            Quaternion leftGripRotation = _visualRig.LeftGripRotation;
            bool carriedHold = partnered && mirroredHold;
            Vector3 hand = leftGrip, elbow = default;
            Quaternion handRotation = leftGripRotation;
            if (carriedHold)
            {
                RigidPose carried = ArmCarry.Hold(mirroredGun, mirroredPalm, WorldPose(_visualRig.LeftNode!));
                hand = Vector3.Lerp(leftGrip, FromNumerics(carried.Position), _stanceWeight);
                handRotation = Quaternion.Slerp(leftGripRotation, FromNumerics(carried.Rotation), _stanceWeight);
                elbow = FromNumerics(mirroredElbow - mirroredPalm.Position) + hand;
                _handPose.CarryArm(hand, handRotation, elbow);
            }
            else _handPose.ApplyGripTarget(leftGrip, leftGripRotation);
            if (_arcadeActive) RecordSelectorHold(_visualRig, hand, handRotation, elbow, carriedHold);
            var clip = _visualRig.NativeClip;
            bool nativeLeftAction = _handPose.OffhandSelectorActive || _shot?.NativeActionActive == true;
            if (clip != null && nativeLeftAction)
            {
                clip.Sample();
                clip.FollowGun(_handPose.PalmPosition, _handPose.PalmRotation, out Vector3 grip, out Quaternion gripRotation);
                _handPose.ApplyGripTarget(grip, gripRotation);
            }
            bool hipIdle = transition <= 0f && !partnered && !nativeLeftAction && pose.Recoil < .01f && (_offhandRecoil?.Quiet ?? true) && pose.EnterBlend >= .999f && _player != null
                && (!_arcadeActive || _stanceWeight <= 0f);
            if (hipIdle)
            {
                _visualRig.RecordMirrorOffset(mirrorCentre, look, recoil);
                if (_arcadeActive)
                {
                    SampleLeftStanceUp(_visualRig);
                    SampleStanceRest(_visualRig);
                }
            }
            return;
        }
        Vector3 stance = Vector3.Lerp(HipStanceOffset, AimStanceOffset, pose.AimBlend);
        _visualRig?.Align(stance, _animationProfile.GripSpacingScale);
    }
}
