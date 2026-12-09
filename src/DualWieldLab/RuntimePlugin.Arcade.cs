using System;
using System.Collections.Generic;
using EFT;
using EFT.Animations;
using EFT.CameraControl;
using EFT.InputSystem;
using EFT.InventoryLogic;
using UnityEngine;
using NVector3 = System.Numerics.Vector3;
using static DualWieldLab.NumericsConversion;

namespace DualWieldLab;

// Nothing here creates ammunition or moves an item: every round and magazine goes through the native controllers and
// reload paths.
public sealed partial class RuntimePlugin
{
    private const float ArcadeZoomSeconds = .3f;
    private const float ArcadeRightPressSeconds = .25f;
    private readonly ArcadeFire _arcadeFire = new ArcadeFire();
    private readonly TriggerEdgeGate _arcadeTrigger = new TriggerEdgeGate();
    private readonly ArcadeZoomState _arcadeZoom = new ArcadeZoomState();
    private readonly ArcadeFocus _arcadeFocus = new ArcadeFocus();
    private ProceduralWeaponAnimation? _focusPwa;
    private ArcadeReload? _arcadeReload;
    private InactiveMagazineReload? _arcadeLeftMagazine;
    private string _arcadeLeftMainId = "", _arcadeLeftOffhandId = "";
    private bool _arcadeActive, _arcadeRightPressed, _arcadeRightShot, _arcadeRightEmptyPending, _arcadeLoopEmptyLogged;
    private float _arcadeRightPressedAt;
    private Weapon.EFireMode _arcadePullLeftMode, _arcadePullRightMode;
    private readonly ArcadeTurnMemory _arcadeTurn = new ArcadeTurnMemory();
    private ArcadeLowering? _arcadeLowering;
    private PrimaryPistolCarry? _arcadeCarry;
    private ArcadeReloadHold? _arcadeHold;
    private readonly Quaternion[] _arcadeRightPose = new Quaternion[20];
    private bool _arcadeSunkPosed;
    private const float ArcadeHoldFrame = 9f;
    private ArcadeSelectorHold _selectorHold;

    private bool HoldLeftForRightSelector(OffhandVisualRig rig, OffhandHandPose hand)
    {
        if (!_arcadeActive || !hand.PrimarySelectorIsolated || _player == null || !_selectorHold.Holds(Time.frameCount)) return false;
        RigidPose view = StanceFrame(_player.ProceduralWeaponAnimation, _player);
        bool carried = _selectorHold.Place(Time.frameCount, view, out RigidPose gun, out RigidPose palm, out NVector3 elbow);
        rig.AlignToPartner(FromNumerics(gun.Position), FromNumerics(gun.Rotation), 1f, default);
        if (carried) hand.CarryArm(FromNumerics(palm.Position), FromNumerics(palm.Rotation), FromNumerics(elbow));
        else hand.ApplyGripTarget(rig.LeftGripPosition, rig.LeftGripRotation);
        return true;
    }

    private void RecordSelectorHold(OffhandVisualRig rig, Vector3 hand, Quaternion handRotation, Vector3 elbow, bool carried)
    {
        if (_player == null || rig.LeftNode == null) return;
        _selectorHold.Record(Time.frameCount, StanceFrame(_player.ProceduralWeaponAnimation, _player), WorldPose(rig.LeftNode),
            new RigidPose(ToNumerics(hand), ToNumerics(handRotation)), ToNumerics(elbow), carried);
    }

    private void ObserveControlMode()
    {
        bool arcade = _settings.ControlMode.Value == ControlScheme.Arcade;
        if (arcade == _arcadeActive) return;
        _arcadeActive = arcade;
        ApplyArcadePresentation();
        _arcadeTurn.Forget();
        ResetArcadeInput();
        _trigger.Reset();
        _primaryRequiresRelease = true;
        LogDiagnostic("DW_CONTROL_MODE mode=" + _settings.ControlMode.Value + " paired=" + (_player != null));
    }

