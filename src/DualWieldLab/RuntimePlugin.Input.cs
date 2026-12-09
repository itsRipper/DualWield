using System;
using System.Diagnostics;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.Animations.NewRecoil;
using EFT.InputSystem;
using UnityEngine;

namespace DualWieldLab;

public sealed partial class RuntimePlugin
{
    private static bool BeforeToggleAim(Player.FirearmController __instance)
    {
        var self = Instance;
        if (self == null || self._primary != __instance || self._player == null) return true;
        return false;
    }

    private static bool BeforeSetAim(Player.FirearmController __instance, bool value)
    {
        var self = Instance;
        if (self == null || self._primary != __instance || self._player == null) return true;
        return false;
    }

    private static bool BeforeHandsCommand(FirearmHandsInputTranslator __instance, ECommand command, ref InputNode.ETranslateResult __result)
    {
        var self = Instance;
        if (self == null || self._primary == null || self._player != __instance._player
            || !ReferenceEquals(self._primary, __instance._controller)) return true;
        bool allowed = self._settings.Enabled.Value && !self.ReloadBusy && self._ownerInputAdmitted && PairedInput.AllowsGameplay(self._input?.Owner);
        self.UpdatePrimaryTriggerSafety(allowed);
        // A double-tapped R (native quick reload) is the same paired right reload; left to the native translator it
        // would end the pair.
        if (command == ECommand.ReloadWeapon || command == ECommand.QuickReloadWeapon)
        {
            if (allowed && self._arcadeActive) self.BeginArcadeReload();
            else if (allowed) self.BeginReload(PistolHand.MainHand);
            __result = InputNode.ETranslateResult.Block;
            return false;
        }
        if (IsTwoHandedCheck(command))
        {
            if (allowed) self.BeginInspectionCommand(command);
            __result = InputNode.ETranslateResult.Block;
            return false;
        }
        if (self._arcadeActive)
        {
            if (!self.ArcadeHandsCommand(command, allowed)) return true;
            __result = InputNode.ETranslateResult.Block;
            return false;
        }
        if (command == ECommand.ToggleShooting &&(!allowed || self._primaryRequiresRelease || !(self._input?.IsShootHeld() ?? false)))
        { __result = InputNode.ETranslateResult.Block; return false; }
        if (command != ECommand.ToggleAlternativeShooting && command != ECommand.EndAlternativeShooting) return true;
        __result = InputNode.ETranslateResult.Block;
        if (!allowed) self.StopOffhandTrigger();
        if (command == ECommand.EndAlternativeShooting)
        {
            if (self._input?.IsAimHeld() ?? true) self.StopOffhandTrigger();
            else { self._trigger.Observe(allowed, false); self._shot?.ReleaseTrigger(); }
            return false;
        }
        if (command == ECommand.ToggleAlternativeShooting && self._secondary != null && self._trigger.ClaimNative(Time.frameCount, allowed,
                self._input?.IsAimHeld() ?? false, WeaponCompatibility.GetTriggerMode(self._secondary.SelectedFireMode),
                WeaponCompatibility.GetBurstShotsCount(self._secondary))) self.TryFire();
        return false;
    }

    // EFT's right fire-mode clip plays its selector click about 0.38 s in.
    private const float SelectorSoundDelay = .38f;
    private float _selectorSoundAt = -1f;

    private void PlayPendingSelectorSound()
    {
        if (_selectorSoundAt < 0f || Time.unscaledTime < _selectorSoundAt) return;
        _selectorSoundAt = -1f;
        if (_shot != null && !_shot.PlayHandlingSound("Selector")) LogDiagnostic("DW_SOUND left pistol has no Selector sound");
    }

    // A right shot pushes EFT's camera recoil through the shared shot effect, which also kicks the right hands; a left
    // shot pushes only its camera-rotation channel, scaled by the left pistol's recoil relative to the right.
    private void ApplyLeftCameraRecoil()
    {
        try
        {
            if (_player == null || _primary == null || _secondary == null
                || _player.ProceduralWeaponAnimation?.Shootingg?.CurrentRecoilEffect is not NewRecoilShotEffect effect) return;
            effect.CalculateShotRecoilPower(1f, out float rotationPower, out float positionPower);
            effect.CalculateShotRecoilRadian(out Vector2 radian);
            Vector3 native = effect.RecoilDirection;
            effect.CalculateRecoilDirection(radian, rotationPower, positionPower);
            Vector3 direction = effect.RecoilDirection * RecoilRatio(_secondary, _primary.Item);
            effect.RecoilDirection = native;
            foreach (var value in effect.ShotRecoilProcessValues)
                if (value.ProcessType == Target.CameraRotation) value.Process(direction);
        }
        catch (Exception e) { LogDiagnostic("DW_CAMERA_RECOIL skipped: " + e.Message); }
    }

