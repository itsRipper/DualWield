using EFT;
using EFT.InputSystem;

namespace DualWieldLab;

public sealed partial class RuntimePlugin
{
    private readonly TacticalDevices _leftDevices = new TacticalDevices();
    private TacticalAction? _leftTacticalPending;
    private bool _leftTacticalRightHasDevices;

    private static bool TryTacticalAction(ECommand command, out TacticalAction action)
    {
        switch (command)
        {
            case ECommand.ToggleTacticalDevice: action = TacticalAction.Toggle; return true;
            case ECommand.NextTacticalDevice: action = TacticalAction.Next; return true;
            case ECommand.ReleaseTactical: action = TacticalAction.Release; return true;
            default: action = default; return false;
        }
    }

    private void QueueLeftTactical(TacticalAction action)
    {
        if (_primary == null || _secondary == null) return;
        if (_leftTacticalPending != null) ApplyLeftTactical();
        _leftTacticalPending = action;
        _leftTacticalRightHasDevices = _leftDevices.HasDevices(_primary.Item);
    }

    private void ApplyLeftTactical()
    {
        if (_leftTacticalPending is not TacticalAction action) return;
        _leftTacticalPending = null;
        if (_secondary == null || _shot == null || _player == null) return;
        bool press = TacticalDevices.PressMode;
        if (!_leftDevices.TryCompute(_secondary, action, press, out LightsState[] states)) return;
        if (!_shot.TrySetLights(states)) return;
        // The native call set the AI flag from the left pistol alone.
        _player.AIData?.TacticalModeChange(TacticalDevices.AnyActive(_secondary) || (_primary != null && TacticalDevices.AnyActive(_primary.Item)));
        // The right pistol's own change plays EFT's click; the left has no clip, so it clicks only alone.
        if (!_leftTacticalRightHasDevices) _player.PlayTacticalSound();
        LogDiagnostic("DW_TACTICAL hand=left action=" + action + " press_mode=" + press + " devices=" + states.Length);
    }
}
