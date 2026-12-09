using DualWieldLab;
using Mono.Cecil;

// Arcade tactical devices: the pure rules reproduce EFT's translator for each pistol's own devices, and
// the compiled routing sends them through the native SetLightsState without any inventory call.
internal static class TacticalSyncChecks
{
    private static TacticalDevice Dev(bool active, int mode = 0, int modes = 3) => new TacticalDevice { Active = active, Mode = mode, ModesCount = modes };

    internal static void Run(Action<string, bool> check, AssemblyDefinition plugin)
    {
        // Press mode: a light on / laser off right pistol and a laser-off left pistol flip per device.
        var right = new[] { Dev(true, 1), Dev(false, 2) };
        var left = new[] { Dev(false, 1) };
        bool rc = TacticalSync.Apply(TacticalAction.Toggle, true, right, 2);
        bool lc = TacticalSync.Apply(TacticalAction.Toggle, true, left, 1);
        check("Tactical press mode: each device of each pistol flips on its own and keeps its mode",
            rc && lc && !right[0].Active && right[1].Active && left[0].Active && right[0].Mode == 1 && right[1].Mode == 2 && left[0].Mode == 1);

        // Hold mode: press turns everything on, a second press with everything on does nothing, release turns it off.
        var pair = new[] { Dev(true), Dev(false) };
        bool first = TacticalSync.Apply(TacticalAction.Toggle, false, pair, 2);
        bool again = TacticalSync.Apply(TacticalAction.Toggle, false, pair, 2);
        bool released = TacticalSync.Apply(TacticalAction.Release, false, pair, 2);
        check("Tactical hold mode: press turns all on, a repeated press is a no-op, release turns all off",
            first && !again && released && !pair[0].Active && !pair[1].Active);

        // Next wraps per device by its own mode count; a template without modes only counts up.
        var modes = new[] { Dev(true, 2, 3), Dev(true, 0, 2), Dev(true, 4, 0) };
        TacticalSync.Apply(TacticalAction.Next, true, modes, 3);
        check("Tactical next wraps each device by its own mode count", modes[0].Mode == 0 && modes[1].Mode == 1 && modes[2].Mode == 5);

        var pressRelease = new[] { Dev(true) };
        var idle = new[] { Dev(false) };
        var single = new[] { Dev(true, 0, 1) };
        var none = new TacticalDevice[0];
        check("Tactical no-ops: no release in press mode, release with nothing on, next on a single-mode device and a pistol without devices change nothing",
            !TacticalSync.Apply(TacticalAction.Release, true, pressRelease, 1) && pressRelease[0].Active
            && !TacticalSync.Apply(TacticalAction.Release, false, idle, 1)
            && !TacticalSync.Apply(TacticalAction.Next, true, single, 1) && single[0].Mode == 0
            && !TacticalSync.Apply(TacticalAction.Toggle, true, none, 0) && !TacticalSync.Apply(TacticalAction.Toggle, false, none, 0)
            && !TacticalSync.Apply(TacticalAction.Next, true, none, 0) && !TacticalSync.Apply(TacticalAction.Release, false, none, 0));

        // The pistols are independent: acting on one never reads or writes the other.
        var a = new[] { Dev(true) }; var b = new[] { Dev(false) };
        TacticalSync.Apply(TacticalAction.Release, false, a, 1);
        check("Acting on one pistol leaves the other pistol's devices alone", !a[0].Active && !b[0].Active && b[0].Mode == 0);

        IEnumerable<TypeDefinition> All(IEnumerable<TypeDefinition> ts) => ts.SelectMany(t => new[] { t }.Concat(All(t.NestedTypes)));
        var pt = All(plugin.MainModule.Types).ToDictionary(t => t.FullName);
        IEnumerable<MethodReference> Calls(MethodDefinition m) => m.HasBody ? m.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>() : [];
        MethodDefinition M(TypeDefinition t, string name) => t.Methods.Single(m => m.Name == name);
        var runtime = pt["DualWieldLab.RuntimePlugin"];
        var context = pt["DualWieldLab.OffhandShotContext"];
        check("Left tactical toggling makes no inventory or item-factory call",
            !new[] { M(runtime, "ApplyLeftTactical"), M(context, "TrySetLights"), M(pt["DualWieldLab.TacticalDevices"], "TryCompute") }
                .SelectMany(Calls).Any(c => c.DeclaringType.Name is "InventoryController" or "ItemFactory" || c.Name.Contains("Transaction") || c.Name.Contains("Move")));
    }
}
