namespace DualWieldLab;

internal struct ArcadeReloadSide
{
    internal bool Malfunction;
    internal bool Full;
    internal bool Reloadable;
    internal int Rounds;
}

internal readonly struct ArcadeReloadPlan
{
    internal const string BothFull = "Both pistols are fully loaded.";
    internal const string NoSpare = "No loaded spare magazine for either pistol.";
    internal const string Malfunction = "Clear the malfunction first: press EFT's examine (L), then its chamber check (Shift+T).";

    internal readonly bool Left, Right;
    internal readonly string? Refusal;

    private ArcadeReloadPlan(bool left, bool right, string? refusal) { Left = left; Right = right; Refusal = refusal; }

    // onlyOneSpare: the emptier pistol takes the only spare magazine (the right on a tie), so the second reload never
    // fails halfway.
    internal static ArcadeReloadPlan Decide(ArcadeReloadSide left, ArcadeReloadSide right, bool onlyOneSpare)
    {
        bool l = !left.Malfunction && !left.Full && left.Reloadable;
        bool r = !right.Malfunction && !right.Full && right.Reloadable;
        if (l && r && onlyOneSpare) { if (left.Rounds < right.Rounds) r = false; else l = false; }
        if (l || r) return new ArcadeReloadPlan(l, r, null);
        string refusal = left.Full && right.Full ? BothFull
            : (left.Malfunction && !left.Full) || (right.Malfunction && !right.Full) ? Malfunction : NoSpare;
        return new ArcadeReloadPlan(false, false, refusal);
    }
}

internal enum ArcadeReloadStep { None, StartLeftMagazine, SinkBoth, StartRightReload, Return }

// The left magazine swap (an inventory transaction) settles completely before EFT's native right reload is requested,
// so the two never overlap.
internal sealed class ArcadeReload
{
    internal enum Phase { Lowering, LeftMagazine, Sinking, RightReload, Returning, Cancelled }

    internal ArcadeReload(ArcadeReloadPlan plan, bool presented = false) { Left = plan.Left; Right = plan.Right; Presented = presented; }

    internal bool Left { get; }
    internal bool Right { get; }
    internal bool Presented { get; }
    internal Phase State { get; private set; } = Phase.Lowering;

    internal ArcadeReloadStep Lowered()
    {
        if (State != Phase.Lowering) return ArcadeReloadStep.None;
        if (Left) { State = Phase.LeftMagazine; return ArcadeReloadStep.StartLeftMagazine; }
        return Right ? ToRight() : ToReturn();
    }

    internal ArcadeReloadStep LeftSettled()
    {
        if (State != Phase.LeftMagazine) return ArcadeReloadStep.None;
        return Right ? ToRight() : ToReturn();
    }

    internal ArcadeReloadStep Sunk()
    {
        if (State != Phase.Sinking) return ArcadeReloadStep.None;
        State = Phase.RightReload;
        return ArcadeReloadStep.StartRightReload;
    }

    private ArcadeReloadStep ToRight()
    {
        if (Presented) { State = Phase.Sinking; return ArcadeReloadStep.SinkBoth; }
        State = Phase.RightReload;
        return ArcadeReloadStep.StartRightReload;
    }

    private ArcadeReloadStep ToReturn() { State = Phase.Returning; return ArcadeReloadStep.Return; }

    internal bool Cancel()
    {
        bool settling = State == Phase.LeftMagazine;
        State = Phase.Cancelled;
        return settling;
    }
}