    private static float RecoilRatio(Weapon left, Weapon right)
    {
        float l = left.Template.RecoilForceUp * Mathf.Max(0f, 1f + left.RecoilDelta);
        float r = right.Template.RecoilForceUp * Mathf.Max(0f, 1f + right.RecoilDelta);
        return r > 0f ? Mathf.Clamp(l / r, 0f, 3f) : 1f;
    }

    private void OnPrimaryShot()
    {
        _primaryLastShotFrame = Time.frameCount;
        if (!_arcadeActive) return;
        OnArcadeRightShot();
        _stanceShotPending = true;
    }

    private static bool IsTwoHandedCheck(ECommand command)
        => command == ECommand.CheckAmmo || command == ECommand.CheckChamber || command == ECommand.ExamineWeapon;

    private static void ObserveOwnerInput(InputNode __instance, ref float[] __1, ref ECursorResult __2)
    {
        var self = Instance;
        if (self != null && self.ReloadBusy
            && ReferenceEquals(self._serviceOwner, __instance))
        {
            self._reloadInputAdmitted = __1 != null && __2 != ECursorResult.ShowCursor;
            if (__1 == null || __2 == ECursorResult.ShowCursor)
                self.CancelReload("Native UI input interrupted automatic reload service");
        }
        if (self?._input == null || !ReferenceEquals(self._input.Owner, __instance)) return;
        self._ownerInputAdmitted = __1 != null && __2 != ECursorResult.ShowCursor;
        if (!self._ownerInputAdmitted)
        { self.StopOffhandTrigger(); self.UpdatePrimaryTriggerSafety(false); }
    }

    private static bool BeforeAutomaticUpdate(Player.FirearmController.AutomaticFireOperation __instance, ref float __0)
    {
        var self = Instance;
        if (self == null || self._primary == null || __instance.Controller != self._primary) return true;
        try
        {
            bool gameplay = self._settings.Enabled.Value && !self.ReloadBusy && self._ownerInputAdmitted && PairedInput.AllowsGameplay(self._input?.Owner);
            self.UpdatePrimaryTriggerSafety(gameplay);
            AutomaticCycle cycle = AutomaticCycleRule.Decide(gameplay, self._arcadeActive && self._arcadeRightShot,
                self._input?.IsShootHeld() ?? false, self._primaryRequiresRelease, __instance.float_7 % __instance.ShotsTime / __instance.ShotsTime);
            if (cycle == AutomaticCycle.Cut)
            {
                self.StopPrimaryTrigger();
                __instance.SwitchToIdling();
                return false;
            }
            if (cycle == AutomaticCycle.Finish) self.StopPrimaryTrigger();
            double interval = Math.Min(__instance.ShotsTime, PairPolicy.ShotInterval(WeaponCompatibility.GetShotRate(self._primary.Item)));
            __0 = PistolMechanics.BoundedNativeStep(__0, interval,
                self._primaryLastShotFrame == Time.frameCount || self._primaryAutoUpdateFrame == Time.frameCount);
            self._primaryAutoUpdateFrame = Time.frameCount;
            return true;
        }
        catch (Exception e)
        {
            self.Unpair("Native automatic timing/input refused; pair removed safely.");
            self.Logger.LogError(e);
            return false;
        }
    }

    private void StopPrimaryTrigger()
    {
        if (_primary == null || _input == null || !ReferenceEquals(_input.Translator._controller, _primary)) return;
        if (_primary.IsTriggerPressed) _primary.SetTriggerPressed(false);
        if (_primary.IsTriggerPressed) _primary.IsTriggerPressed = false;
        _input.Translator._firearmTriggerPressed = false;
    }

    private void UpdatePrimaryTriggerSafety(bool gameplay)
    {
        if (_primary == null || _input == null) return;
        bool held = _input.IsShootHeld();
        if (_primaryMode != _primary.Item.SelectedFireMode)
        { _primaryMode = _primary.Item.SelectedFireMode; _primaryRequiresRelease = true; StopPrimaryTrigger(); }
        if (!gameplay || !held)
        { StopPrimaryTrigger(); _primaryRequiresRelease = !gameplay; }
    }