    private void ApplyArcadePresentation()
    {
        if (_handPose != null)
        {
            _handPose.RollInForearm = _arcadeActive;
            _handPose.Arms.MirrorAboutCamera = _arcadeActive;
        }
        if (_visualRig != null)
        {
            _visualRig.FollowFovCompensation = _arcadeActive;
            _visualRig.MirrorAboutCamera = _arcadeActive;
        }
    }

    private void ResetArcadeInput()
    {
        if (_arcadeRightPressed) StopPrimaryTrigger();
        _arcadeRightPressed = _arcadeRightShot = _arcadeRightEmptyPending = false;
        _arcadeFire.Reset();
        _leftTacticalPending = null;
        _arcadeTrigger.Reset();
        _shot?.ReleaseTrigger();
        DropArcadeFocus();
    }

    private bool ArcadeHandsCommand(ECommand command, bool allowed)
    {
        if (command == ECommand.ToggleShooting)
        {
            if (_arcadeTrigger.ClaimNative(Time.frameCount, allowed, _input?.IsShootHeld() ?? false, PistolTriggerMode.Single))
                PressArcadeTrigger(allowed);
            return true;
        }
        if (allowed && TryTacticalAction(command, out TacticalAction tactical)) { QueueLeftTactical(tactical); return false; }
        return command == ECommand.ToggleAlternativeShooting || command == ECommand.EndAlternativeShooting;
    }

    private void PressArcadeTrigger(bool gameplay)
    {
        if (!gameplay || ReloadBusy || _primary == null || _secondary == null) return;
        _arcadeFire.Press();
        _arcadePullLeftMode = _secondary.SelectedFireMode;
        _arcadePullRightMode = _primary.Item.SelectedFireMode;
        if (_secondary.MalfState.State == Weapon.EMalfunctionState.None && !_chamberingOffhand && _shot?.NativeActionActive == false
            && OffhandNeedsChamber(_secondary, out Ammo? top)) ChamberOffhand(_secondary, top!);
        TickArcadeFire(gameplay);
    }

    private void ObserveArcadeTrigger(bool gameplay)
    {
        _arcadeTrigger.Observe(gameplay, _input?.IsShootHeld() ?? false);
        UpdatePrimaryTriggerSafety(gameplay);
        if (_arcadeTrigger.Holding && _secondary != null && _primary != null
            && (_secondary.SelectedFireMode != _arcadePullLeftMode || _primary.Item.SelectedFireMode != _arcadePullRightMode))
            _arcadeTrigger.CancelHold();
        if (!_arcadeTrigger.Holding) _arcadeFire.Release();
        if (_secondary == null || !ArcadeFire.HoldsLeftLoop(_arcadeTrigger.Holding, gameplay, LeftGun(Time.timeAsDouble)))
        {
            if (_arcadeTrigger.Holding && gameplay && !_arcadeLoopEmptyLogged && _secondary?.SelectedFireMode == Weapon.EFireMode.fullauto)
            {
                _arcadeLoopEmptyLogged = true;
                LogDiagnostic("DW_ARCADE_FIRE hand=left event=empty loop_released=True");
            }
            _shot?.ReleaseTrigger();
        }
        if (!_arcadeTrigger.Holding) _arcadeLoopEmptyLogged = false;
    }

