using DualWieldLab;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Arcade Mode: the pure decision types (ArcadeFire, ArcadeReload, ArcadeLowering, ArcadeFocus, ArcadeZoomState)
// driven through realistic sequences, then the compiled plugin's inventory and hot-path invariants.
internal static class ArcadeChecks
{
    private const double Step = .001;

    private sealed class Pistol
    {
        internal int Rounds = 1000;
        internal bool Automatic;
        internal double Interval;
        internal bool Jammed;
        internal readonly List<double> Shots = new List<double>();
        internal ArcadeGun Gun => new ArcadeGun { Live = Rounds > 0 && !Jammed, Ready = true, Automatic = Automatic, Interval = Interval };
    }

    // 1 ms simulation of the trigger; held(t) is the physical button. The right pistol fires natively:
    // rightLatency 0 confirms the round inside the press (EFT's full-auto operation); a positive latency
    // confirms it later (semi-automatic FireOperation).
    private static List<(double T, ArcadeHand Hand)> Run(ArcadeFire fire, Pistol left, Pistol right, double seconds,
        Func<double, bool> held, double rightLatency = 0, Action<double>? at = null, List<double>? dryAt = null)
    {
        var shots = new List<(double, ArcadeHand)>();
        bool was = false; double rightDue = -1;
        for (double t = 0; t < seconds; t += Step)
        {
            at?.Invoke(t);
            bool h = held(t);
            if (h && !was) fire.Press(); else if (!h && was) fire.Release();
            was = h;
            if (rightDue >= 0 && t >= rightDue - 1e-9)
            { rightDue = -1; fire.Fired(ArcadeHand.Right, t); right.Rounds--; right.Shots.Add(t); shots.Add((t, ArcadeHand.Right)); }
            ArcadeHand hand = fire.Next(t, left.Gun, right.Gun, out bool dry);
            if (hand == ArcadeHand.None) continue;
            if (dry) { dryAt?.Add(t); continue; }
            if (hand == ArcadeHand.Left) { fire.Fired(ArcadeHand.Left, t); left.Rounds--; left.Shots.Add(t); shots.Add((t, ArcadeHand.Left)); }
            else if (rightLatency <= 0)
            { fire.Fired(ArcadeHand.Right, t); right.Rounds--; right.Shots.Add(t); shots.Add((t, ArcadeHand.Right)); }
            else rightDue = t + rightLatency;
        }
        return shots;
    }

    private static Func<double, bool> Clicks(params double[] pressed)
        => t => pressed.Any(p => t >= p - 1e-9 && t < p + .04);

    private static bool Alternates(List<(double T, ArcadeHand Hand)> shots)
        => shots.Zip(shots.Skip(1)).All(p => p.First.Hand != p.Second.Hand);

    private static bool OwnRate(Pistol p) => p.Shots.Zip(p.Shots.Skip(1)).All(s => s.Second - s.First >= p.Interval - 2 * Step);

    private static bool Rising(IEnumerable<float> v) => v.Zip(v.Skip(1)).All(p => p.Second >= p.First - 1e-5f);
    private static bool Falling(IEnumerable<float> v) => v.Zip(v.Skip(1)).All(p => p.Second <= p.First + 1e-5f);