    private void StopOffhandTrigger()
    {
        _trigger.CancelHold();
        _shot?.ReleaseTrigger();
    }

    private static bool BeforeOwnerCommand(PlayerOwner __instance, ECommand command, ref InputNode.ETranslateResult __result)
    {
        var self = Instance;
        if (self == null || !self._settings.Enabled.Value || __instance.Player == null || !__instance.Player.IsYourPlayer) return true;
        bool modeShortcut = self.ModeShortcutDown();
        if (command == ECommand.ChangeWeaponMode || command == ECommand.ForceAutoWeaponMode || command == ECommand.CheckFireMode)
            self.LogDiagnostic("DW_MODE_INPUT command=" + command + " left_modifier=" + self.LeftModifierActive() + " left_shortcut=" + modeShortcut
                + " paired=" + (self._player != null));
        bool shortcut = self._settings.PairShortcut.Value.IsDown() || (self._player != null && self._settings.ReloadOffhand.Value.IsDown());
        if (self._player != null && self.LeftModifierActive() && PairedInput.AllowsGameplay(__instance))
        {
            LeftCommand left = LeftCommandFor(command, self._arcadeActive);
            if (left != LeftCommand.Pass)
            {
                if (left != LeftCommand.Block) self.RouteLeftCommand(left);
                __result = InputNode.ETranslateResult.Block;
                return false;
            }
        }
        if (self.ReloadBusy && self._serviceOwner == __instance)
        {
            if (self._settings.PairShortcut.Value.IsDown() || IsServiceItemAction(command))
            {
                if (self._settings.PairShortcut.Value.IsDown())
                {
                    if (self.BeginShortcut(__instance))
                    {
                        self.CancelReload("Manual unpair during reload service");
                        if (self._offhandReload != null && self._player != null) self.Unpair("Manual unpair during native offhand transaction");
                    }
                    __result = InputNode.ETranslateResult.Block;
                    return false;
                }
                self.CancelReload("Manual weapon action (" + command + ") interrupted automatic reload service");
                if (!self._settings.PairShortcut.Value.IsDown()) return true;
            }
            if (command == ECommand.ToggleShooting || command == ECommand.ToggleAlternativeShooting
                || command == ECommand.ReloadWeapon || command == ECommand.QuickReloadWeapon
                || command == ECommand.ChangeWeaponMode || command == ECommand.ForceAutoWeaponMode)
            { __result = InputNode.ETranslateResult.Block; return false; }
        }
        if (modeShortcut && PairedInput.AllowsGameplay(__instance))
        {
            self.HandleShortcut(__instance);
            // Alt+B is also the native right CheckFireMode chord: only the left selector moves.
            if (command == ECommand.ChangeWeaponMode || command == ECommand.ForceAutoWeaponMode || command == ECommand.CheckFireMode)
            { __result = InputNode.ETranslateResult.Block; return false; }
        }
        if (!shortcut && (self._pairBarrierOwner != __instance || !self._pairBarrier.Blocks(Time.frameCount))) return true;
        if (!PairedInput.AllowsGameplay(__instance)) return true;
        if (shortcut) self.HandleShortcut(__instance);
        if (command == ECommand.EndShooting || command == ECommand.EndAlternativeShooting) return true;
        __result = InputNode.ETranslateResult.Block;
        return false;
    }

    private static void AfterInputDelivery(InputManager __instance)
    {
        var self = Instance;
        if (self != null && self._pairBarrierManager == __instance) self._pairBarrier.Delivered();
    }

    private bool BeginShortcut(PlayerOwner owner)
    {
        if (!(owner.InputTree is InputTree tree) || !_pairBarrier.Begin(Time.frameCount)) return false;
        _pairBarrierOwner = owner;
        _pairBarrierManager = tree.InputManager;
        return true;
    }

    private void HandleShortcut(PlayerOwner owner)
    {
        if (_settings.PairShortcut.Value.IsDown())
        {
            if (_reloadService?.Active == true) { if (BeginShortcut(owner)) CancelReload("Manual unpair during reload service"); }
            else TogglePairOnce(owner);
        }
        else if (_player != null && _settings.ReloadOffhand.Value.IsDown())
        { if (BeginShortcut(owner)) BeginReload(PistolHand.Offhand); }
        else if (ModeShortcutDown()) ChangeOffhandModeOnce();
    }

