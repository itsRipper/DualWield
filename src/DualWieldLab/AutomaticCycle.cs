namespace DualWieldLab;

internal enum AutomaticCycle { Run, Finish, Cut }

internal static class AutomaticCycleRule
{
    // Finish: release the trigger and let EFT run the cycle to its end (shell 0.25, bolt catch 0.75, fire end 0.99,
    // which switches to Idling itself while the trigger is up), so the last round locks the slide back and has its
    // shell.
    // A cycle already past its fire end (EFT checks the trigger at 0.99) is cut instead: the next wrap would fire one
    // more round.
    internal const float FireEnd = .99f;

    internal static AutomaticCycle Decide(bool gameplay, bool roundOut, bool held, bool requiresRelease, float cyclePhase)
    {
        if (!gameplay) return AutomaticCycle.Cut;
        if (!(roundOut || !held || requiresRelease)) return AutomaticCycle.Run;
        return cyclePhase >= FireEnd ? AutomaticCycle.Cut : AutomaticCycle.Finish;
    }
}
