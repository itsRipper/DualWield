using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;

namespace DualWieldLab;

internal enum ControlScheme { Classic, Arcade }

internal sealed class DualWieldSettings
{
    internal const string LegacyConfigFile = "local.dualwieldlab.glock17.cfg";
    internal static readonly IReadOnlyDictionary<string, string> RenamedKeys = new Dictionary<string, string>
    {
        ["Development/Enabled"] = "General/Enabled",
        ["Diagnostics/Enabled"] = "",
    };

    internal ConfigEntry<bool> Enabled { get; }
    internal ConfigEntry<bool> AutoPair { get; }
    internal ConfigEntry<string> OffhandId { get; }
    internal ConfigEntry<KeyboardShortcut> PairShortcut { get; }
    internal ConfigEntry<KeyboardShortcut> ReloadOffhand { get; }
    internal ConfigEntry<KeyboardShortcut> ModeOffhand { get; }
    internal ConfigEntry<KeyCode> LeftModifier { get; }
    internal ConfigEntry<bool> ReadyAim { get; }
    internal ConfigEntry<ControlScheme> ControlMode { get; }
    internal ConfigEntry<float> ArcadeZoom { get; }
    internal ConfigEntry<float> ArcadeFocusSeparation { get; }
    internal ConfigEntry<float> ArcadeFocusForward { get; }
    internal ConfigEntry<float> ArcadeFocusHeight { get; }
    internal ConfigEntry<bool> Diagnostics { get; }

    internal DualWieldSettings(ConfigFile config)
    {
        Enabled = config.Bind("General", "Enabled", true, "Master switch. False disables dual wielding without uninstalling.");
        AutoPair = config.Bind("Pair", "AutoPairFromHolsters", true, "Pair automatically when the pistol in HOLSTER is drawn while HOLSTERLEFT also holds a compatible pistol. Alt+V still unpairs (until the next weapon change) and pairs manually.");
        OffhandId = config.Bind("Pair", "OffhandItemId", "", "Item id of a backpack pistol to pair with when the left holster is empty. Empty: the only compatible backpack pistol, if there is exactly one.");
        PairShortcut = config.Bind("Input", "PairShortcut", new KeyboardShortcut(KeyCode.V, KeyCode.LeftAlt), "Pair/unpair. Choose a chord separate from Shoot/Aim; commands on the pairing frame are consumed except trigger releases.");
        ReloadOffhand = config.Bind("Input", "ReloadOffhand", new KeyboardShortcut(KeyCode.R, KeyCode.LeftAlt), "Reload the left pistol.");
        ModeOffhand = config.Bind("Input", "ChangeOffhandMode", new KeyboardShortcut(KeyCode.B, KeyCode.LeftAlt), "Cycle the left pistol's fire modes. The right pistol's fire mode stays on EFT's own binding.");
        LeftModifier = config.Bind("Input", "LeftHandModifier", KeyCode.Mouse4, "Hold while using an EFT weapon action to send it to the left pistol: reload, fire mode, fire-mode check, magazine check, chamber check / malfunction clear, examine. EFT's own bindings decide the action (by default R, B, Alt+B, Alt+T, Shift+T, L), so rebinding them in EFT carries over. While paired and held, the key's own EFT binding and right-only weapon actions are suppressed. Mouse4 is the side mouse button, Mouse3 the other one. None disables.");
        ReadyAim = config.Bind("Pose", "UseAimingReadyStance", true, "Paired aiming-ready stance. False uses the wider hip stance. Aim never changes the stance while paired; sprinting lowers it.");
        ControlMode = config.Bind("Controls", "Mode", ControlScheme.Classic, "Classic: the left mouse button fires the right pistol, the right mouse button the left pistol, and each pistol reloads on its own. Arcade: the left mouse button fires both pistols in turn (held, full-auto pistols keep alternating), the right mouse button focuses (both pistols settle side by side in front of you, calmer sway, slight zoom), T toggles the tactical devices of both pistols (Mouse4+T the left pistol's), and R reloads both pistols in one action.");
        ArcadeZoom = config.Bind("Controls", "ArcadeZoomDegrees", 4f, new ConfigDescription("Arcade Mode: how many degrees the focus (right mouse button) narrows the field of view. 0 turns the narrowing off.", new AcceptableValueRange<float>(0f, ArcadeZoomState.MaxDegrees)));
        ArcadeFocusSeparation = config.Bind("Controls", "ArcadeFocusGapMeters", ArcadeFocus.DefaultSeparation, new ConfigDescription("Arcade Mode: distance in metres between the two sight lines while focusing (right mouse button). Focus draws both pistols in toward the centre; smaller brings them closer together. The gap never closes below what the hands and pistols need (measured from their geometry).", new AcceptableValueRange<float>(ArcadeFocus.MinSeparation, ArcadeFocus.MaxSeparation)));
        ArcadeFocusForward = config.Bind("Controls", "ArcadeFocusForwardMeters", 0f, new ConfigDescription("Arcade Mode: how far in metres the focused pistols are moved forward (positive) or back (negative) from the focus aiming pose (the pistols already push forward from the hip). The arms are never stretched beyond their reach.", new AcceptableValueRange<float>(-ArcadeFocus.MaxForward, ArcadeFocus.MaxForward)));
        ArcadeFocusHeight = config.Bind("Controls", "ArcadeFocusHeightMeters", 0f, new ConfigDescription("Arcade Mode: how far in metres the focused pistols are raised (positive) or lowered (negative) from the focus aiming pose (the pistols already rise from the hip). Both sight lines are always level.", new AcceptableValueRange<float>(-ArcadeFocus.MaxHeight, ArcadeFocus.MaxHeight)));
        Diagnostics = config.Bind("Diagnostics", "Enabled", false, "Write per-shot, pose and reload diagnostics (DW_* lines) to the BepInEx log. Warnings and errors are always logged.");
    }
}
