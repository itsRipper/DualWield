namespace DualWieldLab;

internal enum ExaminePlan { Mirrored, RightNative, LeftNative, RightThenLeft }

internal sealed class ArcadeExamine
{
    internal static ExaminePlan Choose(bool rightJammed, bool leftJammed)
        => rightJammed && leftJammed ? ExaminePlan.RightThenLeft
            : rightJammed ? ExaminePlan.RightNative
            : leftJammed ? ExaminePlan.LeftNative
            : ExaminePlan.Mirrored;

    internal bool LeftPending { get; private set; }

    internal void Begin(bool leftFollows) => LeftPending = leftFollows;

    internal bool TakeLeft(bool paired, bool arcade)
    {
        bool start = LeftPending && paired && arcade;
        LeftPending = false;
        return start;
    }

    internal void Cancel() => LeftPending = false;
}