    private void TickArcadeFire(bool gameplay)
    {
        ReleaseArcadeRightPress();
        if (_arcadeRightEmptyPending && _primary?.CurrentOperation is Player.FirearmController.Idling)
        {
            _arcadeRightEmptyPending = false;
            LogDiagnostic("DW_ARCADE_FIRE hand=right event=empty bolt_catch=" + _primary.FirearmsAnimator.GetBoltCatch());
        }
        if (!_arcadeFire.Pulling || !gameplay || ReloadBusy || _player == null || _primary == null || _secondary == null || _shot == null) return;
        if (_player.IsSprintEnabled || !_primary.SuitableForHandInput || _animation == null || _animation.EnterBlend < .999f
            || _animation.LowerBlend > .001f || _handPose?.HasSnapshot != true) return;
        double now = Time.timeAsDouble;
        ArcadeHand hand = _arcadeFire.Next(now, LeftGun(now), RightGun(), out bool dry);
        if (hand == ArcadeHand.None) return;
        if (hand == ArcadeHand.Left)
        {
            bool fired = TryFire(hold: !dry && _secondary.SelectedFireMode == Weapon.EFireMode.fullauto);
            if (dry) return;
            if (fired) _arcadeFire.Fired(ArcadeHand.Left, Time.timeAsDouble);
            else _arcadeFire.Refused(ArcadeHand.Left);
        }
        else
        {
            bool pressed = PressArcadeRight();
            if (!pressed && !dry) _arcadeFire.Refused(ArcadeHand.Right);
            if (!dry) LogArcadeRightPress(pressed ? (_arcadeRightShot ? "fired" : "pending") : "refused");
        }
    }

    private ArcadeGun LeftGun(double now)
    {
        Weapon left = _secondary!;
        _cooldowns.TryGetValue(left, out double next);
        return new ArcadeGun
        {
            Live = left.MalfState.State == Weapon.EMalfunctionState.None && LiveChamber(left) && !_chamberingOffhand && _shot?.NativeActionActive == false,
            Ready = PairPolicy.IsCooldownReady(now, next),
            Automatic = left.SelectedFireMode == Weapon.EFireMode.fullauto,
            Interval = Interval(left),
        };
    }

    private ArcadeGun RightGun()
    {
        Weapon right = _primary!.Item;
        object operation = _primary.CurrentOperation;
        // UtilityOperation (checks, examine) derives from Idling.
        bool idle = operation is Player.FirearmController.Idling && operation is not Player.FirearmController.UtilityOperation;
        // A finishing full-auto cycle with the trigger up takes the next press natively (EFT continues at
        // fire end), keeping the native rate without cutting the cycle's bolt catch and shell events.
        bool finishing = operation is Player.FirearmController.AutomaticFireOperation;
        return new ArcadeGun
        {
            Live = right.MalfState.State == Weapon.EMalfunctionState.None && LiveChamber(right),
            Ready = (idle || finishing) && !_primary.IsTriggerPressed && !_arcadeRightPressed,
            Automatic = right.SelectedFireMode == Weapon.EFireMode.fullauto,
            Interval = Interval(right),
        };
    }

    private static bool LiveChamber(Weapon weapon)
        => weapon.Chambers.Length == 1 && weapon.Chambers[0].ContainedItem is Ammo ammo && !ammo.IsUsed;

    private static double Interval(Weapon weapon)
    {
        try { return PairPolicy.ShotInterval(WeaponCompatibility.GetShotRate(weapon)); }
        catch (InvalidOperationException) { return double.PositiveInfinity; }
    }

    private bool PressArcadeRight()
    {
        if (_input == null || _primary == null || _input.Translator._firearmTriggerPressed || _primary.IsTriggerPressed) return false;
        _arcadeRightShot = false;
        _arcadeRightPressed = true;
        _arcadeRightPressedAt = Time.unscaledTime;
        _input.Translator._firearmTriggerPressed = true;
        _primary.SetTriggerPressed(true);
        return true;
    }

    private void ReleaseArcadeRightPress()
    {
        if (!_arcadeRightPressed || (!_arcadeRightShot && Time.unscaledTime - _arcadeRightPressedAt < ArcadeRightPressSeconds)) return;
        if (!_arcadeRightShot && _arcadeFire.Issued == ArcadeHand.Right)
        {
            _arcadeFire.Refused(ArcadeHand.Right);
            LogArcadeRightPress("timeout");
        }
        _arcadeRightPressed = false;
        StopPrimaryTrigger();
    }