    private bool ModeShortcutDown() => _player != null && _settings.ModeOffhand.Value.IsDown() && !LeftModifierActive();

    private void ChangeOffhandModeOnce()
    {
        if (_player != null && _modeShortcutFrame != Time.frameCount)
        {
            _modeShortcutFrame = Time.frameCount;
            if (!_ownerInputAdmitted) { SetStatus("Left selector blocked by native UI input."); return; }
            if (_trigger.Holding || _shot?.IsTriggerPressed == true)
            { Notify("Release the left trigger to change its fire mode."); return; }
            if (_primary != null && _secondary != null)
            {
                try
                {
                    if (ReloadBusy) { Notify("Finish the current action before changing the left fire mode."); return; }
                    if (_handPose?.CanChangeOffhandSelector == false)
                    { Notify("The left fire mode cannot change while its slide is locked back."); return; }
                    if (_shot == null || _shot.NativeActionActive) { Notify("Finish the current action before changing the left fire mode."); return; }
                    bool changed = OffhandFireMode.TryCycle(_player, _primary, _secondary, _shot.ChangeFireModeNative, out string feedback);
                    // A change shows in EFT's fire-mode display; only a refusal needs a message. The selector click is
                    // an animation
                    // event of the native clip, which the offhand context does not receive outside native operations.
                    if (changed)
                    {
                        LogDiagnostic("DW_LEFT_MODE mode=" + _secondary.SelectedFireMode + " right_mode=" + _primary.Item.SelectedFireMode);
                        _handPose?.BeginOffhandSelector();
                        _selectorSoundAt = Time.unscaledTime + SelectorSoundDelay;
                        PublishOffhandAction(OffhandAction.FireModeChange);
                    }
                    else Notify(feedback);
                }
                catch (Exception e)
                { Unpair("Native selector changed unexpectedly; pair removed without retry."); Logger.LogError(e); }
            }
        }
    }

    private void CheckOffhandFireMode()
    {
        if (_player == null || _primary == null || _secondary == null || _shot == null) return;
        if (!_ownerInputAdmitted || ReloadBusy || _shot.NativeActionActive || _trigger.Holding || _shot.IsTriggerPressed)
        { _shot.ShowNativeFireMode(); return; }
        OffhandShotContext.NativeCheckResult result;
        try { result = _shot.TryNativeCheck(OffhandShotContext.NativeCheck.FireMode); }
        catch (Exception e) { Logger.LogError("Native left fire-mode check failed: " + e); result = OffhandShotContext.NativeCheckResult.Refused; }
        bool started = result == OffhandShotContext.NativeCheckResult.Started;
        _handPose?.OwnNativeAction(started);
        if (!started) _shot.ShowNativeFireMode();
        LogDiagnostic("DW_LEFT_MODE_CHECK result=" + result + " mode=" + _secondary.SelectedFireMode + " operation=" + _shot.NativeOperationName);
    }

    private enum LeftCommand { Pass, Block, Reload, Mode, CheckMode, Magazine, Chamber, Examine, TacticalToggle, TacticalNext, TacticalRelease }

    private static LeftCommand LeftCommandFor(ECommand command, bool arcade) => command switch
    {
        ECommand.ReloadWeapon or ECommand.QuickReloadWeapon => LeftCommand.Reload,
        ECommand.ChangeWeaponMode => LeftCommand.Mode,
        ECommand.CheckFireMode => LeftCommand.CheckMode,
        ECommand.CheckAmmo => LeftCommand.Magazine,
        ECommand.CheckChamber => LeftCommand.Chamber,
        ECommand.ExamineWeapon => LeftCommand.Examine,
        ECommand.ToggleTacticalDevice when arcade => LeftCommand.TacticalToggle,
        ECommand.NextTacticalDevice when arcade => LeftCommand.TacticalNext,
        ECommand.ReleaseTactical when arcade => LeftCommand.TacticalRelease,
        ECommand.ForceAutoWeaponMode or ECommand.NextMagazine or ECommand.PreviousMagazine
            or ECommand.UnloadMagazine or ECommand.ChamberUnload or ECommand.FoldStock or ECommand.ToggleLockMode
            or ECommand.TogglePinMode or ECommand.LeftStanceToggle or ECommand.SetLeftStance => LeftCommand.Block,
        _ => LeftCommand.Pass,
    };

