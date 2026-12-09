using System.Numerics;
using DualWieldLab;
using Mono.Cecil;
using Mono.Cecil.Cil;

// The Arcade focus stance: the pure ArcadeStancePose on the linked source, the rendered frames through
// EFT's root build (StanceFrameChecks), then the compiled wiring. Nothing here runs Unity or the game.
internal static class StancePoseChecks
{
    private static bool Near(Vector3 a, Vector3 b, float tolerance) => Vector3.Distance(a, b) <= tolerance;

    private static Quaternion Euler(float yaw, float pitch, float roll)
        => Quaternion.CreateFromYawPitchRoll(yaw * MathF.PI / 180f, pitch * MathF.PI / 180f, roll * MathF.PI / 180f);

    private static float Degrees(Quaternion a, Quaternion b)
        => 2f * MathF.Acos(MathF.Min(1f, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))))) * 180f / MathF.PI;

    // The right sight at hip in the stance frame C: 8 cm right, 5 cm low, 5 cm deep, slightly canted.
    private static readonly RigidPose Hip = new RigidPose(new Vector3(.080f, -.051f, .053f), Euler(1f, 2f, 3f));
    private static readonly Vector3 HipGrip = new Vector3(.08f, -.10f, -.02f), Shoulder = new Vector3(.19f, -.22f, -.10f);
    // The camera sits right of the body's centre, so the left shoulder is further out than the right one.
    private static readonly Vector3 LeftShoulder = new Vector3(-.24f, -.22f, -.10f);

    private static Vector3 Mirrored(Vector3 v) => new Vector3(-v.X, v.Y, v.Z);
    private static StanceArm RightArm(float length) => new StanceArm(Hip.Inverse().Transform(HipGrip), Shoulder, length);
    private static StanceArm LeftArm(float length) => new StanceArm(ArcadeStancePose.Mirror(Hip).Inverse().Transform(Mirrored(HipGrip)), LeftShoulder, length);

    private static StanceShape Solve(float separation = ArcadeFocus.DefaultSeparation, float forward = 0f, float height = 0f, float arm = .9f, float leftArm = .9f, RigidPose? hip = null, float minimumGap = 0f)
        => ArcadeStancePose.Solve(hip ?? Hip, RightArm(arm), LeftArm(leftArm), separation, minimumGap, forward, height);

    // EFT's recoil of the right weapon root: offset first, then rotated about the pivot (NativeArmRetarget.TryPrimaryRecoilUndo).
    private static (Vector3 Position, Quaternion Rotation) ApplyRecoil(Vector3 position, Quaternion rotation, Vector3 pivot, Quaternion kick, Vector3 offset)
        => (pivot + Vector3.Transform(position + offset - pivot, kick), kick * rotation);

    internal static void Run(Action<string, bool> check, AssemblyDefinition plugin)
    {
        CheckMirror(check);
        CheckShape(check);
        CheckRestReadiness(check);
        CheckGap(check);
        CheckForearmTwist(check);
        CheckArcadeExamine(check);
        CheckMirroredRecoil(check);
        CheckArmCarry(check);
        StanceFrameChecks.Run(check);
        CheckWiring(check, plugin);
    }

    private static void CheckMirror(Action<string, bool> check)
    {
        RigidPose mirrored = ArcadeStancePose.Mirror(Hip);
        Vector3 b = Vector3.Transform(Vector3.UnitZ, Hip.Rotation), mb = Vector3.Transform(Vector3.UnitZ, mirrored.Rotation);
        Vector3 up = Vector3.Transform(Vector3.UnitY, Hip.Rotation), mu = Vector3.Transform(Vector3.UnitY, mirrored.Rotation);
        check("Stance mirror: reflects position, bore and up about the centre plane and is its own inverse",
            Near(mirrored.Position, new Vector3(-.080f, -.051f, .053f), 1e-6f) && Near(mb, new Vector3(-b.X, b.Y, b.Z), 1e-5f)
            && Near(mu, new Vector3(-up.X, up.Y, up.Z), 1e-5f) && Degrees(ArcadeStancePose.Mirror(mirrored).Rotation, Hip.Rotation) < 1e-3f);
    }

    // The aiming pose: the right pistol always moves (raised, pushed, drawn in to half the separation), the left is its mirror.
    private static void CheckShape(Action<string, bool> check)
    {
        bool inward = true;
        foreach (float requested in new[] { 0f, ArcadeFocus.MinSeparation, ArcadeFocus.DefaultSeparation, ArcadeFocus.MaxSeparation, .2f, .32f, float.NaN })
            foreach (float hipX in new[] { .03f, .08f, .12f })
            {
                var t = Solve(requested, hip: new RigidPose(new Vector3(hipX, Hip.Position.Y, Hip.Position.Z), Hip.Rotation));
                inward &= t.Shift.X <= 0f && t.RightSight.Position.X <= hipX + 1e-6f;
            }
        check("Stance shape: focus never moves the right pistol outward, whatever the setting or hip pose", inward);

        var s = Solve();
        float half = ArcadeFocus.DefaultSeparation * .5f;
        check("Stance shape: by default the right sight comes in to half the gap, AimLift up and AimPush forward with its orientation kept; the left is its mirror",
            Near(s.RightSight.Position, new Vector3(half, Hip.Position.Y + ArcadeStancePose.AimLift, Hip.Position.Z + ArcadeStancePose.AimPush), 1e-6f)
            && Degrees(s.RightSight.Rotation, Hip.Rotation) < 1e-3f && Near(s.LeftSight.Position, new Vector3(-half, s.RightSight.Position.Y, s.RightSight.Position.Z), 1e-6f)
            && Near(s.Shift, s.RightSight.Position - Hip.Position, 1e-6f));

        bool gapClamped = true;
        foreach (float requested in new[] { .04f, .10f, .32f, float.NaN })
        {
            var t = Solve(requested);
            float expected = float.IsNaN(requested) ? ArcadeFocus.DefaultSeparation : MathF.Max(.06f, MathF.Min(.16f, requested));
            gapClamped &= MathF.Abs(t.RightSight.Position.X - t.LeftSight.Position.X - expected) < 1e-5f;
        }
        var lifted = Solve(height: .03f);
        var pushed = Solve(forward: .05f);
        check("Stance settings: the sight gap is clamped to 0.06 to 0.16 m (NaN gives the default) and height and forward move both sights one to one",
            gapClamped && MathF.Abs(lifted.RightSight.Position.Y - s.RightSight.Position.Y - .03f) < 1e-5f && MathF.Abs(lifted.LeftSight.Position.Y - s.LeftSight.Position.Y - .03f) < 1e-5f
            && MathF.Abs(pushed.RightSight.Position.Z - s.RightSight.Position.Z - .05f) < 1e-5f && MathF.Abs(pushed.LeftSight.Position.Z - s.LeftSight.Position.Z - .05f) < 1e-5f
            && ArcadeStancePose.ClampOffset(9f, .2f) == .2f && ArcadeStancePose.ClampOffset(float.NaN, .2f) == 0f);

        var reach = Solve(forward: .2f, arm: .35f);
        var free = Solve(forward: .2f, arm: 2f);
        float Reach(StanceShape t) => Vector3.Distance(HipGrip + t.Shift, Shoulder);
        var leftShort = Solve(forward: .1f, arm: 2f, leftArm: .30f);
        var leftFree = Solve(forward: .1f, arm: 2f, leftArm: 2f);
        float LeftReach(StanceShape t) => Vector3.Distance(t.LeftSight.Transform(LeftArm(0f).GripInSight), LeftShoulder);
        check("Stance reach: a push beyond either arm's length is pulled back so the grip stays within 97% of it, both sights together so the depths stay equal",
            reach.ReachClamp > .005f && free.ReachClamp == 0f && Reach(reach) <= .35f * .97f + 1e-4f && Reach(free) > .35f * .97f
            && MathF.Abs(reach.RightSight.Position.Z - reach.LeftSight.Position.Z) < 1e-6f
            && leftShort.ReachClamp > .005f && leftFree.ReachClamp == 0f && LeftReach(leftShort) <= .30f * .97f + 1e-4f && LeftReach(leftFree) > .30f * .97f
            && MathF.Abs(leftShort.RightSight.Position.Z - leftShort.LeftSight.Position.Z) < 1e-6f
            && MathF.Abs(leftFree.RightSight.Position.Z - leftShort.RightSight.Position.Z - leftShort.ReachClamp) < 1e-5f);

        // The partner moves with the right (same translation), turns as its mirror image, and never takes its recoil.
        bool follows = true, canted = true;
        foreach (var (move, turn) in new[] { (Vector3.Zero, Quaternion.Identity), (new Vector3(.01f, -.02f, .005f), Euler(1.5f, -2f, 1f)), (new Vector3(-.004f, .003f, 0f), Euler(0f, 0f, 8f)) })
        {
            RigidPose right = new RigidPose(s.RightSight.Position + move, Quaternion.Normalize(turn * s.RightSight.Rotation));
            RigidPose left = ArcadeStancePose.PartnerSight(right, s);
            follows &= Near(left.Position - s.LeftSight.Position, move, 1e-6f) && Degrees(left.Rotation, ArcadeStancePose.Mirror(right).Rotation) < .01f;
            Vector3 rightTop = Vector3.Transform(Vector3.UnitY, right.Rotation), leftTop = Vector3.Transform(Vector3.UnitY, left.Rotation);
            canted &= MathF.Abs(rightTop.X + leftTop.X) < 1e-5f && MathF.Abs(rightTop.Y - leftTop.Y) < 1e-5f;
        }
        Vector3 pivot = s.RightSight.Position + new Vector3(0f, -.05f, 0f);
        bool independent = true;
        RigidPose baseline = ArcadeStancePose.PartnerSight(s.RightSight, s);
        for (int step = 0; step < 12; step++)
        {
            var kick = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -.012f * step);
            var offset = new Vector3(0f, .002f * step, -.004f * step);
            var shot = ApplyRecoil(s.RightSight.Position, s.RightSight.Rotation, pivot, kick, offset);
            var clean = MirrorMath.RemoveRecoil(shot.Position, shot.Rotation, pivot, Quaternion.Inverse(kick), offset);
            RigidPose left = ArcadeStancePose.PartnerSight(new RigidPose(clean.Position, clean.Rotation), s);
            independent &= Near(left.Position, baseline.Position, 1e-4f) && Degrees(left.Rotation, baseline.Rotation) < .01f;
        }
        check("Stance partner: the left moves by the right's translation and turns as its mirror; the right recoil taken off first never moves it",
            follows && canted && independent && Near(baseline.Position, s.LeftSight.Position, 1e-6f) && Degrees(baseline.Rotation, s.LeftSight.Rotation) < .01f);
    }

    // EFT's recoil need not return to zero after a shot, so the rest is measured with the recoil taken off.
    private static void CheckRestReadiness(Action<string, bool> check)
    {
        check("Stance readiness: an idle, allowed, unsprinting, undrawing pistol may be measured; each other state blocks with its own reason; recoil is not a reason",
            StanceReadiness.RestBlock(true, false, false, true) == StanceBlock.None
            && StanceReadiness.RestBlock(false, false, false, true) == StanceBlock.NotIdle
            && StanceReadiness.RestBlock(true, true, false, true) == StanceBlock.Sprinting
            && StanceReadiness.RestBlock(true, false, true, true) == StanceBlock.Drawing
            && StanceReadiness.RestBlock(true, false, false, false) == StanceBlock.NotAllowed
            && !Enum.GetNames<StanceBlock>().Any(n => n.Contains("Recoil", StringComparison.OrdinalIgnoreCase)));

        var pivot = Hip.Position + new Vector3(0f, -.05f, 0f);
        RigidPose Measure(int frame)
        {
            float decay = frame < 10 ? 1f - frame / 10f : 0f;
            var kick = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -(.8f + 5f * decay) * MathF.PI / 180f);
            var offset = new Vector3(0f, .0005f * decay, -.0015f - .004f * decay);
            var shot = ApplyRecoil(Hip.Position, Hip.Rotation, pivot, kick, offset);
            var undone = MirrorMath.RemoveRecoil(shot.Position, shot.Rotation, pivot, Quaternion.Inverse(kick), offset);
            return new RigidPose(undone.Position, undone.Rotation);
        }
        var rest = new RestSample();
        for (int frame = 0; frame < 30; frame++) rest.Update(Measure(frame), .016f, .2f);
        check("Stance rest: a recoil that settles off zero, taken off each sample, leaves the rest on the clean hip pose and the shape unchanged",
            Vector3.Distance(rest.Pose.Position, Hip.Position) < 1e-4f && Degrees(rest.Pose.Rotation, Hip.Rotation) < .05f
            && Vector3.Distance(Solve(hip: rest.Pose).RightSight.Position, Solve().RightSight.Position) < 1e-4f);
    }

    // The narrowest gap comes from what the hands and pistols reach toward each other, never from the slider alone.
    private static void CheckGap(Action<string, bool> check)
    {
        // A slide 25 mm wide and a thumb joint 3 cm inside the sight, as seen from the right pistol's sight frame.
        var slide = new[] { new Vector3(-.0125f, .04f, -.1f), new Vector3(.0125f, -.03f, .02f) };
        var thumb = new[] { new Vector3(-.03f, -.08f, -.06f), new Vector3(.03f, -.09f, -.07f) };
        float upright = ArcadeStancePose.Inward(slide, 2, Quaternion.Identity, right: true);
        float canted = ArcadeStancePose.Inward(slide, 2, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 30f * MathF.PI / 180f), right: true);
        float leftSide = ArcadeStancePose.Inward(new[] { new Vector3(.0125f, 0f, 0f), new Vector3(-.03f, 0f, 0f) }, 2, Quaternion.Identity, right: false);
        float rightInward = MathF.Max(upright, ArcadeStancePose.Inward(thumb, 2, Quaternion.Identity, true) + ArcadeStancePose.HandRadius);
        float gap = ArcadeStancePose.MinimumGap(rightInward, rightInward);
        check("Stance gap: the inward reach is measured toward the other pistol at the focus orientation, and the minimum is both sides' reach plus the clearance",
            MathF.Abs(upright - .0125f) < 1e-6f && canted > upright && MathF.Abs(leftSide - .0125f) < 1e-6f
            && ArcadeStancePose.Inward(slide, 0, Quaternion.Identity, true) == 0f
            && MathF.Abs(gap - (2f * (.03f + ArcadeStancePose.HandRadius) + ArcadeStancePose.Clearance)) < 1e-6f);
        var held = Solve(ArcadeFocus.MinSeparation, minimumGap: gap);
        var free = Solve(ArcadeFocus.MaxSeparation, minimumGap: gap);
        var unknown = Solve(ArcadeFocus.MinSeparation, minimumGap: float.NaN);
        var wide = Solve(ArcadeFocus.MinSeparation, minimumGap: .3f);
        check("Stance gap: a setting below the measured minimum opens to it, a wider one is kept, an unknown minimum falls back to the setting, and the right pistol never moves outward",
            MathF.Abs(held.RightSight.Position.X - held.LeftSight.Position.X - gap) < 1e-5f
            && MathF.Abs(free.RightSight.Position.X - free.LeftSight.Position.X - ArcadeFocus.MaxSeparation) < 1e-5f
            && MathF.Abs(unknown.RightSight.Position.X - unknown.LeftSight.Position.X - ArcadeFocus.MinSeparation) < 1e-5f
            && wide.Shift.X == 0f);
    }

    // The forearm carries the hand target's roll; the wrist keeps only a third of it.
    private static void CheckForearmTwist(Action<string, bool> check)
    {
        Vector3 axis = Vector3.Normalize(new Vector3(.2f, -.3f, 1f));
        Vector3 across = Vector3.Normalize(Vector3.Cross(axis, Vector3.UnitY));
        Quaternion Roll(float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180f);
        Quaternion Swing(float degrees) => Quaternion.CreateFromAxisAngle(across, degrees * MathF.PI / 180f);
        bool roll = true;
        foreach (float degrees in new[] { -170f, -60f, -5f, 0f, 35f, 120f, 179f })
            roll &= MathF.Abs(ForearmTwist.RollDegrees(Roll(degrees), axis) - degrees) < .05f
                && MathF.Abs(ForearmTwist.RollDegrees(Swing(25f) * Roll(degrees), axis) - degrees) < .05f;
        check("Forearm twist: the signed roll about the forearm is recovered from any rotation, with or without a wrist bend; a pure bend has no roll",
            roll && MathF.Abs(ForearmTwist.RollDegrees(Swing(40f), axis)) < .05f && ForearmTwist.RollDegrees(Swing(180f), axis) == 0f);
        // The plugin turns Forearm2 and Forearm3 by a third each (Forearm3 inherits Forearm2's), then sets the palm to the target.
        Quaternion forearm = Quaternion.Identity, target = Swing(10f) * Roll(75f) * forearm;
        float r = ForearmTwist.RollDegrees(target * Quaternion.Inverse(forearm), axis);
        Quaternion share = Quaternion.CreateFromAxisAngle(axis, r * ForearmTwist.BoneShare * MathF.PI / 180f);
        Quaternion forearm3 = share * share * forearm;
        float wristRoll = ForearmTwist.RollDegrees(target * Quaternion.Inverse(forearm3), axis);
        check("Forearm twist: a 75 degree target roll leaves a third at the wrist, the rest along the forearm", MathF.Abs(wristRoll - 25f) < .1f);
    }

    // The left pistol's recoil is EFT's own (a private copy of the right's recoil springs fed by left rounds),
    // applied as the mirror image of the motion EFT gives the right root: offset, then rotation about the recoil pivot.
    private static void CheckMirroredRecoil(Action<string, bool> check)
    {
        var rightSight = new RigidPose(new Vector3(.07f, -.03f, .10f), Euler(-3f, 2f, 5f));
        RigidPose leftSight = ArcadeStancePose.Mirror(rightSight);
        // EFT's right Weapon_root: local y along the bore, held 6 cm below and 12 cm behind the sight.
        var root = new RigidPose(rightSight.Transform(new Vector3(0f, -.06f, -.12f)), rightSight.Rotation * ArcadeStancePose.LookRotation(Vector3.UnitY, Vector3.UnitZ));
        Vector3 pivot = new Vector3(0f, -.44f, -.005f);
        // A shot: the muzzle up 3 degrees about the root's x, the root 8 mm back along its bore.
        Quaternion rotation = Quaternion.CreateFromAxisAngle(Vector3.Transform(Vector3.UnitX, root.Rotation), -3f * MathF.PI / 180f);
        Vector3 offset = Vector3.Transform(new Vector3(0f, -.008f, 0f), root.Rotation);
        RigidPose motion = ArcadeStancePose.RootRecoil(root, pivot, rotation, offset);
        Vector3 pivotBefore = root.Transform(pivot);
        check("Left recoil: EFT's root motion offsets the root, then turns it about the recoil pivot riding on it",
            Near(motion.Transform(pivotBefore), pivotBefore + offset, 1e-5f));
        RigidPose rightKicked = motion * rightSight;
        RigidPose leftKicked = leftSight * ArcadeStancePose.MirroredRecoilInSight(rightSight, motion);
        RigidPose mirrored = ArcadeStancePose.Mirror(rightKicked);
        Vector3 rightMove = rightKicked.Position - rightSight.Position, leftMove = leftKicked.Position - leftSight.Position;
        check("Left recoil: the left sight moves and turns as the mirror image of the right one, and no recoil leaves it where it is",
            Near(leftKicked.Position, mirrored.Position, 1e-5f) && Degrees(leftKicked.Rotation, mirrored.Rotation) < .01f
            && MathF.Abs(leftMove.Y - rightMove.Y) < 1e-5f && MathF.Abs(leftMove.X + rightMove.X) < 1e-5f && MathF.Abs(rightMove.Y) > .01f
            && Near((leftSight * ArcadeStancePose.MirroredRecoilInSight(rightSight, RigidPose.Identity)).Position, leftSight.Position, 1e-6f));
    }

    // The left arm in focus (ArmCarry): the camera 2.5 cm right of the shoulders' midpoint puts the left pistol 5 cm
    // further in than the mirror of the right one. The upper arm aims at the mirrored right elbow moved with the
    // hand, the forearm at the hand. With the shoulder fixed the forearm cannot stay exactly mirrored over 5 cm
    // (the upper arm's length), but it stays far closer than the grip solve alone.
    private static void CheckArmCarry(Action<string, bool> check)
    {
        const float centre = -.025f;
        RigidPose MirrorS(RigidPose p)
        {
            RigidPose m = ArcadeStancePose.Mirror(new RigidPose(p.Position - new Vector3(centre, 0f, 0f), p.Rotation));
            return new RigidPose(m.Position + new Vector3(centre, 0f, 0f), m.Rotation);
        }
        Vector3 shoulderR = new Vector3(.19f, -.22f, -.10f), elbowR = new Vector3(.16f, -.42f, .05f), palmR = new Vector3(.10f, -.30f, .27f);
        var gunR = new RigidPose(new Vector3(.09f, -.25f, .33f), Euler(-8f, 4f, 6f));
        Vector3 Bore(RigidPose g) => Vector3.Transform(Vector3.UnitZ, g.Rotation);
        float Angle(Vector3 a, Vector3 b) => MathF.Acos(MathF.Min(1f, Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)))) * 180f / MathF.PI;
        float wristR = Angle(palmR - elbowR, Bore(gunR));

        Vector3 shoulderL = MirrorS(new RigidPose(shoulderR, Quaternion.Identity)).Position;
        var palmL = MirrorS(new RigidPose(palmR, Euler(20f, -10f, 35f)));
        Vector3 mirroredElbow = MirrorS(new RigidPose(elbowR, Quaternion.Identity)).Position;
        var mirroredGun = MirrorS(gunR);
        // The placed left pistol: the camera-plane mirror plus a little sway, as TryPartnerPlacement puts it.
        Vector3 shift = new Vector3(.05f, .004f, -.003f);
        var gunL = new RigidPose(mirroredGun.Position + shift, mirroredGun.Rotation);
        RigidPose target = ArmCarry.Hold(mirroredGun, palmL, gunL);
        Vector3 elbowTarget = mirroredElbow + (target.Position - palmL.Position);
        // Where the retarget's own elbow solve left the left elbow: 5 cm off the mirror.
        Vector3 elbowL = mirroredElbow + new Vector3(-.03f, -.04f, .01f);
        Vector3 palmNow = elbowL + Vector3.Normalize(palmL.Position - elbowL) * Vector3.Distance(mirroredElbow, palmL.Position);
        var (upper, forearm) = ArmCarry.Aim(shoulderL, elbowL, palmNow, elbowTarget, target.Position);
        Vector3 aimedElbow = shoulderL + Vector3.Transform(elbowL - shoulderL, upper);
        Vector3 aimedPalm = aimedElbow + Vector3.Transform(Vector3.Transform(palmNow - elbowL, upper), forearm);
        float upperLength = Vector3.Distance(shoulderL, elbowL), lowerLength = Vector3.Distance(elbowL, palmNow);
        // The elbow-only solve that closes the rest (OffhandHandPose.SolveArm, bend plane kept).
        Vector3 SolveElbow(Vector3 shoulder, Vector3 currentElbow, Vector3 to)
        {
            Vector3 dir = Vector3.Normalize(to - shoulder);
            float reach = Vector3.Distance(to, shoulder), along = (upperLength * upperLength - lowerLength * lowerLength + reach * reach) / (2f * reach);
            float height = MathF.Sqrt(MathF.Max(0f, upperLength * upperLength - along * along));
            Vector3 bend = currentElbow - shoulder;
            bend = Vector3.Normalize(bend - dir * Vector3.Dot(bend, dir));
            return shoulder + dir * along + bend * height;
        }
        float wristL = Angle(target.Position - SolveElbow(shoulderL, aimedElbow, target.Position), Bore(gunL));
        float gripOnly = Angle(target.Position - SolveElbow(shoulderL, elbowL, target.Position), Bore(gunL));
        check("Arm carry: the hand target is the mirrored hold on the placed pistol, the upper arm points at the moved mirrored elbow and the forearm at the hand",
            Near(target.Position, palmL.Position + shift, 1e-5f) && Degrees(target.Rotation, palmL.Rotation) < .01f
            && Vector3.Dot(Vector3.Normalize(aimedElbow - shoulderL), Vector3.Normalize(elbowTarget - shoulderL)) > .99999f
            && Vector3.Dot(Vector3.Normalize(aimedPalm - aimedElbow), Vector3.Normalize(target.Position - aimedElbow)) > .99999f);
        check("Arm carry: the left wrist stays close to the right one, much closer than the grip solve alone",
            MathF.Abs(wristL - wristR) < 8f && MathF.Abs(wristL - wristR) < .6f * MathF.Abs(gripOnly - wristR));
    }

    // Arcade L: right examine, then left; never after an unpair or in Classic.
    private static void CheckArcadeExamine(Action<string, bool> check)
    {
        var e = new ArcadeExamine();
        e.Begin(true);
        bool sequence = e.LeftPending && e.TakeLeft(paired: true, arcade: true) && !e.LeftPending && !e.TakeLeft(true, true);
        var classic = new ArcadeExamine();
        classic.Begin(false);
        var unpaired = new ArcadeExamine();
        unpaired.Begin(true);
        bool afterUnpair = !unpaired.TakeLeft(paired: false, arcade: true) && !unpaired.LeftPending;
        var switched = new ArcadeExamine();
        switched.Begin(true);
        var refused = new ArcadeExamine();
        refused.Begin(true);
        refused.Cancel();
        check("Arcade examine, two jammed pistols: the right native examine and then, once, the left; an unpair, a switch to Classic or a refused right examine never start the left",
            sequence && !classic.TakeLeft(true, false) && !classic.TakeLeft(true, true) && afterUnpair
            && !switched.TakeLeft(paired: true, arcade: false) && !refused.TakeLeft(true, true));
        check("Arcade examine plan: working pistols are examined together; a jammed pistol gets its own native malfunction examine; two jammed pistols one after the other",
            ArcadeExamine.Choose(false, false) == ExaminePlan.Mirrored && ArcadeExamine.Choose(true, false) == ExaminePlan.RightNative
            && ArcadeExamine.Choose(false, true) == ExaminePlan.LeftNative && ArcadeExamine.Choose(true, true) == ExaminePlan.RightThenLeft);
    }

    private static void CheckWiring(Action<string, bool> check, AssemblyDefinition plugin)
    {
        IEnumerable<TypeDefinition> All(IEnumerable<TypeDefinition> ts) => ts.SelectMany(t => new[] { t }.Concat(All(t.NestedTypes)));
        var types = All(plugin.MainModule.Types).ToDictionary(t => t.FullName);
        MethodDefinition M(string type, string name) => types["DualWieldLab." + type].Methods.Single(m => m.Name == name);
        IEnumerable<MethodReference> Calls(MethodDefinition m) => m.HasBody ? m.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>() : [];
        bool Has(MethodDefinition m, string name) => Calls(m).Any(c => c.Name == name);
        bool Field(MethodDefinition m, string name) => m.HasBody && m.Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name == name);
        // The hook Awake binds to a patched EFT method: the first plugin method name after the target's name.
        string? Bound(string target)
        {
            var install = types["DualWieldLab.RuntimePlugin"].Methods.Single(m => m.HasBody && m.Body.Instructions.Any(i => i.Operand is string s && s == "ApplyPosition"));
            var strings = install.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldstr).Select(i => (string)i.Operand).ToList();
            int at = strings.IndexOf(target);
            return at < 0 ? null : strings.Skip(at + 1).FirstOrDefault(s => s.StartsWith("Before") || s.StartsWith("After"));
        }

        var shift = M("RuntimePlugin", "ShiftWeaponRoot");
        check("The right pistol moves inside EFT's root build: a postfix of ProceduralWeaponAnimation.ApplyPosition adds the shift to the root's local position",
            Bound("ApplyPosition") == "AfterApplyPosition" && Has(M("RuntimePlugin", "AfterApplyPosition"), "ShiftWeaponRoot") && Has(shift, "set_localPosition"));
        check("No other path moves the right root: no ShiftWeaponRoot or ProcessEffectors hook and no SetPositionAndRotation on the root",
            Bound("ShiftWeaponRoot") == null && Bound("ProcessEffectors") == null && !Has(shift, "SetPositionAndRotation"));

        var partner = M("RuntimePlugin", "TryPartnerPlacement");
        check("The recoil undo is taken in the pass after the root build and kept in the right node's frame, so no pose is cached across passes",
            Field(partner, "_stanceShiftFrame") && Has(partner, "WithoutRightRecoil") && Field(partner, "_stanceRecoilInNode")
            && Has(M("RuntimePlugin", "WithoutRightRecoil"), "TryPrimaryRecoilUndo") && Has(M("RuntimePlugin", "WithoutRightRecoil"), "RemoveRecoil"));
        // The camera transform is moved outside the player's passes, so reading it lags a frame behind.
        check("The stance and the Arcade arm mirror use the camera's anchor bone of this frame (Player.CameraPosition), never the camera transform",
            Has(M("RuntimePlugin", "StanceFrame"), "get_CameraPosition") && !Has(M("RuntimePlugin", "StanceFrame"), "get_Camera")
            && Has(M("NativeArmRetarget", "MirrorCentre"), "get_CameraPosition") && !Has(M("NativeArmRetarget", "MirrorCentre"), "get_Camera"));
        var sample = M("RuntimePlugin", "SampleStanceRest");
        check("The rest is not sampled while EFT's sprint pose blends out after the sprint key is released",
            Has(sample, "get_IsSprintEnabled") && Has(sample, "get_NativeLocomotionActive"));
    }
}