    private void LogArcadeRightPress(string outcome)
        => LogDiagnostic("DW_ARCADE_FIRE hand=right event=" + outcome + " rpm=" + (_primary == null ? 0 : (int)Math.Round(60d / Interval(_primary.Item))) + " t=" + Time.timeAsDouble.ToString("0.000"));

    private void OnArcadeRightShot()
    {
        _arcadeRightShot = true;
        if (_primary != null && !LiveChamber(_primary.Item)) _arcadeRightEmptyPending = true;
        _arcadeFire.Fired(ArcadeHand.Right, Time.timeAsDouble);
    }

    private void UpdateArcadeFocus()
    {
        bool wanted = _arcadeActive && _player != null && _input != null
            && !ReloadBusy && !_player.IsSprintEnabled && _ownerInputAdmitted && _input.IsAimHeld()
            && PairedInput.AllowsGameplay(_input.Owner) && StanceAllowed();
        _arcadeFocus.Update(wanted, Time.deltaTime);
        ApplyArcadeZoom(wanted && _settings.ArcadeZoom.Value > 0f);
        UpdateStanceWeight();
        if (_arcadeFocus.Weight > 0f) ApplyFocusSway();
        else if (_focusPwa != null) RestoreFocusSway();
        if (_settings.Diagnostics.Value) LogStanceWhenDue();
    }

    private void ApplyFocusSway()
    {
        ProceduralWeaponAnimation? pwa = _player?.ProceduralWeaponAnimation;
        if (pwa == null) return;
        _focusPwa = pwa;
        float scale = ArcadeFocus.SwayScale(_arcadeFocus.Weight);
        pwa.UpdateSwayFactors();
        pwa.MotionReact.SwayFactors *= scale;
        pwa.Breath.Intensity = pwa.IntensityByPoseLevel * pwa.IntensityByAiming * scale;
    }

    private void RestoreFocusSway()
    {
        ProceduralWeaponAnimation? pwa = _focusPwa;
        _focusPwa = null;
        if (pwa == null) return;
        try
        {
            pwa.UpdateSwayFactors();
            pwa.Breath.Intensity = pwa.IntensityByPoseLevel * pwa.IntensityByAiming;
        }
        catch (Exception e) { Logger.LogWarning("Arcade sway restore failed: " + e.Message); }
    }

    private void DropArcadeFocus()
    {
        _arcadeFocus.Drop();
        _stanceWeight = 0f;
        ApplyArcadeZoom(false);
        RestoreFocusSway();
    }

    private void ApplyArcadeZoom(bool wanted)
    {
        float baseFov = _player?.ProceduralWeaponAnimation?.HeadBobbing ?? _arcadeZoom.BaseFov;
        int change = _arcadeZoom.Update(wanted, baseFov);
        if (change == 0 || !CameraManager.Exist) return;
        try
        {
            // EFT's sprint narrows the view by 10 degrees itself; a restore keeps that.
            float restore = _player != null && _player.IsSprintEnabled ? _arcadeZoom.BaseFov - 10f : _arcadeZoom.BaseFov;
            CameraManager.Instance.SetFov(change > 0 ? ArcadeZoomState.Target(_arcadeZoom.BaseFov, _settings.ArcadeZoom.Value) : restore, ArcadeZoomSeconds);
        }
        catch (Exception e) { Logger.LogWarning("Arcade zoom camera change failed: " + e.Message); }
    }

