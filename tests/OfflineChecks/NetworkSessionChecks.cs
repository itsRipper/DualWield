using DualWieldLab;

// Whether the pair-time network guard fires, driven with realistic BepInEx plugin lists: standalone
// SPT must never be treated as a Fika raid because of an unrelated "fika"-named plugin.
internal static class NetworkSessionChecks
{
    private static readonly string[] Standalone =
        { "itsripper.dualwield", "itsripper.dualwield.dualholster", "com.SPT.core", "com.SPT.custom" };
    private static readonly string[] WithUnrelatedFikaNamedPlugins =
        Standalone.Concat(new[] { "com.example.questing.fikasync", "fika.compat.example" }).ToArray();
    private static readonly string[] FikaClient = Standalone.Append("com.fika.core").ToArray();
    private static readonly string[] FikaHeadlessHost = FikaClient.Append("com.fika.headless").ToArray();

    private static bool Fika(string[] plugins) => NetworkSessionPolicy.IsFikaLoaded(plugins.Contains);

    private static string? Refusal(string[] plugins, bool hideout, bool ready)
        => NetworkSessionPolicy.PairRefusal(Fika(plugins), hideout, ready);

    internal static void Run(Action<string, bool> check)
    {
        check("Pairing guard: standalone hideout range pairs", Refusal(Standalone, hideout: true, ready: false) == null);
        check("Pairing guard: standalone raid pairs", Refusal(Standalone, hideout: false, ready: false) == null);
        check("Pairing guard: standalone raid pairs although other mods' Fika add-ons are loaded",
            !Fika(WithUnrelatedFikaNamedPlugins) && Refusal(WithUnrelatedFikaNamedPlugins, hideout: false, ready: false) == null);
        check("Pairing guard: standalone hideout pairs with other mods' Fika add-ons loaded",
            Refusal(WithUnrelatedFikaNamedPlugins, hideout: true, ready: false) == null);
        check("Pairing guard: Fika client and host with the integration ready pair in a raid",
            Refusal(FikaClient, hideout: false, ready: true) == null && Refusal(FikaHeadlessHost, hideout: false, ready: true) == null);
        check("Pairing guard: a Fika raid without a working integration refuses the pair",
            Refusal(FikaClient, hideout: false, ready: false) != null && Refusal(FikaHeadlessHost, hideout: false, ready: false) != null);
        check("Pairing guard: the refusal names the missing integration and the log",
            Refusal(FikaClient, hideout: false, ready: false)!.Contains("Fika integration is not running") && Refusal(FikaClient, hideout: false, ready: false)!.Contains("LogOutput.log"));
        check("Pairing guard: the hideout range pairs under Fika without the integration (not a network session)",
            Refusal(FikaClient, hideout: true, ready: false) == null);
        check("Pairing guard: Fika is recognised only by the exact, case-sensitive Fika.Core GUID",
            !Fika(new[] { "COM.FIKA.CORE", "com.fika.core.extra", "com.fika.headless" }) && NetworkSessionPolicy.FikaCoreGuid == "com.fika.core");

        RunRelay(check);
    }

    // A four-player raid on a host: clients 1 and 3 run DualWield, client 2 does not (it never sends
    // a DualWield packet, so it is never announced). Peers without DualWield must never receive
    // DualWield state, or they cannot interact or extract once a left pistol is used.
    private static void RunRelay(Action<string, bool> check)
    {
        const int Host = -1;
        var relay = new PeerRelay();
        var to = new List<int>();
        bool Reaches(int sender, int peer) { relay.Recipients(sender, to); return to.Contains(peer); }

        relay.Recipients(Host, to);
        check("Relay: before any peer announced, the host's own state goes nowhere", to.Count == 0);
        bool announcedOnce = relay.Announce(1) && !relay.Announce(1) && relay.Count == 1;
        relay.Recipients(1, to);
        check("Relay: a client's request announces it once, and its shot is not sent back to it while it is the only announced peer", announcedOnce && to.Count == 0);
        relay.Announce(3);
        check("Relay: the shot of client 1 reaches client 3 and never the peer without DualWield",
            Reaches(1, 3) && !Reaches(1, 1) && !Reaches(1, 2));
        check("Relay: the host's own state reaches both DualWield clients, not client 2", Reaches(Host, 1) && Reaches(Host, 3) && !Reaches(Host, 2));
        relay.Forget(3);
        bool disconnectedIsSilent = !Reaches(1, 3) && !Reaches(Host, 3) && relay.Count == 1;
        relay.Announce(4); // client 3 reconnected under a new connection id
        check("Relay: a disconnected peer receives nothing until it reconnects and is announced again by its new request",
            disconnectedIsSilent && Reaches(1, 4) && Reaches(Host, 4) && !Reaches(4, 4));
        relay.Clear();
        check("Relay: a new raid starts with no announced peers", relay.Count == 0 && !Reaches(Host, 1));
    }
}