    // Held now, or released moments ago: a native Release-type binding (R reloads on release)
    // still belongs to the left pistol when the modifier is let go first.
    private bool LeftModifierActive()
    {
        KeyCode key = _settings.LeftModifier.Value;
        if (key == KeyCode.None) return false;
        if (Input.GetKey(key)) { _leftModifierHeldAt = Time.unscaledTime; return true; }
        return _leftModifierHeldAt >= 0f && Time.unscaledTime - _leftModifierHeldAt < .25f;
    }

    private void RouteLeftCommand(LeftCommand command)
    {
        if (_leftCommandFrame == Time.frameCount || _player == null) return;
        _leftCommandFrame = Time.frameCount;
        switch (command)
        {
            case LeftCommand.Reload: BeginReload(PistolHand.Offhand); break;
            case LeftCommand.Mode: ChangeOffhandModeOnce(); break;
            case LeftCommand.CheckMode: CheckOffhandFireMode(); break;
            case LeftCommand.Magazine: BeginOffhandService(OffhandShotContext.NativeCheck.Magazine); break;
            case LeftCommand.Chamber: BeginOffhandService(OffhandShotContext.NativeCheck.Chamber); break;
            case LeftCommand.Examine:
                if (_arcadeActive) BeginArcadeExamine(leftOnly: true);
                else BeginOffhandService(OffhandShotContext.NativeCheck.Examine);
                break;
            case LeftCommand.TacticalToggle: QueueLeftTactical(TacticalAction.Toggle); break;
            case LeftCommand.TacticalNext: QueueLeftTactical(TacticalAction.Next); break;
            case LeftCommand.TacticalRelease: QueueLeftTactical(TacticalAction.Release); break;
        }
    }

    private static bool IsWeaponSwitchCommand(ECommand command) => command == ECommand.SelectFirstPrimaryWeapon
        || command == ECommand.SelectSecondPrimaryWeapon || command == ECommand.SelectSecondaryWeapon
        || command == ECommand.QuickSelectSecondaryWeapon || command == ECommand.SelectKnife || command == ECommand.QuickKnifeKick;

    // EFT sends TryHighThrow/TryLowThrow for its throw keys (Shoot/Aim by default) whatever is in
    // the hands; only a grenade in hand acts on them, so they never interrupt a service.
    private static bool IsServiceItemAction(ECommand command) => IsWeaponSwitchCommand(command)
        || command == ECommand.ThrowGrenade || command == ECommand.PressThrowGrenade
        || command == ECommand.PressSlot0 || command == ECommand.PressSlot4 || command == ECommand.PressSlot5
        || command == ECommand.PressSlot6 || command == ECommand.PressSlot7 || command == ECommand.PressSlot8 || command == ECommand.PressSlot9
        || command == ECommand.SelectFastSlot0 || command == ECommand.SelectFastSlot4 || command == ECommand.SelectFastSlot5
        || command == ECommand.SelectFastSlot6 || command == ECommand.SelectFastSlot7 || command == ECommand.SelectFastSlot8 || command == ECommand.SelectFastSlot9;

    private PlayerOwner? ShortcutOwner()
    {
        if (_input != null) return _input.Owner;
        if (!Singleton<GameWorld>.Instantiated) return null;
        Player player = Singleton<GameWorld>.Instance.MainPlayer;
        return player != null ? player.GetComponent<PlayerOwner>() : null;
    }

    private bool _chamberingOffhand;

    private static bool OffhandNeedsChamber(Weapon offhand, out Ammo? top)
    {
        top = null;
        if (offhand.Chambers.Length != 1 || offhand.Chambers[0].ContainedItem != null) return false;
        Magazine? magazine = offhand.GetCurrentMagazine();
        if (magazine == null || !NativeFeed.Feeds(true, magazine.Count, magazine.IsAmmoCompatible(offhand.Chambers))) return false;
        top = magazine.Cartridges.Last as Ammo;
        return top != null && !top.IsUsed;
    }