    private void BeginArcadeReload()
    {
        if (ReloadBusy || _player == null || _primary == null || _secondary == null || _input == null || _shot == null) return;
        if (!_ownerInputAdmitted || !PairedInput.AllowsGameplay(_input.Owner) || _player.IsSprintEnabled
            || _primary.CurrentOperation is not Player.FirearmController.Idling || _primary.CurrentOperation is Player.FirearmController.UtilityOperation
            || _primary.IsTriggerPressed || _shot.NativeActionActive || _chamberingOffhand)
        { Notify("Release the triggers and wait until both pistols are ready."); return; }
        Weapon left = _secondary, right = _primary.Item;
        Magazine? leftNext = null;
        string? leftRefusal = left.MalfState.State != Weapon.EMalfunctionState.None ? "malfunction"
            : InactiveMagazineReload.Preflight(_player, _primary, left, out _, out leftNext);
        string? rightRefusal = right.MalfState.State != Weapon.EMalfunctionState.None ? "malfunction"
            : NativeReloadService.Preflight(_player, right, _preflightMagazines, out _);
        bool onlyOneSpare = leftRefusal == null && rightRefusal == null && leftNext != null
            && NativeReloadService.Preflight(_player, right, _preflightMagazines, out _, exclude: leftNext) != null;
        _preflightMagazines.Clear();
        var plan = ArcadeReloadPlan.Decide(Side(left, leftRefusal), Side(right, rightRefusal), onlyOneSpare);
        LogDiagnostic("DW_ARCADE_RELOAD step=plan left=" + plan.Left + " right=" + plan.Right + " only_one_spare=" + onlyOneSpare
            + " left_refusal=" + (leftRefusal ?? "none") + " right_refusal=" + (rightRefusal ?? "none"));
        if (plan.Refusal != null) { RefuseReload("arcade", plan.Refusal, ReloadFeedback.Refused(plan.Refusal)); return; }
        _arcadeTrigger.CancelHold(); _arcadeFire.Release();
        if (TryBeginArcadeLowering())
        {
            StopPrimaryTrigger(); StopOffhandTrigger();
            CaptureReloadContext();
            _holsterPoseCaptured = false;
            _arcadeReload = new ArcadeReload(plan, presented: true);
            LogDiagnostic("DW_ARCADE_RELOAD step=lowering presented=True hold_frame=" + _arcadeLowering!.HoldFrame);
            SetStatus("Arcade reload: both pistols lowered.");
        }
        else
        {
            if (!StartReloadPresentation(PistolHand.MainHand)) return;
            _arcadeReload = new ArcadeReload(plan);
        }
        _arcadeTurn.Save(_arcadeFire.Turn, right, left);
    }

    private void ResumeArcadeTurn(Weapon main, Weapon offhand)
    {
        ArcadeHand turn = _arcadeTurn.Take(main, offhand);
        if (_arcadeActive) _arcadeFire.Resume(turn);
    }

    private static ArcadeReloadSide Side(Weapon weapon, string? refusal)
    {
        Magazine? magazine = weapon.GetCurrentMagazine();
        return new ArcadeReloadSide
        {
            Malfunction = weapon.MalfState.State != Weapon.EMalfunctionState.None,
            Full = magazine != null && magazine.Count >= magazine.MaxCount && LiveChamber(weapon),
            Reloadable = refusal == null,
            Rounds = CountAmmo(weapon),
        };
    }

    private void AdvanceArcadeReload(ArcadeReload reload)
    {
        if (_player == null || _primary == null || _secondary == null) return;
        if (reload.State == ArcadeReload.Phase.Lowering)
        {
            ArcadeReloadStep step = reload.Lowered();
            if (step == ArcadeReloadStep.StartLeftMagazine) BeginArcadeLeftMagazine(reload, presented: false);
            else if (step == ArcadeReloadStep.StartRightReload) { _arcadeReload = null; StartPreparedReload(); }
            return;
        }
        if (reload.State != ArcadeReload.Phase.LeftMagazine || _arcadeLeftMagazine?.Finished != true) return;
        InactiveMagazineReload swap = _arcadeLeftMagazine;
        _arcadeLeftMagazine = null;
        QuarantineUncertainArcadeSwap(swap);
        LogDiagnostic("DW_ARCADE_RELOAD step=left_settled verified=" + swap.Verified + " right_follows=" + reload.Right);
        ArcadeReloadStep next = reload.LeftSettled();
        _arcadeReload = null;
        if (next == ArcadeReloadStep.StartRightReload) { StartPreparedReload(); return; }
        Player player = _player; Weapon main = _primary.Item, offhand = _secondary;
        _preparingReload = null;
        ReleaseReloadPresentation();
        Unpair("Arcade left reload settled; the left pistol returns with its new magazine.");
        ResumeReloadPair(player, main, offhand, swap.Verified);
    }