    internal static void Run(Action<string, bool> check, AssemblyDefinition plugin, string project)
    {
        double glock = 60d / 450, auto = 60d / 600, g18c = 60d / 1200;

        // Semi-automatic alternation
        var fire = new ArcadeFire();
        Pistol l = new Pistol { Interval = glock }, r = new Pistol { Interval = glock };
        var shots = Run(fire, l, r, 1.2, Clicks(0, .3, .6, .9));
        check("Arcade semi: each click fires one pistol, alternating left, right, left, right",
            shots.Select(s => s.Hand).SequenceEqual(new[] { ArcadeHand.Left, ArcadeHand.Right, ArcadeHand.Left, ArcadeHand.Right }));
        fire = new ArcadeFire(); l = new Pistol { Interval = glock }; r = new Pistol { Interval = glock };
        shots = Run(fire, l, r, 1, t => t < 1);
        bool heldFiresOnce = shots.Count == 1 && shots[0].Hand == ArcadeHand.Left;
        fire = new ArcadeFire(); l = new Pistol { Interval = glock }; r = new Pistol { Interval = glock };
        shots = Run(fire, l, r, .5, Clicks(0, .05, .09));
        check("Arcade semi: a held trigger fires one round, and a click inside the pistol's own interval is dropped, not queued",
            heldFiresOnce && shots.Count == 2 && OwnRate(l) && OwnRate(r));

        // Full-automatic alternation
        fire = new ArcadeFire(); l = new Pistol { Interval = auto, Automatic = true }; r = new Pistol { Interval = auto, Automatic = true };
        shots = Run(fire, l, r, 1, t => t < 1);
        double minGap = shots.Zip(shots.Skip(1)).Min(p => p.Second.T - p.First.T);
        check("Arcade full-auto: a held trigger alternates the pistols for the whole burst, each at its own rate",
            Alternates(shots) && shots.Count == 20 && l.Shots.Count == 10 && r.Shots.Count == 10 && OwnRate(l) && OwnRate(r) && minGap >= auto / 2 - 2 * Step);
        fire = new ArcadeFire(); l = new Pistol { Interval = g18c, Automatic = true }; r = new Pistol { Interval = g18c, Automatic = true };
        shots = Run(fire, l, r, 1, t => t < 1, rightLatency: .016);
        check("Arcade full-auto: a right round that arrives a frame late is never pressed twice and the alternation holds",
            Alternates(shots) && OwnRate(r) && r.Shots.Count >= 15);
        fire = new ArcadeFire(); l = new Pistol { Interval = g18c, Automatic = true }; r = new Pistol { Interval = g18c, Automatic = true };
        fire.Press(); fire.Fired(fire.Next(0, l.Gun, r.Gun, out _), 0);
        ArcadeHand rightTurn = fire.Next(g18c, l.Gun, r.Gun, out _);
        fire.Refused(rightTurn);
        ArcadeHand afterRefusal = fire.Next(2 * g18c, l.Gun, r.Gun, out _);
        check("Arcade full-auto: a refused right press is not left pending and the left pistol continues alone",
            rightTurn == ArcadeHand.Right && fire.Issued == afterRefusal && afterRefusal == ArcadeHand.Left);
        fire = new ArcadeFire(); fire.Press();
        fire.Fired(fire.Next(0, l.Gun, r.Gun, out _), 0);
        fire.Next(g18c, l.Gun, r.Gun, out _);
        bool stranded = fire.Issued == ArcadeHand.Right && fire.Next(2 * g18c, l.Gun, r.Gun, out _) == ArcadeHand.None;
        fire.Refused(ArcadeHand.Right);
        check("Arcade full-auto: a right press whose round never arrives blocks the pull only until its timeout refusal",
            stranded && fire.Issued == ArcadeHand.None && fire.Next(3 * g18c, l.Gun, r.Gun, out _) == ArcadeHand.Left);

        // Cycle rule shared by Classic and Arcade: release never skips the shell or the slide lock
        bool shellAndBoltAlways = true, noExtraRound = true;
        for (int step = 0; step <= 1000; step++)
        {
            float phase = step / 1000f;
            var decision = AutomaticCycleRule.Decide(true, false, false, false, phase);
            bool finishes = decision == AutomaticCycle.Finish;
            bool shell = finishes || phase > .25f, bolt = finishes || phase > .75f;
            shellAndBoltAlways &= shell && bolt;
            noExtraRound &= decision != AutomaticCycle.Run && (finishes || phase >= AutomaticCycleRule.FireEnd);
        }
        check("Full-auto release: at any point of the last round's cycle the shell is ejected, the slide locks back and no extra round is fired",
            shellAndBoltAlways && noExtraRound);
        check("Full-auto cycle: a held trigger keeps its burst, a round already out or a released button lets EFT finish, lost gameplay input cuts the operation",
            AutomaticCycleRule.Decide(true, false, true, false, .3f) == AutomaticCycle.Run
            && AutomaticCycleRule.Decide(true, true, true, false, .1f) == AutomaticCycle.Finish
            && AutomaticCycleRule.Decide(true, false, true, true, .1f) == AutomaticCycle.Finish
            && AutomaticCycleRule.Decide(true, false, true, false, .995f) == AutomaticCycle.Run
            && AutomaticCycleRule.Decide(false, true, true, false, .1f) == AutomaticCycle.Cut
            && AutomaticCycleRule.Decide(false, false, true, false, .995f) == AutomaticCycle.Cut);

        // Left pistol loop audio ends with its last round
        fire = new ArcadeFire(); l = new Pistol { Interval = g18c, Automatic = true, Rounds = 6 }; r = new Pistol { Interval = g18c, Automatic = true };
        var loopEvaluations = new List<(double T, bool Holds)>();
        Run(fire, l, r, 1, t => t < 1, at: t => loopEvaluations.Add((t, ArcadeFire.HoldsLeftLoop(t < 1, true, l.Gun))));
        double lastLeft = l.Shots[^1];
        var hasRound = new Pistol { Interval = g18c, Automatic = true }.Gun;
        check("Arcade left loop: held until the left pistol's last round, then released although the right keeps firing",
            l.Shots.Count == 6 && loopEvaluations.Where(e => e.T <= lastLeft).All(e => e.Holds) && loopEvaluations.Where(e => e.T > lastLeft).All(e => !e.Holds)
            && r.Shots.Any(t => t > lastLeft) && !ArcadeFire.HoldsLeftLoop(false, true, hasRound) && !ArcadeFire.HoldsLeftLoop(true, false, hasRound)
            && !ArcadeFire.HoldsLeftLoop(true, true, new Pistol { Interval = g18c }.Gun)
            && !ArcadeFire.HoldsLeftLoop(true, true, new Pistol { Interval = g18c, Automatic = true, Jammed = true }.Gun));

        // Mixed fire modes and rates
        fire = new ArcadeFire(); l = new Pistol { Interval = glock }; r = new Pistol { Interval = auto, Automatic = true };
        Run(fire, l, r, 1, t => t < 1);
        bool semiOnce = l.Shots.Count == 1 && l.Shots[0] == 0 && r.Shots.Count >= 9 && OwnRate(r);
        fire = new ArcadeFire(); l = new Pistol { Interval = 60d / 450, Automatic = true }; r = new Pistol { Interval = 60d / 900, Automatic = true };
        shots = Run(fire, l, r, 2, t => t < 2);
        check("Arcade mixed: a semi pistol fires once per pull beside a full-auto one; 900 and 450 RPM pistols alternate and neither exceeds its own rate",
            semiOnce && Alternates(shots) && OwnRate(l) && OwnRate(r) && l.Shots.Count >= 14 && Math.Abs(l.Shots.Count - r.Shots.Count) <= 1);

        // Empty chambers, magazines and malfunctions
        fire = new ArcadeFire(); l = new Pistol { Interval = glock, Rounds = 0 }; r = new Pistol { Interval = glock };
        shots = Run(fire, l, r, 1.2, Clicks(0, .3, .6));
        check("Arcade empty: with the left pistol empty every click fires the right pistol", shots.Count == 3 && shots.All(s => s.Hand == ArcadeHand.Right));
        fire = new ArcadeFire(); l = new Pistol { Interval = glock, Rounds = 0 }; r = new Pistol { Interval = glock, Rounds = 0 };
        var dry = new List<double>();
        shots = Run(fire, l, r, 1, Clicks(0, .5), dryAt: dry);
        check("Arcade empty: with both pistols empty each pull gives the native empty feedback exactly once", shots.Count == 0 && dry.Count == 2);
        fire = new ArcadeFire(); l = new Pistol { Interval = auto, Automatic = true }; r = new Pistol { Interval = auto, Automatic = true, Rounds = 3 };
        Run(fire, l, r, 1, t => t < 1);
        check("Arcade empty: the right magazine running dry mid-burst leaves the left firing alone and nothing pending",
            r.Shots.Count == 3 && r.Rounds == 0 && l.Shots.Count >= 9 && fire.Issued == ArcadeHand.None);
        fire = new ArcadeFire(); l = new Pistol { Interval = auto, Automatic = true }; r = new Pistol { Interval = auto, Automatic = true };
        Run(fire, l, r, 1, t => t < 1, at: t => l.Jammed = t >= .3);
        check("Arcade malfunction: a left jam mid-burst stops the left pistol only", l.Shots.All(t => t < .3) && r.Shots.Any(t => t > .5));

        // Refusal and reset
        fire = new ArcadeFire(); l = new Pistol { Interval = glock }; r = new Pistol { Interval = glock };
        fire.Press();
        ArcadeHand first = fire.Next(0, l.Gun, r.Gun, out _);
        fire.Refused(first);
        ArcadeHand second = fire.Next(0, l.Gun, r.Gun, out _);
        fire.Fired(second, 0); fire.Release(); fire.Press();
        ArcadeHand nextPull = fire.Next(1, l.Gun, r.Gun, out _);
        check("Arcade refusal: a refused left pistol hands the same pull to the right pistol and is back for the next pull",
            first == ArcadeHand.Left && second == ArcadeHand.Right && nextPull == ArcadeHand.Left);
        fire.Reset();
        check("Arcade reset (mode change, unpair): the trigger is released and the next shot is the left pistol's",
            !fire.Pulling && fire.Turn == ArcadeHand.Left && fire.Issued == ArcadeHand.None);

        // Coordinated reload plan
        ArcadeReloadSide Side(int rounds, bool full = false, bool spare = true, bool malf = false)
            => new ArcadeReloadSide { Rounds = rounds, Full = full, Reloadable = spare, Malfunction = malf };
        var planCases = new (ArcadeReloadSide Left, ArcadeReloadSide Right, bool OnlyOneSpare, bool ExpectLeft, bool ExpectRight, string? Refusal)[]
        {
            (Side(3), Side(5), false, true, true, null),
            (Side(3, spare: false), Side(5), false, false, true, null),
            (Side(3), Side(0, malf: true), false, true, false, null),
            (Side(18, full: true), Side(5), false, false, true, null),
            (Side(18, true), Side(18, true), false, false, false, ArcadeReloadPlan.BothFull),
            (Side(1, spare: false), Side(1, spare: false), false, false, false, ArcadeReloadPlan.NoSpare),
            (Side(1, malf: true), Side(18, true), false, false, false, ArcadeReloadPlan.Malfunction),
            (Side(2), Side(9), true, true, false, null),
            (Side(9), Side(2), true, false, true, null),
            (Side(4), Side(4), true, false, true, null),
        };
        check("Arcade reload plan: spare magazines, full or malfunctioning pistols decide which side reloads or why the press is refused; one spare goes to the emptier pistol",
            planCases.All(c =>
            {
                var plan = ArcadeReloadPlan.Decide(c.Left, c.Right, c.OnlyOneSpare);
                return plan.Left == c.ExpectLeft && plan.Right == c.ExpectRight && plan.Refusal == c.Refusal;
            }));

        // Reload order: both pistols lowered in view
        ArcadeReload Presented(bool left, bool right) => new ArcadeReload(ArcadeReloadPlan.Decide(Side(3, spare: left), Side(5, spare: right), false), presented: true);
        var reload = Presented(true, true);
        var steps = new[] { reload.Lowered(), reload.Sunk(), reload.LeftSettled(), reload.Lowered(), reload.Sunk(), reload.Sunk() };
        check("Arcade reload order: left swap while lowered, then both pistols sink, then (only after the swap settled) EFT's right reload, each step once",
            steps.SequenceEqual(new[] { ArcadeReloadStep.StartLeftMagazine, ArcadeReloadStep.None, ArcadeReloadStep.SinkBoth, ArcadeReloadStep.None, ArcadeReloadStep.StartRightReload, ArcadeReloadStep.None })
            && reload.State == ArcadeReload.Phase.RightReload);
        reload = Presented(false, true);
        bool rightOnly = reload.Lowered() == ArcadeReloadStep.SinkBoth && reload.LeftSettled() == ArcadeReloadStep.None && reload.Sunk() == ArcadeReloadStep.StartRightReload;
        reload = Presented(true, false);
        check("Arcade reload order: right only sinks before EFT's reload; left only swaps and returns without sinking",
            rightOnly && reload.Lowered() == ArcadeReloadStep.StartLeftMagazine && reload.LeftSettled() == ArcadeReloadStep.Return
            && reload.Sunk() == ArcadeReloadStep.None && reload.State == ArcadeReload.Phase.Returning);
        reload = Presented(true, true); reload.Lowered(); reload.LeftSettled();
        bool cancelledWhileSinking = !reload.Cancel() && reload.Sunk() == ArcadeReloadStep.None;
        reload = Presented(true, true); reload.Lowered();
        bool mustSettle = reload.Cancel();
        check("Arcade reload interruption: a swap in flight must settle before the pair is used, and a cancelled reload hands out no further step",
            cancelledWhileSinking && mustSettle && reload.State == ArcadeReload.Phase.Cancelled
            && reload.LeftSettled() == ArcadeReloadStep.None && reload.Lowered() == ArcadeReloadStep.None);

        // Lowering presentation (hold frame 9, holster frame 14, 30 fps)
        List<(ArcadeLowering.Phase Phase, float Frame)> Play(ArcadeLowering lowering, double seconds)
        {
            var samples = new List<(ArcadeLowering.Phase, float)>();
            for (double t = 0; t < seconds; t += 1d / 60)
            { lowering.Advance(1f / 60); samples.Add((lowering.State, lowering.LeftFrame)); }
            return samples;
        }
        var low = new ArcadeLowering(9, 14, 30);
        var lowered = Play(low, 1);
        check("Arcade lowering: the pair lowers smoothly to the hold frame in 0.3 s and stays there in view",
            Rising(lowered.Select(s => s.Frame)) && lowered.Count(s => s.Phase == ArcadeLowering.Phase.Lowering) is >= 17 and <= 19
            && lowered.Last().Phase == ArcadeLowering.Phase.Held && lowered.Last().Frame == 9f && lowered.All(s => s.Frame < 14f) && !low.Sunk);
        bool sank = low.Sink();
        var sink = Play(low, 1);
        var stayed = Play(low, .5);
        check("Arcade lowering: a sunk pair continues to the holster frame and stays there for as long as the native reload takes",
            sank && Rising(sink.Select(s => s.Frame)) && low.Sunk && !low.Done && sink.Last().Phase == ArcadeLowering.Phase.Sunk
            && stayed.All(s => s.Phase == ArcadeLowering.Phase.Sunk && s.Frame == 14f));
        bool raisedFromSunk = low.Raise();
        var riseFromSunk = Play(low, 1);
        check("Arcade lowering: cancelling raises a sunk pair back to the ready pose",
            raisedFromSunk && Falling(riseFromSunk.Select(s => s.Frame)) && low.Done && low.LeftFrame == 0 && !low.Sunk);
        low = new ArcadeLowering(9, 14, 30); low.Advance(.1f);
        float partWay = low.LeftFrame;
        bool abort = low.Raise();
        var aborted = Play(low, 1);
        check("Arcade lowering: a rise part-way down starts where the pistols are (no jump) and ends raised",
            abort && partWay > 0 && partWay < 9 && aborted[0].Frame <= partWay && low.Done && !low.Raise() && !low.Sink());

        // Firing turn across a reload
        var turns = new ArcadeTurnMemory();
        object gunA = new object(), gunB = new object(), gunC = new object();
        turns.Save(ArcadeHand.Right, gunA, gunB);
        bool restored = turns.Holding && turns.Take(gunA, gunB) == ArcadeHand.Right && !turns.Holding && turns.Take(gunA, gunB) == ArcadeHand.None;
        turns.Save(ArcadeHand.Right, gunA, gunB);
        bool otherRight = turns.Take(gunC, gunB) == ArcadeHand.None;
        turns.Save(ArcadeHand.Right, gunA, gunB);
        bool otherLeft = turns.Take(gunA, gunC) == ArcadeHand.None;
        turns.Save(ArcadeHand.Right, gunA, gunB);
        bool swapped = turns.Take(gunB, gunA) == ArcadeHand.None;
        turns.Save(ArcadeHand.Right, gunA, gunB); turns.Forget();
        check("Arcade turn memory: the same pair gets its saved turn back once; a different or swapped pair, or a cancelled reload, gets none",
            restored && otherRight && otherLeft && swapped && !turns.Holding && turns.Take(gunA, gunB) == ArcadeHand.None);
        fire = new ArcadeFire(); l = new Pistol { Interval = glock }; r = new Pistol { Interval = glock };
        Run(fire, l, r, 1.2, Clicks(0, .3, .6));
        turns.Save(fire.Turn, gunA, gunB);
        fire.Reset();
        fire.Resume(turns.Take(gunA, gunB));
        shots = Run(fire, l, r, .6, Clicks(0, .3));
        check("Arcade turn lifecycle: left, right, left, then a reload with its temporary unpair, continues right, left",
            shots.Select(s => s.Hand).SequenceEqual(new[] { ArcadeHand.Right, ArcadeHand.Left }));

        // Zoom
        var zoom = new ArcadeZoomState();
        int[] changes = { zoom.Update(true, 70), zoom.Update(true, 60), zoom.Update(false, 60), zoom.Update(false, 60) };
        check("Arcade zoom: narrows once while held within its bounds and restores the starting field of view once",
            changes.SequenceEqual(new[] { 1, 0, -1, 0 }) && zoom.BaseFov == 70 && !zoom.Applied
            && ArcadeZoomState.Target(70, 8) == 62 && ArcadeZoomState.Target(50, 40) == 35 && ArcadeZoomState.Target(70, -5) == 70);

        // Focus ramp
        var focus = new ArcadeFocus();
        var ramp = new List<float>();
        for (int i = 0; i < 40; i++) { focus.Update(true, 1f / 120); ramp.Add(focus.Weight); }
        var fall = new List<float>();
        for (int i = 0; i < 40; i++) { focus.Update(false, 1f / 120); fall.Add(focus.Weight); }
        focus = new ArcadeFocus();
        for (int i = 0; i < 18; i++) focus.Update(true, 1f / 120);
        float mid = focus.Weight;
        focus.Update(false, 1f / 120);
        float afterReverse = focus.Weight;
        focus.Update(true, 1f);
        focus.Drop();
        check("Arcade focus: holding aim eases to full focus in 0.3 s, releasing eases back without a snap, reversing mid-ramp continues smoothly, unpair drops at once",
            Math.Abs(ramp[34] - 1f) < .02f && ramp[^1] == 1f && Rising(ramp) && fall[0] > .95f && Falling(fall) && fall[^1] == 0f
            && mid > .2f && mid < .8f && Math.Abs(afterReverse - mid) < .06f && focus.Weight == 0f);

        // Fika: an Arcade session as the left pistol's replication sees it
        var owner = new List<OffhandSnapshot>();
        OffhandSnapshot last = default; bool published = false; int seq = 0;
        void Publish(bool paired, string magazine, int count, bool chambered)
        {
            var next = new OffhandSnapshot { WeaponId = "left", Paired = paired, MagazineId = magazine, MagazineCount = count, ChamberAmmo = chambered ? "9x19" : "", Durability = 100f, Session = 1 };
            if (!RemoteSyncPolicy.ShouldPublish(published, next, last)) return;
            next.Sequence = ++seq; owner.Add(next); last = RemoteSyncPolicy.Kept(next); published = true;
        }
        int leftRounds = 6;
        Publish(true, "m1", leftRounds, true);
        foreach (var hand in new[] { ArcadeHand.Left, ArcadeHand.Right, ArcadeHand.Left, ArcadeHand.Right, ArcadeHand.Left, ArcadeHand.Right })
        { if (hand == ArcadeHand.Left) leftRounds--; Publish(true, "m1", leftRounds, true); }
        Publish(true, "m2", 17, true);
        Publish(false, "m2", 17, true);
        Publish(true, "m2", 17, true);
        int shotsPublished = owner.Count(s => s.MagazineId == "m1") - 1;
        string copyMagazine = "m1"; int copyCount = 6; bool copyChambered = true; bool copyGained = false; OffhandSnapshot stored = default; bool has = false;
        foreach (var s in owner)
        {
            if (has && !RemoteSyncPolicy.Newer(s, stored)) continue;
            stored = s; has = true;
            if (s.MagazineId != copyMagazine) { copyMagazine = s.MagazineId; copyCount = s.MagazineCount; }
            var p = RemoteSyncPolicy.Plan(s.MagazineId, s.MagazineCount, s.ChamberAmmo.Length > 0, copyMagazine, copyCount, copyChambered);
            int before = copyCount + (copyChambered ? 1 : 0);
            copyCount -= p.RemoveFromMagazine; if (p.RemoveChambered) copyChambered = false;
            copyGained |= copyCount + (copyChambered ? 1 : 0) > before;
        }
        check("Arcade Fika: alternating fire publishes one left state per left round only",
            shotsPublished == 3);
        check("Arcade Fika: the observed left pistol follows the owner through the shots and the coordinated reload without gaining rounds",
            copyMagazine == "m2" && copyCount == 17 && copyChambered && !copyGained && stored.Paired);

        // The compiled plugin
        var types = plugin.MainModule.Types.SelectMany(t => new[] { t }.Concat(t.NestedTypes)).ToDictionary(t => t.FullName);
        var runtime = types["DualWieldLab.RuntimePlugin"];
        MethodDefinition M(string name) => runtime.Methods.Single(m => m.Name == name);
        IEnumerable<MethodReference> Calls(MethodDefinition m) => m.HasBody ? m.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>() : [];
        bool Has(MethodDefinition m, string name) => Calls(m).Any(c => c.Name == name);

        var settings = CheckHelpers.SettingsCtor(plugin).Body.Instructions;
        var modeKey = settings.First(i => i.Operand is string s && s == "Mode");
        check("Arcade is opt-in: the Controls/Mode setting defaults to Classic",
            modeKey.Previous.Operand is string section && section == "Controls" && modeKey.Next.OpCode == OpCodes.Ldc_I4_0
            && types["DualWieldLab.ControlScheme"].Fields.Single(f => f.Name == "Classic").Constant is 0);

        string[] inventoryMutations = { "TryRunNetworkTransaction", "Swap", "Move", "ApplyToAddress", "RemoveItem", "ReloadMag", "CreateItem", "AddItem" };
        var arcade = runtime.Methods.Where(m => m.Name.Contains("Arcade"))
            .Concat(new[] { "RefreshArcadePairInPlace", "StartPreparedReload" }.Select(M)).ToArray();
        var hold = types["DualWieldLab.ArcadeReloadHold"];
        check("Arcade moves no inventory item and fires no shot itself: magazines and rounds go through native transactions and EFT's own operations",
            !arcade.SelectMany(Calls).Any(c => inventoryMutations.Contains(c.Name) || c.Name is "FireOnce" or "Shot" or "InitiateShot" or "MakeShot")
            && !hold.Methods.Where(m => m.HasBody).SelectMany(Calls).Any(c => inventoryMutations.Contains(c.Name) || c.Name is "SetTriggerPressed" or "InitiateOperation"));

        var advance = M("AdvanceArcadeReload").Body.Instructions;
        int finished = advance.First(i => i.Operand is MethodReference m && m.Name == "get_Finished").Offset;
        int settled = advance.First(i => i.Operand is MethodReference m && m.Name == "LeftSettled").Offset;
        check("Arcade reload: the native right reload is requested only after the left transaction reports Finished", finished < settled);

        var refresh = M("RefreshArcadePairInPlace").Body.Instructions;
        int detach = refresh.First(i => i.OpCode == OpCodes.Stfld && i.Operand is FieldReference f && f.Name == "_arcadeReload").Offset;
        int refreshUnpair = refresh.First(i => i.Operand is MethodReference m && m.Name == "Unpair").Offset;
        check("Arcade left-only reload: the swapped magazine's view is rebuilt in place after detaching the reload, so the rebuild is not an interruption",
            detach < refreshUnpair);

        check("Arcade presented reload: sprinting does not cancel it, a moved pistol does",
            !Has(M("AdvanceArcadeLowering"), "get_IsSprintEnabled") && Has(M("AdvanceArcadeLowering"), "CancelReload")
            && Has(M("AdvanceArcadeLowering"), "ReloadAddressesMatch"));

        // API 4 / protocol 3 changed only the routing (PeerRelay); the snapshot carries no Arcade state.
        check("Arcade keeps the network contract: runtime API 4 and Fika protocol 3, no Arcade state on the wire",
            types["DualWieldLab.DualWieldNetwork"].Methods.Single(m => m.Name == "get_ApiVersion").Body.Instructions.Any(i => i.OpCode == OpCodes.Ldc_I4_4)
            && File.ReadAllText(Path.Combine(project, "src", "DualWieldLab.Fika", "DualWieldPackets.cs")).Contains("internal const byte Version = 3;")
            && !File.ReadAllText(Path.Combine(project, "src", "DualWieldLab", "OffhandSnapshot.cs")).Contains("Arcade"));

        // Per-frame methods create no reference objects or arrays and box nothing. The stance solve path may build
        // value-type structs, and builds a string only when its postfix fails; the fire and presentation methods
        // may build a bool? in place.
        string[] stanceValueTypes = { "Vector3", "Quaternion", "RigidPose", "StanceShape", "StanceArm" };
        bool Allocates(string method, Func<MethodReference, bool> allowedConstructor, bool allowStrings)
            => M(method).Body.Instructions.Any(i => (i.OpCode == OpCodes.Newobj && i.Operand is MethodReference c && !allowedConstructor(c))
                || i.OpCode == OpCodes.Newarr || i.OpCode == OpCodes.Box || (!allowStrings && i.OpCode == OpCodes.Ldstr));
        check("Arcade frame path allocates nothing: fire, focus, lowering and stance methods create no objects",
            new[] { "TickArcadeFire", "ObserveArcadeTrigger", "LeftGun", "RightGun", "UpdateArcadeFocus", "ApplyFocusSway", "UpdateStanceWeight", "ReleaseArcadeRightPress", "ApplyArcadeLowering" }
                .All(n => !Allocates(n, c => c.DeclaringType.Name == "Nullable`1", allowStrings: true))
            && new[] { "ShiftWeaponRoot", "TryPartnerPlacement", "SampleStanceRest", "SolveStance", "WithoutRightRecoil", "LeftRecoilInNode" }
                .All(n => !Allocates(n, c => stanceValueTypes.Contains(c.DeclaringType.Name), allowStrings: false)));    }
}
