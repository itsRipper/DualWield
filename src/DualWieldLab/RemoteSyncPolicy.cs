using System;

namespace DualWieldLab;

internal static class RemoteSyncPolicy
{
    // A state replaces the stored one unless it is an older or repeated publication of the same game process. A
    // different
    // session is a restarted owner (reconnect), which counts from 1 again; packets of one owner arrive in order.
    internal static bool Newer(in OffhandSnapshot incoming, in OffhandSnapshot stored)
        => incoming.Session != stored.Session || incoming.Sequence == 0 || incoming.Sequence > stored.Sequence;

    // An incoming shot is ignored when not newer than the stored state. Otherwise it is replayed once and accepted even
    // if
    // the replay fails: its snapshot is authoritative for the rounds left.
    internal static bool AcceptShot(bool hasState, in OffhandSnapshot stored, in OffhandSnapshot incoming, Action replay, out Exception? replayError)
    {
        replayError = null;
        if (hasState && !Newer(incoming, stored)) return false;
        try { replay(); }
        catch (Exception e) { replayError = e; }
        return true;
    }

    internal static bool SameState(in OffhandSnapshot a, in OffhandSnapshot b)
        => a.Paired == b.Paired && a.WeaponId == b.WeaponId && a.FireMode == b.FireMode && a.MalfunctionState == b.MalfunctionState
            && a.ChamberAmmo == b.ChamberAmmo && a.MagazineId == b.MagazineId && a.MagazineCount == b.MagazineCount
            && Math.Abs(a.Durability - b.Durability) < .5f;

    internal static bool ShouldPublish(bool published, in OffhandSnapshot next, in OffhandSnapshot last)
    {
        if (!published) return next.Paired;
        return next.Action != OffhandAction.None || !SameState(next, last);
    }

    internal static OffhandSnapshot Kept(OffhandSnapshot sent)
    {
        sent.Action = OffhandAction.None;
        return sent;
    }

    internal readonly struct ReconcilePlan
    {
        internal readonly bool RemoveChambered;
        internal readonly int RemoveFromMagazine;
        internal readonly bool Waiting;
        internal ReconcilePlan(bool removeChambered, int removeFromMagazine, bool waiting)
        { RemoveChambered = removeChambered; RemoveFromMagazine = removeFromMagazine; Waiting = waiting; }
    }

    // While paired, left rounds change only by shots and by native operations the network layer replicates (magazine
    // swap, chambering), so only an excess over the owner's total is removed; rounds are never created.
    internal static ReconcilePlan Plan(string ownerMagazine, int ownerCount, bool ownerChambered,
        string copyMagazine, int copyCount, bool copyChambered)
    {
        if (ownerMagazine != copyMagazine) return new ReconcilePlan(false, 0, true);
        int excess = copyCount + (copyChambered ? 1 : 0) - ownerCount - (ownerChambered ? 1 : 0);
        bool chambered = excess > 0 && copyChambered && !ownerChambered;
        int fromMagazine = Math.Max(0, Math.Min(copyCount, excess - (chambered ? 1 : 0)));
        int countAfter = copyCount - fromMagazine;
        bool chamberAfter = copyChambered && !chambered;
        return new ReconcilePlan(chambered, fromMagazine, countAfter != ownerCount || chamberAfter != ownerChambered);
    }
}