    private bool TryBeginArcadeLowering()
    {
        if (_offhandClip == null || _handPose?.HasSnapshot != true || _visualRig?.NativeClip == null) return false;
        try
        {
            _arcadeLowering = new ArcadeLowering(ArcadeHoldFrame, _offhandClip.Marker("holstered"), ArcadeFramesPerSecond());
            if (BindArcadeCarry()) return true;
        }
        catch (Exception e) { Logger.LogWarning("Arcade reload lowering unavailable: " + e.Message); }
        ReleaseArcadeLowering();
        return false;
    }

    private float ArcadeFramesPerSecond() => _offhandClip!.Fps * (_serviceClip?.Constant("holster_rate", 1f) ?? 1f);

    // Posed by ApplyReloadPresentation in the same frame's visual pass so no unposed frame renders.
    private bool TryBeginArcadeRise()
    {
        if (_arcadeHold == null) return false;
        ReleaseArcadeHold();
        if (_offhandClip == null || _visualRig?.NativeClip == null) return false;
        try
        {
            _arcadeLowering = ArcadeLowering.Rising(ArcadeHoldFrame, _offhandClip.Marker("holstered"), ArcadeFramesPerSecond());
            if (BindArcadeCarry())
            {
                LogDiagnostic("DW_ARCADE_RELOAD step=rise");
                _shot?.PlayHandlingSound("SndDraw");
                _primary?.WeaponSoundPlayer?.SoundEventHandler("SndDraw");
                return true;
            }
        }
        catch (Exception e) { Logger.LogWarning("Arcade reload rise unavailable: " + e.Message); }
        ReleaseArcadeLowering();
        return false;
    }

    private void ReleaseArcadeHold()
    {
        ArcadeReloadHold? hold = _arcadeHold;
        _arcadeHold = null;
        try { hold?.Restore(); }
        catch (Exception e) { Logger.LogWarning("Arcade reload hold restore failed: " + e.Message); }
    }

    private bool BindArcadeCarry()
    {
        _arcadeCarry?.Restore();
        Transform? weapon = PrimaryWeaponNode();
        _arcadeCarry = weapon == null ? null : new PrimaryPistolCarry(weapon);
        return _arcadeCarry != null;
    }

    private Transform? PrimaryWeaponNode() => _primary?.HandsHierarchy.GetTransform(ECharacterWeaponBones.weapon);

    private void PlayArcadeSound(string eventName)
        => LogDiagnostic("DW_ARCADE_RELOAD step=sound name=" + eventName + " played=" + (_shot?.PlayHandlingSound(eventName) == true));

    private void ReleaseArcadeLowering()
    {
        _arcadeSunkPosed = false;
        if (_arcadeCarry == null && _arcadeLowering == null) return;
        try { _arcadeCarry?.Restore(); }
        catch (Exception e) { Logger.LogWarning("Arcade lowering restore failed: " + e.Message); }
        _arcadeCarry = null; _arcadeLowering = null;
        _visualRig?.RestoreReadyGrip();
        _visualRig?.SetPresentationVisible(true);
    }

