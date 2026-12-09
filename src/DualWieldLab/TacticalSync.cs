namespace DualWieldLab;

internal struct TacticalDevice
{
    internal bool Active;
    internal int Mode;
    internal int ModesCount;
}

internal enum TacticalAction { Toggle, Next, Release }

internal static class TacticalSync
{
    internal static bool Apply(TacticalAction action, bool pressMode, TacticalDevice[] devices, int count)
    {
        if (count <= 0) return false;
        bool changed = false;
        switch (action)
        {
            case TacticalAction.Toggle:
                if (!pressMode && AllActive(devices, count)) return false;
                for (int i = 0; i < count; i++)
                    changed |= SetActive(ref devices[i], pressMode ? !devices[i].Active : true);
                break;
            case TacticalAction.Next:
                for (int i = 0; i < count; i++)
                {
                    int next = devices[i].Mode + 1;
                    if (devices[i].ModesCount > 0) next %= devices[i].ModesCount;
                    changed |= devices[i].Mode != next;
                    devices[i].Mode = next;
                }
                break;
            case TacticalAction.Release:
                if (pressMode) return false;
                for (int i = 0; i < count; i++) changed |= SetActive(ref devices[i], false);
                break;
        }
        return changed;
    }

    private static bool AllActive(TacticalDevice[] devices, int count)
    {
        for (int i = 0; i < count; i++) if (!devices[i].Active) return false;
        return true;
    }

    private static bool SetActive(ref TacticalDevice device, bool active)
    {
        bool changed = device.Active != active;
        device.Active = active;
        return changed;
    }
}