    private async void ChamberOffhand(Weapon offhand, Ammo top)
    {
        if (_player == null) return;
        InventoryController inventory = _player.InventoryController;
        _chamberingOffhand = true;
        try
        {
            var feed = Ammo.ApplyToAddress(top, offhand.Chambers[0].CreateItemAddress(), 1, inventory, simulate: true);
            if (feed.Failed || !feed.Value.CanExecute(inventory)) { SetStatus("Left pistol could not chamber: " + (feed.Failed ? feed.Error.ToString() : "not executable")); return; }
            SetStatus("Left pistol chambering.");
            var result = await inventory.TryRunNetworkTransaction(feed);
            SetStatus(result.Succeed ? "Left pistol chambered." : "Left pistol could not chamber: " + result.Error);
            if (_settings.Diagnostics.Value) Logger.LogInfo("DW_OFFHAND_CHAMBER ok=" + result.Succeed + " ammo=" + top.Id);
        }
        catch (Exception e) { SetStatus("Left pistol could not chamber."); Logger.LogWarning(e); }
        finally { _chamberingOffhand = false; }
    }

    private bool TryFire(bool? hold = null)
    {
        long inputTicks = Stopwatch.GetTimestamp();
        if (ReloadBusy || _shot == null || _player == null || _primary == null || _secondary == null) return false;
        if (_handPose?.HasSnapshot != true) { StopOffhandTrigger(); return false; }
        if (!_ownerInputAdmitted || !PairedInput.AllowsGameplay(_input?.Owner)) { StopOffhandTrigger(); return false; }
        string? stop = PairedStopReason();
        if (stop != null) { Unpair(stop); return false; }
        if (_player.IsSprintEnabled || !_primary.SuitableForHandInput || _animation == null || _animation.EnterBlend < .999f || _animation.LowerBlend > .001f)
        { SetStatus("Pistols are drawing/lowered or native hands input is unavailable; release and press again."); StopOffhandTrigger(); return false; }
        if (!WeaponCompatibility.IsSupportedMode(_secondary.SelectedFireMode)) { Unpair("Offhand fire mode changed to an unsupported mode"); return false; }
        if (_shot.NativeActionActive) { StopOffhandTrigger(); return false; }
        if (_secondary.MalfState.State != Weapon.EMalfunctionState.None)
        {
            _shot.PressMalfunctionedTrigger();
            StopOffhandTrigger();
            SetStatus("Left pistol malfunction: " + ServiceHint());
            return false;
        }
        if (_primary.CurrentOperation is Player.FirearmController.MalfunctionOperation) { StopOffhandTrigger(); return false; }
        // Native pistols chamber the top round on the first press with a loaded magazine and an empty chamber; the left
        // does
        // the same through the native feed transaction.
        if (_chamberingOffhand) { StopOffhandTrigger(); return false; }
        if (OffhandNeedsChamber(_secondary, out Ammo? top)) { ChamberOffhand(_secondary, top!); StopOffhandTrigger(); return false; }
        double rpm;
        try { rpm = WeaponCompatibility.GetShotRate(_secondary); }
        catch (Exception e) { Unpair("Invalid native firing rate: " + e.Message); Logger.LogWarning(e); return false; }
        double gameTime = Time.timeAsDouble;
        _cooldowns.TryGetValue(_secondary, out double nextTime);
        if (!PairPolicy.IsCooldownReady(gameTime, nextTime))
        {
            QueueAudit(new ShotAudit { InputTicks = inputTicks, Rpm = rpm, Cooldown = true,
                RemainingMs = (nextTime - gameTime) * 1000d });
            return false;
        }
        bool nativeStarted = false;
        try
        {
            if (!ReferenceEquals(_secondary.CurrentAddress, _secondaryAddress)
                || !ReferenceEquals(_secondary.Owner, _player.InventoryController)
                || _primary.Item.Id == _secondary.Id)
                throw new InvalidOperationException("Offhand ownership/address changed.");
            if (_primary.CurrentOperation is not Player.FirearmController.Idling && _primary.CurrentOperation is not Player.FirearmController.FireOperationBase)
                throw new InvalidOperationException("Primary is performing an incompatible operation.");
            AlignModel();
            Vector3 muzzle = _shot.CurrentFireport.position;
            Vector3 head = _player.PlayerBones.Head.position;
            if (_collisionMask == 0) throw new InvalidOperationException("EFT collision layers unavailable.");
            if (Physics.Linecast(head, muzzle, _collisionMask, QueryTriggerInteraction.Ignore))
            {
                SetStatus("Shot refused: offhand muzzle is obstructed. No ammunition consumed.");
                StopOffhandTrigger();
                return false;
            }
            int before = CountAmmo(_primary.Item);
            nativeStarted = true;
            bool primaryFiring = _primary.IsTriggerPressed;
            bool automatic = hold ?? (_trigger.Repeating && WeaponCompatibility.IsAutomaticOperation(_secondary.SelectedFireMode));
            OffhandShotResult result = _shot.FireOnce(inputTicks, _settings.Diagnostics.Value, automatic);
            if (result.Malfunction != Weapon.EMalfunctionState.None)
            {
                StopOffhandTrigger();
                Notify("Left pistol malfunction: " + ServiceHint());
                LogDiagnostic("DW_MALFUNCTION side=left state=" + result.Malfunction + " fired=" + result.Fired
                    + " native_operation=" + _shot.NativeOperationName + " offhand=" + result.OffhandBefore + "->" + result.OffhandAfter);
                if (!result.Fired) { QueueAudit(new ShotAudit { Result = result, InputTicks = inputTicks, Rpm = rpm }); return false; }
            }
            if (!result.Fired)
            {
                SetStatus("Left pistol empty: " + _settings.LeftModifier.Value + "+R (or " + _settings.ReloadOffhand.Value + ") reloads it; R reloads right.");
                StopOffhandTrigger();
                QueueAudit(new ShotAudit { Result = result, InputTicks = inputTicks, Rpm = rpm });
                return false;
            }
            int after = CountAmmo(_primary.Item);
            if (_arcadeActive) _stanceShotPending = true;
            // A native feed failure also strips the next round, which stays in the weapon until cleared.
            int stuckRound = result.Malfunction == Weapon.EMalfunctionState.Feed ? 1 : 0;
            if (!PairPolicy.IsValidShotDelta(before, after, result.OffhandBefore, result.OffhandAfter + stuckRound))
                throw new InvalidOperationException("Ammunition invariant failed. No automatic retry or refund.");
            // Unity scaled game time matches the native cooldown's progression (the Stopwatch is diagnostics only); the
            // next
            // deadline is based on the post-shot heat multiplier.
            _cooldowns[_secondary] = PairPolicy.NextShotTime(Time.timeAsDouble, WeaponCompatibility.GetShotRate(_secondary));
            if (DualWieldNetwork.HasSubscribers)
                DualWieldNetwork.PublishShot(_secondary, new OffhandShot { Position = result.ProjectileOrigin, Direction = result.ProjectileDirection,
                    AmmoTemplate = result.AmmoTemplate, Overheat = _secondary.MalfState.LastShotOverheat });
            if (_arcadeActive)
            {
                // EFT's auto-fire recoil (shot index, stable mode) holds while rounds keep coming; Arcade alternates
                // the pistols, so a left round follows about two native intervals after the last one.
                _leftAutomaticUntil = automatic ? Time.time + 3f * 60f / Mathf.Max(1f, (float)WeaponCompatibility.GetShotRate(_secondary)) : 0f;
                _offhandRecoil?.Fire(_shot.float_5 * RecoilRatio(_secondary, _primary.Item), automatic);
            }
            else _animation.Fire(_shot.float_5);
            ApplyLeftCameraRecoil();
            if (result.Malfunction == Weapon.EMalfunctionState.None) _handPose?.BeginOffhandShot(_secondary);
            SetStatus("Offhand fired using its native selected mode. Alt+V unpairs.");
            QueueAudit(new ShotAudit { Result = result, InputTicks = inputTicks, Rpm = rpm, FireMode = _secondary.SelectedFireMode.ToString(), PrimaryFiring = primaryFiring, WeaponId = _secondary.Id.ToString() });
            return true;
        }
        catch (Exception e)
        {
            if (nativeStarted && _shot?.MutationStarted == true)
            {
                if (_shot != null)
                    Logger.LogError("DW_FAILURE native_projectiles=" + _shot.LastProjectileCount + "; offhand_ammo=" + CountAmmo(_secondary!) + "; primary_ammo=" + CountAmmo(_primary!.Item));
                QuarantinePair(_primary!.Item, _secondary!, e.Message);
                Logger.LogError("Offhand native path failed; no retry or inventory rollback performed: " + e);
            }
            else
            {
                Unpair("Shot refused before native ammo transaction: " + e.Message);
                Logger.LogWarning(e);
            }
        }
        return false;
    }

    internal static int CountAmmo(Weapon weapon) => weapon.ChamberAmmoCount + weapon.GetCurrentMagazineCount();
}