    private void AdvanceArcadeLowering()
    {
        ArcadeReload? reload = _arcadeReload;
        ArcadeLowering? lowering = _arcadeLowering;
        if (reload == null || !reload.Presented || lowering == null || _player == null || _primary == null || _secondary == null) return;
        StopPrimaryTrigger(); StopOffhandTrigger();
        // Sprinting does not interrupt it, like EFT's own reload.
        if (!ReloadAddressesMatch()) { CancelReload("A pistol moved during the Arcade reload."); return; }
        lowering.Advance(Time.deltaTime);
        switch (reload.State)
        {
            case ArcadeReload.Phase.Lowering:
                if (lowering.State == ArcadeLowering.Phase.Held) RunArcadeStep(reload, reload.Lowered(), null);
                break;
            case ArcadeReload.Phase.LeftMagazine:
                InactiveMagazineReload? swap = _arcadeLeftMagazine;
                if (swap?.Finished != true) break;
                _arcadeLeftMagazine = null;
                QuarantineUncertainArcadeSwap(swap);
                LogDiagnostic("DW_ARCADE_RELOAD step=left_settled presented=True verified=" + swap.Verified + " right_follows=" + reload.Right);
                if (swap.Verified) PlayArcadeSound("MagIn");
                RunArcadeStep(reload, reload.LeftSettled(), swap);
                break;
            case ArcadeReload.Phase.Sinking:
                if (lowering.Sunk && _arcadeSunkPosed) RunArcadeStep(reload, reload.Sunk(), null);
                break;
            case ArcadeReload.Phase.Returning:
                if (lowering.Done) FinishArcadeLowering();
                break;
        }
    }

    private void RunArcadeStep(ArcadeReload reload, ArcadeReloadStep step, InactiveMagazineReload? swap)
    {
        switch (step)
        {
            case ArcadeReloadStep.StartLeftMagazine:
                BeginArcadeLeftMagazine(reload, presented: true);
                PlayArcadeSound("MagOut");
                break;
            case ArcadeReloadStep.SinkBoth:
                _arcadeLowering?.Sink();
                _shot?.PlayHandlingSound("SndHolster");
                _primary?.WeaponSoundPlayer?.SoundEventHandler("SndHolster");
                LogDiagnostic("DW_ARCADE_RELOAD step=sink");
                break;
            case ArcadeReloadStep.StartRightReload:
                ReleaseArcadeLowering();
                _arcadeReload = null;
                _preparingReload = PistolHand.MainHand;
                StartPreparedReload(holdArms: true);
                break;
            case ArcadeReloadStep.Return:
                if (swap != null && !RefreshArcadePairInPlace(reload, swap)) return;
                if (_arcadeCarry == null || _arcadeLowering?.Raise() != true) FinishArcadeLowering();
                break;
        }
    }

    // The swapped left magazine needs a freshly assembled view, rebuilt inside one Update so no unpaired frame is
    // presented or published.
    private bool RefreshArcadePairInPlace(ArcadeReload reload, InactiveMagazineReload swap)
    {
        Player player = _player!; Weapon main = _primary!.Item, offhand = _secondary!;
        ArcadeLowering? lowering = _arcadeLowering;
        _arcadeReload = null;
        _arcadeLowering = null;
        Unpair("Arcade left magazine settled; refreshing the offhand view in place.");
        TryPair(offhand);
        bool paired = _player == player && _primary?.Item == main && _secondary == offhand;
        LogDiagnostic("DW_ARCADE_RELOAD step=refresh_in_place paired=" + paired + " verified=" + swap.Verified);
        if (!paired)
        {
            if (_player != null) Unpair("Arcade in-place refresh bound another pair.");
            ResumeReloadPair(player, main, offhand, swap.Verified);
            return false;
        }
        _animation?.Reset(false);
        _arcadeReload = reload;
        _arcadeLowering = lowering != null && BindArcadeCarry() ? lowering : null;
        ResumeArcadeTurn(main, offhand);
        return true;
    }

    private void FinishArcadeLowering()
    {
        ReleaseArcadeLowering();
        _arcadeReload = null;
        LogDiagnostic("DW_RELOAD_COMPLETE usable=True arcade_in_place=True main=" + _returnMain?.Id + " offhand=" + _returnOffhand?.Id
            + " pistol_addresses_unchanged=" + ReloadAddressesMatch() + " weapon_moves=0");
        ClearReloadContext();
        SetStatus("Arcade reload complete; both pistols ready.");
    }

