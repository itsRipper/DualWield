using System;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace DualWieldLab;

// Native inventory transactions are replicated by the network layer; what is not travels as a snapshot: rounds the left
// pistol fires (native Shot consumes
// them without an inventory operation), malfunction, heat, wear, fire mode and the fact that a second pistol is held.

public struct OffhandShot
{
    public Vector3 Position;
    public Vector3 Direction;
    public string AmmoTemplate;
    public float Overheat;
}

public static class DualWieldNetwork
{
    public static int ApiVersion => 4;

    // For network layers whose observed players do not run Player.VisualPass (Fika's ObservedPlayer has its own
    // third-person
    // pass): call these around it. Before restores the right pistol's native pose, after places the left pistol and
    // arm.
    public static void BeforeObservedPass(Player player) => RemoteDualPistols.BeforeVisualPass(player);

    public static void AfterObservedPass(Player player) => RemoteDualPistols.AfterPass(player, "observed pass");

    public static event Action<OffhandSnapshot>? LocalStateChanged;
    public static event Action<OffhandSnapshot, OffhandShot>? LocalShot;

    // Set by a network integration once its packets are registered. In a cooperative session the pair is refused
    // without
    // it: a second weapon only one machine knows would fire unseen rounds and desync every other inventory copy.
    public static bool ReplicationReady { get; set; }

    internal static Action<string>? Log;

    // The last published snapshot (without its action cue) for peers that start their raid, reconnect or ask. Sent even
    // when not paired, so a peer holding stale state from before a reconnect drops a pair that ended.
    public static OffhandSnapshot CurrentLocalState()
    {
        if (_published) return _lastPublished;
        return new OffhandSnapshot { WeaponId = "", ChamberAmmo = "", MagazineId = "", Session = SessionId, Sequence = ++_sequence };
    }

    internal static readonly int SessionId = new System.Random().Next(1, int.MaxValue);

    public static void ApplyRemoteState(Player player, OffhandSnapshot snapshot)
    {
        if (player == null || player.IsYourPlayer) return;
        try { RemoteDualPistols.ApplyState(player, snapshot); }
        catch (Exception e) { Log?.Invoke("DW_NET remote state failed for " + player.ProfileId + ": " + e); }
    }

    public static void ApplyRemoteShot(Player player, OffhandSnapshot after, OffhandShot shot)
    {
        if (player == null || player.IsYourPlayer) return;
        try { RemoteDualPistols.ApplyShot(player, after, shot); }
        catch (Exception e) { Log?.Invoke("DW_NET remote shot failed for " + player.ProfileId + ": " + e); }
    }

    public static void ForgetRemote(Player player) => RemoteDualPistols.Release(player);

    public static void ForgetAllRemote() => RemoteDualPistols.ReleaseAll();

    private static OffhandSnapshot _lastPublished;
    private static bool _published;
    private static int _sequence;

    internal static bool HasSubscribers => LocalStateChanged != null || LocalShot != null;

    internal static OffhandSnapshot Capture(Weapon? left, bool paired, OffhandAction action)
    {
        var snapshot = new OffhandSnapshot { WeaponId = "", ChamberAmmo = "", MagazineId = "", Paired = paired && left != null, Action = action, Session = SessionId };
        if (left == null) return snapshot;
        snapshot.WeaponId = left.Id.ToString();
        snapshot.FireMode = (byte)left.SelectedFireMode;
        snapshot.MalfunctionState = (byte)left.MalfState.State;
        snapshot.ChamberAmmo = left.Chambers.Length > 0 && left.Chambers[0].ContainedItem is Ammo ammo && !ammo.IsUsed ? ammo.TemplateId.ToString() : "";
        Magazine? magazine = left.GetCurrentMagazine();
        snapshot.MagazineId = magazine != null ? magazine.Id.ToString() : "";
        snapshot.MagazineCount = magazine?.Count ?? 0;
        snapshot.Durability = left.Repairable?.Durability ?? 0f;
        return snapshot;
    }

    internal static void PublishIfChanged(Weapon? left, bool paired, OffhandAction action = OffhandAction.None)
    {
        if (!HasSubscribers) return;
        OffhandSnapshot snapshot = Capture(left, paired, action);
        if (!RemoteSyncPolicy.ShouldPublish(_published, snapshot, _lastPublished)) return;
        snapshot.Sequence = ++_sequence;
        _published = true;
        _lastPublished = RemoteSyncPolicy.Kept(snapshot);
        LocalStateChanged?.Invoke(snapshot);
    }

    internal static void PublishShot(Weapon left, OffhandShot shot)
    {
        if (!HasSubscribers) return;
        OffhandSnapshot snapshot = Capture(left, paired: true, OffhandAction.None);
        snapshot.Sequence = ++_sequence;
        _lastPublished = snapshot;
        _published = true;
        LocalShot?.Invoke(snapshot, shot);
    }

    internal static void ResetLocal()
    {
        _published = false;
        _lastPublished = default;
    }

}