    private void ApplyArcadeLowering()
    {
        ArcadeLowering? lowering = _arcadeLowering;
        NativeClipRetarget? clip = _visualRig?.NativeClip;
        if (lowering == null || _handPose == null || _visualRig == null || clip == null || _offhandClip == null || _arcadeCarry == null || _player == null) return;
        Transform palm = _handPose.RightPalm;
        Vector3 nativePalm = palm.position;
        Quaternion nativePalmRotation = palm.rotation;
        _arcadeCarry.Capture(palm);
        _handPose.ApplyRetarget();
        bool visible = PlaceLeftOnHolsterCurve(clip, lowering.LeftFrame, out Vector3 grip, out Quaternion gripRotation);
        _visualRig.SetPresentationVisible(visible && !lowering.Sunk);
        _handPose.ApplyGripTarget(grip, gripRotation);
        float frame = lowering.LeftFrame;
        if (frame > 0f)
        {
            Quaternion look = _player.TargetHandsRotation;
            Vector3 target = nativePalm + look * _offhandClip.Vector("R.pos", frame);
            Quaternion rotation = look * _offhandClip.Rotation("R.rot", frame) * Quaternion.Inverse(look) * nativePalmRotation;
            _handPose.SolveRight(target, rotation, _offhandClip.Scalar("R.curl", frame));
        }
        _arcadeCarry.Follow(palm, visible);
        if (lowering.Sunk)
        {
            _handPose.CopyLeftPose(_holsterPose);
            _handPose.CopyRightPose(_arcadeRightPose);
            _holsterPoseCaptured = true;
            _arcadeSunkPosed = true;
        }
    }

    private void ObserveArcadeLeftMagazine()
    {
        InactiveMagazineReload? swap = _arcadeLeftMagazine;
        if (swap == null || _arcadeReload != null) return;
        if (swap.Submitted && _player != null) Unpair("An interrupted Arcade reload changed the left magazine; pair again.");
        if (!swap.Finished) return;
        _arcadeLeftMagazine = null;
        QuarantineUncertainArcadeSwap(swap);
        SetStatus(swap.Message);
    }

    private void BeginArcadeLeftMagazine(ArcadeReload reload, bool presented)
    {
        _arcadeLeftMagazine = new InactiveMagazineReload();
        _arcadeLeftMainId = _primary!.Item.Id.ToString();
        _arcadeLeftOffhandId = _secondary!.Id.ToString();
        LogDiagnostic("DW_ARCADE_RELOAD step=left_magazine presented=" + presented + " right_follows=" + reload.Right);
        _arcadeLeftMagazine.Begin(_player!, _primary, _secondary, LogDiagnostic);
    }

    // An unknown inventory outcome is never retried; only this pair stays refused for the raid.
    private void QuarantineUncertainArcadeSwap(InactiveMagazineReload swap)
    {
        if (!swap.CompletionUncertain) return;
        _quarantine.Add(_arcadeLeftMainId, _arcadeLeftOffhandId);
        Logger.LogError("DW_FAILURE scope=pair main=" + _arcadeLeftMainId + " offhand=" + _arcadeLeftOffhandId + " reason=Arcade left magazine outcome unknown");
        Notify("DualWield stopped this pistol pair for the rest of the raid after an error; other pistols can still be paired.");
    }

    private void CancelArcadeReload(string reason)
    {
        if (_arcadeReload != null && _arcadeReload.Cancel())
            LogDiagnostic("DW_ARCADE_RELOAD step=cancelled_while_left_settles reason=" + reason);
        _arcadeReload = null;
        _arcadeTurn.Forget();
        ReleaseArcadeLowering();
        _arcadeLeftMagazine?.Interrupt(reason);
        ReleaseArcadeHold();
    }
}
