using System.Numerics;
using DualWieldLab;

// The Arcade stance through EFT's right-hand transform path and frame passes, measured on what renders.
// The right weapon root is a local pose under a moving parent. On an arms tick EFT's
// ProceduralWeaponAnimation.ApplyPosition writes its local position from scratch (hands spring + recoil
// offset), the plugin's postfix adds the stance shift, and ApplyComplexRotation turns the root about its
// rotation centre (sway) and about the recoil pivot (shot). Frames come with FixedUpdate passes before
// the tick and without an arms tick at all. AlignModel runs in every pass, as in the game. The rendered
// sights are read in the stance frame C (the camera rest point) after the last pass of each frame.
// The left palm is put on the left gun by a two-bone IK that moves the gun back when the arm cannot reach
// (OffhandHandPose.ApplyGripTarget).
internal static class StanceFrameChecks
{
    private enum Pass { FixedTick, Normal, NoArmsTick }

    private static Quaternion Euler(float yaw, float pitch, float roll)
        => Quaternion.CreateFromYawPitchRoll(yaw * MathF.PI / 180f, pitch * MathF.PI / 180f, roll * MathF.PI / 180f);

    private static float Degrees(Quaternion a, Quaternion b)
        => 2f * MathF.Acos(MathF.Min(1f, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))))) * 180f / MathF.PI;

    private readonly struct Rendered
    {
        internal readonly RigidPose RightSight, LeftSight;
        internal readonly bool LeftFallback;
        internal readonly float Weight;
        internal Rendered(RigidPose right, RigidPose left, bool fallback, float weight)
        { RightSight = right; LeftSight = left; LeftFallback = fallback; Weight = weight; }
        internal Vector3 RightBore => Vector3.Transform(Vector3.UnitZ, RightSight.Rotation);
        internal Vector3 LeftBore => Vector3.Transform(Vector3.UnitZ, LeftSight.Rotation);
    }

    private sealed class Simulation
    {
        private readonly bool _arcade;
        // EFT pistol rig: the weapon node rides on the root; bore -y, up +z. The left sight sits 12 mm higher.
        private static readonly RigidPose Node = new RigidPose(new Vector3(0f, 0f, .02f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -MathF.PI / 2f));
        private readonly RigidPose _rightK = ArcadeStancePose.AnchorFrame(new Vector3(0f, .03f, .035f), -Vector3.UnitY, Vector3.UnitZ);
        private readonly RigidPose _leftK = ArcadeStancePose.AnchorFrame(new Vector3(0f, .03f, .047f), -Vector3.UnitY, Vector3.UnitZ);
        private static readonly Vector3 GripInNode = new Vector3(0f, .05f, -.045f);
        // The right hand's palm and finger joints around the grip (node frame, x toward the right): the thumb
        // reaches 3 cm inward, the fingers wrap the outside. The left hand is its mirror image (x negated).
        private static readonly Vector3[] RightHandInNode =
        {
            GripInNode, GripInNode + new Vector3(-.03f, -.03f, .01f), GripInNode + new Vector3(-.025f, -.05f, .02f),
            GripInNode + new Vector3(.03f, 0f, -.01f), GripInNode + new Vector3(.025f, .02f, .03f),
        };
        // Slide and frame box corners (node frame): 25 mm wide, along the bore (-y).
        private static readonly Vector3[] GunInNode = Box(new Vector3(-.0125f, -.15f, -.05f), new Vector3(.0125f, .04f, .04f));
        // C is pitched against the root parent, so the shift's frame conversion matters.
        private static readonly RigidPose CameraInParent = new RigidPose(new Vector3(0f, .1f, 0f), Euler(0f, 3f, 0f));
        private static readonly Vector3 HandsBase = new Vector3(.08f, .05f, .28f);
        private static readonly Quaternion RootAnimated = Euler(2f, 1f, 4f);
        private static readonly Vector3 RotationCenter = new Vector3(0f, -.05f, -.1f), RecoilPivot = new Vector3(0f, -.04f, -.06f);
        private static readonly Vector3 RightShoulder = new Vector3(.19f, -.22f, -.10f), LeftShoulder = new Vector3(-.24f, -.22f, -.10f);
        // EFT's own hip pair is not a mirror: the left sits further out, higher and deeper.
        private static readonly Vector3 HipAsymmetry = new Vector3(-.07f, .011f, -.064f);

        private RigidPose _parent, _root, _left;
        private RestSample _rest;
        private Vector3 _restGrip, _leftGrip;
        private StanceShape _shape;
        private readonly ArcadeFocus _focus = new ArcadeFocus();
        private float _weight, _minimumGap;
        private int _frame;
        // Plugin state: the frame of the last shifted root build and the recoil undo taken in it (TryPartnerPlacement).
        private int _shiftFrame = -1;
        private RigidPose _recoilInNode;
        private bool _partnerKnown, _leftFallback;
        // PrimaryRecoilSample: the recoil of this frame's root build, in the root parent's frame; the pivot rides
        // on the root (EFT's later move carries it along).
        private int _recoilFrame = -1;
        private Vector3 _recoilPivotParent, _recoilOffsetParent;
        private Quaternion _recoilKickParent = Quaternion.Identity;

        internal float Separation = ArcadeFocus.DefaultSeparation, SwayDegrees, RecoilDegrees, LeftArmLength = .9f;
        internal Vector3 HipRightSight, HipLeftSight;
        // How far the left grip IK moved the left gun back in the last pass, and the left grip's distance from its shoulder at hip.
        internal float LeftReachPull, HipLeftReach;

        internal Simulation(bool arcade = true)
        {
            _arcade = arcade;
            _parent = new RigidPose(new Vector3(2f, 1.5f, -3f), Euler(30f, -5f, 0f));
            _root = new RigidPose(HandsBase, RootAnimated);
            _left = RigidPose.Identity;
        }

        private RigidPose C => _parent * CameraInParent;
        // EFT moves the right root once more after its build, before the pass that renders (the hands
        // hierarchy is scaled along the view for the field of view).
        private static readonly Vector3 LateMove = new Vector3(0f, 0f, .02f);
        private bool _lateOn;
        private RigidPose RightNodeWorld => _parent * (_lateOn ? new RigidPose(_root.Position + LateMove, _root.Rotation) : _root) * Node;
        internal RigidPose RootLocal => _root;
        internal StanceShape Shape => _shape;
        internal static RigidPose EftHipRoot => new RigidPose(HandsBase, RootAnimated);

        // The stance shift in the root parent's frame (RuntimePlugin.ShiftWeaponRoot).
        private Vector3 LocalShift()
            => Vector3.Transform(Vector3.Transform(_shape.Shift * _weight, C.Rotation), Quaternion.Inverse(_parent.Rotation));

        internal Rendered Frame(Pass kind, bool aim)
        {
            _frame++;
            _parent = new RigidPose(_parent.Position + new Vector3(.01f, .002f * MathF.Sin(_frame * .4f), .004f), Euler(30f + .2f * _frame, -5f, 0f));
            // Update: focus weight and shape (RuntimePlugin.UpdateStanceWeight).
            _focus.Update(aim, 1f / 60f);
            _weight = _arcade && _rest.Valid ? ArcadeFocus.StanceWeight(true, _focus.Weight, 0f) : 0f;
            if (_weight <= 0f) _partnerKnown = false;
            else _shape = ArcadeStancePose.Solve(_rest.Pose, new StanceArm(_restGrip, RightShoulder, .9f),
                new StanceArm(_leftGrip, LeftShoulder, LeftArmLength), Separation, _minimumGap, 0f, 0f);
            if (kind == Pass.FixedTick) AlignModel();       // ComplexLateUpdate from the fixed-update coroutine
            if (kind != Pass.NoArmsTick) ProcessEffectors(); // VisualPass with an arms tick
            _lateOn = false;
            AlignModel();                                    // VisualPass postfix
            _lateOn = true;                                  // EFT's later move of the hands
            AlignModel();                                    // ComplexLateUpdate postfix: the pass that renders
            RigidPose c = C, left = _left;
            if (_weight <= 0f)
            {
                HipRightSight = (c.Inverse() * RightNodeWorld * _rightK).Position;
                HipLeftSight = (c.Inverse() * left * _leftK).Position;
                HipLeftReach = Vector3.Distance(c.Inverse().Transform(left.Transform(GripInNode)), LeftShoulder);
            }
            return new Rendered(c.Inverse() * RightNodeWorld * _rightK, c.Inverse() * left * _leftK, _leftFallback, _weight);
        }

        private void ProcessEffectors()
        {
            float sway = SwayDegrees * MathF.Sin(_frame * .3f);
            float kick = RecoilDegrees * MathF.Max(0f, 1f - (_frame % 6) / 3f);
            Vector3 recoilOffset = new Vector3(0f, .0005f, -.003f) * (kick / MathF.Max(1f, RecoilDegrees));
            // ApplyPosition: the local position from scratch, then the plugin's postfix adds the shift.
            Vector3 position = HandsBase + new Vector3(.002f * sway, .0015f * sway, 0f) + recoilOffset;
            if (_weight > 0f) { position += LocalShift(); _shiftFrame = _frame; }
            var root = new RigidPose(position, RootAnimated);
            // ApplyComplexRotation: sway about the rotation centre, then the recoil about the recoil pivot.
            Quaternion swayRotation = Euler(sway, .5f * sway, 0f);
            Vector3 centre = root.Transform(RotationCenter);
            root = new RigidPose(centre + Vector3.Transform(root.Position - centre, swayRotation), Quaternion.Normalize(swayRotation * root.Rotation));
            _recoilFrame = _frame;
            _recoilKickParent = Quaternion.Identity;
            _recoilOffsetParent = _recoilPivotParent = Vector3.Zero;
            if (kick > 0f)
            {
                Vector3 pivot = root.Transform(RecoilPivot);
                Quaternion k = Quaternion.Normalize(root.Rotation * Quaternion.CreateFromAxisAngle(Vector3.UnitX, -kick * MathF.PI / 180f) * Quaternion.Inverse(root.Rotation));
                root = new RigidPose(pivot + Vector3.Transform(root.Position - pivot, k), Quaternion.Normalize(k * root.Rotation));
                _recoilPivotParent = pivot;
                _recoilKickParent = k;
                _recoilOffsetParent = recoilOffset;
            }
            _root = root;
        }

        // NativeArmRetarget.TryPrimaryRecoilUndo + MirrorMath.RemoveRecoil, valid for this frame's build only.
        private RigidPose WithoutRecoil(RigidPose node)
        {
            if (_recoilFrame != _frame || _recoilKickParent == Quaternion.Identity) return node;
            Vector3 pivot = _parent.Transform(_recoilPivotParent + (_lateOn ? LateMove : Vector3.Zero));
            Quaternion kick = Quaternion.Normalize(_parent.Rotation * _recoilKickParent * Quaternion.Inverse(_parent.Rotation));
            var (p, q) = MirrorMath.RemoveRecoil(node.Position, node.Rotation, pivot, Quaternion.Inverse(kick), Vector3.Transform(_recoilOffsetParent, _parent.Rotation));
            return new RigidPose(p, q);
        }

        // The palm-driven left placement: the left palm mirrors the right one, with EFT's hip asymmetry.
        private RigidPose PalmLeft()
        {
            RigidPose c = C;
            RigidPose mirrored = ArcadeStancePose.Mirror(c.Inverse() * RightNodeWorld);
            return c * new RigidPose(mirrored.Position + HipAsymmetry, mirrored.Rotation);
        }

        // RuntimePlugin.AlignModel / TryPartnerPlacement / SampleStanceRest.
        private void AlignModel()
        {
            RigidPose c = C;
            if (_weight > 0f)
            {
                if (_shiftFrame == _frame)
                {
                    _recoilInNode = RightNodeWorld.Inverse() * WithoutRecoil(RightNodeWorld);
                    _partnerKnown = true;
                }
                RigidPose palm = PalmLeft();
                _leftFallback = !_partnerKnown;
                if (!_partnerKnown) _left = palm;
                else
                {
                    RigidPose partner = c * ArcadeStancePose.PartnerSight(c.Inverse() * RightNodeWorld * _recoilInNode * _rightK, _shape) * _leftK.Inverse();
                    _left = new RigidPose(Vector3.Lerp(palm.Position, partner.Position, _weight), Quaternion.Normalize(Quaternion.Slerp(palm.Rotation, partner.Rotation, _weight)));
                }
                ApplyLeftGripIk(c);
                return;
            }
            _left = PalmLeft();
            ApplyLeftGripIk(c);
            _leftFallback = false;
            if (_arcade && _recoilFrame == _frame)
            {
                _rest.Update(c.Inverse() * WithoutRecoil(RightNodeWorld) * _rightK, 1f / 60f, .2f);
                _restGrip = _rightK.Inverse().Transform(GripInNode);
                _leftGrip = _leftK.Inverse().Transform(GripInNode);
                MeasureGeometry();
            }
        }

        private static Vector3[] Box(Vector3 min, Vector3 max)
        {
            var corners = new Vector3[8];
            for (int i = 0; i < 8; i++)
                corners[i] = new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
            return corners;
        }

        private static Vector3 Mirrored(Vector3 v) => new Vector3(-v.X, v.Y, v.Z);

        private static Vector3[] InFrame(Vector3[] nodePoints, RigidPose frameInNode, bool mirror)
        {
            var points = new Vector3[nodePoints.Length];
            for (int i = 0; i < points.Length; i++) points[i] = frameInNode.Inverse().Transform(mirror ? Mirrored(nodePoints[i]) : nodePoints[i]);
            return points;
        }

        // RuntimePlugin.MeasureStanceGeometry: each side's hand joints (plus HandRadius) and gun corners in its
        // sight frame, held at the focus orientation (right: hip, left: its mirror).
        private void MeasureGeometry()
        {
            Quaternion right = _rest.Pose.Rotation, left = ArcadeStancePose.Mirror(_rest.Pose).Rotation;
            float rightInward = MathF.Max(ArcadeStancePose.Inward(InFrame(GunInNode, _rightK, false), 8, right, true),
                ArcadeStancePose.Inward(InFrame(RightHandInNode, _rightK, false), RightHandInNode.Length, right, true) + ArcadeStancePose.HandRadius);
            float leftInward = MathF.Max(ArcadeStancePose.Inward(InFrame(GunInNode, _leftK, true), 8, left, false),
                ArcadeStancePose.Inward(InFrame(RightHandInNode, _leftK, true), RightHandInNode.Length, left, false) + ArcadeStancePose.HandRadius);
            _minimumGap = ArcadeStancePose.MinimumGap(rightInward, leftInward);
        }

        internal float MinimumGap => _minimumGap;

        // The free space between the two sides as rendered: the right side's leftmost surface (gun corners,
        // hand joints less HandRadius) minus the left side's rightmost one, in C.
        internal float SurfaceGap(Rendered f)
        {
            RigidPose right = f.RightSight * _rightK.Inverse(), left = f.LeftSight * _leftK.Inverse();
            float rightInner = float.MaxValue, leftInner = float.MinValue;
            foreach (Vector3 p in GunInNode)
            {
                rightInner = MathF.Min(rightInner, right.Transform(p).X);
                leftInner = MathF.Max(leftInner, left.Transform(Mirrored(p)).X);
            }
            foreach (Vector3 p in RightHandInNode)
            {
                rightInner = MathF.Min(rightInner, right.Transform(p).X - ArcadeStancePose.HandRadius);
                leftInner = MathF.Max(leftInner, left.Transform(Mirrored(p)).X + ArcadeStancePose.HandRadius);
            }
            return rightInner - leftInner;
        }

        // OffhandHandPose.ApplyGripTarget: the palm reaches at most the arm's length toward the grip, and the
        // gun is moved by what the palm fell short.
        private void ApplyLeftGripIk(RigidPose c)
        {
            Vector3 grip = c.Inverse().Transform(_left.Transform(GripInNode));
            Vector3 toGrip = grip - LeftShoulder;
            float reach = LeftArmLength * .9999f;
            LeftReachPull = MathF.Max(0f, toGrip.Length() - reach);
            if (LeftReachPull <= 0f) return;
            Vector3 palm = LeftShoulder + Vector3.Normalize(toGrip) * reach;
            _left = new RigidPose(_left.Position + Vector3.Transform(palm - grip, c.Rotation), _left.Rotation);
        }
    }

    // One FixedUpdate tick every other frame (120 fps, 60 Hz physics) and every third frame without an arms tick.
    private static Pass Kind(int frame) => frame % 3 == 2 ? Pass.NoArmsTick : frame % 2 == 0 ? Pass.FixedTick : Pass.Normal;

    private static List<Rendered> Run(Simulation sim, int hipFrames, int focusFrames, Action<int>? atFrame = null)
    {
        for (int i = 0; i < hipFrames; i++) sim.Frame(Kind(i), aim: false);
        var rendered = new List<Rendered>();
        for (int i = 0; i < focusFrames; i++)
        {
            atFrame?.Invoke(i);
            rendered.Add(sim.Frame(Kind(i), aim: true));
        }
        return rendered;
    }

    private static bool Settled(Rendered r) => r.Weight >= 1f;

    // Settled frames whose previous frame was settled too: a frame without an arms tick renders the root
    // EFT built on the previous tick, so the frame in which the weight first reaches 1 may still show the
    // previous weight.
    private static List<Rendered> Steady(List<Rendered> frames)
    {
        var steady = new List<Rendered>();
        for (int i = 1; i < frames.Count; i++)
            if (Settled(frames[i]) && Settled(frames[i - 1])) steady.Add(frames[i]);
        return steady;
    }

    internal static void Run(Action<string, bool> check)
    {
        CheckBothPistolsMove(check);
        CheckSymmetry(check);
        CheckSwayAndRecoil(check);
        CheckLifecycle(check);
        CheckClassic(check);
        CheckReach(check);
    }

    private static void CheckBothPistolsMove(Action<string, bool> check)
    {
        var sim = new Simulation();
        Vector3 hipRight = Vector3.Zero, hipLeft = Vector3.Zero;
        var frames = Run(sim, 30, 90, i => { if (i == 0) { hipRight = sim.HipRightSight; hipLeft = sim.HipLeftSight; } });
        var full = Steady(frames);
        check("Rendered focus: both pistols leave their hip pose by at least 4 cm in every focused frame, arms tick or not; the right lands on hip plus the stance shift and the left is the stance partner, never the palm fallback",
            full.Count > 40 && full.All(f => Vector3.Distance(f.RightSight.Position, hipRight) > .04f
                && Vector3.Distance(f.RightSight.Position, hipRight + sim.Shape.Shift) < 5e-4f
                && Vector3.Distance(f.LeftSight.Position, hipLeft) > .04f && !f.LeftFallback));
        check("Rendered focus: both pistols come in toward the centre, never outward, and the aiming pose raises and pushes them forward",
            full.All(f => f.RightSight.Position.X < hipRight.X - .02f && f.LeftSight.Position.X > hipLeft.X + .02f
                && MathF.Abs(f.RightSight.Position.X - f.LeftSight.Position.X - ArcadeFocus.DefaultSeparation) < 5e-4f
                && MathF.Abs(f.RightSight.Position.Y - hipRight.Y - ArcadeStancePose.AimLift) < 5e-4f
                && MathF.Abs(f.RightSight.Position.Z - hipRight.Z - ArcadeStancePose.AimPush) < 5e-4f));
        // Each sight's step per frame follows the focus weight: at most its whole travel times twice the largest
        // weight step (a frame without an arms tick shows the previous build, so the next one carries two
        // steps). A pop between passes or a fallback/partner switch moves a sight much further at once.
        float worstRight = 0f, worstLeft = 0f, weightStep = 0f;
        for (int i = 1; i < frames.Count; i++)
        {
            worstRight = MathF.Max(worstRight, Vector3.Distance(frames[i].RightSight.Position, frames[i - 1].RightSight.Position));
            worstLeft = MathF.Max(worstLeft, Vector3.Distance(frames[i].LeftSight.Position, frames[i - 1].LeftSight.Position));
            weightStep = MathF.Max(weightStep, frames[i].Weight - frames[i - 1].Weight);
        }
        float rightTravel = Vector3.Distance(full[0].RightSight.Position, hipRight), leftTravel = Vector3.Distance(full[0].LeftSight.Position, hipLeft);
        check("Rendered focus: entering focus moves each sight with the weight, without a pop",
            weightStep > 0f && weightStep < .25f && worstRight <= 2f * weightStep * rightTravel + 1e-4f && worstLeft <= 2f * weightStep * leftTravel + 1e-4f);
    }

    private static void CheckSymmetry(Action<string, bool> check)
    {
        var sim = new Simulation();
        var full = Steady(Run(sim, 30, 90));
        float half = ArcadeFocus.DefaultSeparation * .5f;
        check("Rendered stance: the sights are mirror images about the centre line in position (equal height and depth although the left sight is 12 mm taller on its pistol) and bore",
            full.All(f => MathF.Abs(f.RightSight.Position.X - half) < 5e-4f && MathF.Abs(f.LeftSight.Position.X + half) < 5e-4f
                && MathF.Abs(f.RightSight.Position.Y - f.LeftSight.Position.Y) < 5e-4f && MathF.Abs(f.RightSight.Position.Z - f.LeftSight.Position.Z) < 5e-4f
                && Vector3.Distance(f.LeftBore, new Vector3(-f.RightBore.X, f.RightBore.Y, f.RightBore.Z)) < .002f));

        // The narrowest setting asks for less than the hands and pistols need: the measured geometry decides.
        var narrow = new Simulation { Separation = ArcadeFocus.MinSeparation };
        var tight = Steady(Run(narrow, 30, 90));
        float surface = tight.Count > 0 ? tight.Min(f => narrow.SurfaceGap(f)) : 0f;
        var roomy = new Simulation();
        var roomyFull = Steady(Run(roomy, 30, 90));
        check("Rendered gap: the setting moves both sights symmetrically, the minimum setting opens to the measured minimum gap so hands and pistols keep their clearance, a wider setting is used as set",
            WidensSymmetrically() &&
            tight.Count > 40 && narrow.MinimumGap > ArcadeFocus.MinSeparation
            && tight.All(f => MathF.Abs(f.RightSight.Position.X - f.LeftSight.Position.X - narrow.MinimumGap) < 5e-4f)
            && surface >= ArcadeStancePose.Clearance - 5e-4f
            && roomy.MinimumGap < ArcadeFocus.DefaultSeparation
            && roomyFull.All(f => MathF.Abs(f.RightSight.Position.X - f.LeftSight.Position.X - ArcadeFocus.DefaultSeparation) < 5e-4f));
    }

    // Widening the setting by 4 cm moves the right sight 2 cm right and the left 2 cm left; height and depth are unchanged.
    private static bool WidensSymmetrically()
    {
        var sim = new Simulation();
        var frames = Run(sim, 30, 160, i => sim.Separation = i < 80 ? .10f : .14f);
        Rendered narrow = frames[79], wide = frames[159];
        return Settled(narrow) && Settled(wide)
            && MathF.Abs(wide.RightSight.Position.X - narrow.RightSight.Position.X - .02f) < 5e-4f
            && MathF.Abs(wide.LeftSight.Position.X - narrow.LeftSight.Position.X + .02f) < 5e-4f
            && Vector3.Distance(new Vector3(0f, wide.RightSight.Position.Y, wide.RightSight.Position.Z), new Vector3(0f, narrow.RightSight.Position.Y, narrow.RightSight.Position.Z)) < 5e-4f;
    }

    private static void CheckSwayAndRecoil(Action<string, bool> check)
    {
        var calm = new Simulation();
        var swaying = new Simulation { SwayDegrees = 1.5f };
        var firing = new Simulation { RecoilDegrees = 4f };
        var calmFrames = Run(calm, 30, 90);
        var swayFrames = Run(swaying, 30, 90);
        var fireFrames = Run(firing, 30, 90);
        Vector3 expected = swaying.Shape.LeftSight.Position - swaying.Shape.RightSight.Position;
        bool rigid = true, moved = false, turned = false;
        for (int i = 0; i < swayFrames.Count; i++)
        {
            if (!Settled(swayFrames[i])) continue;
            Rendered f = swayFrames[i];
            rigid &= Vector3.Distance(f.LeftSight.Position - f.RightSight.Position, expected) < 5e-4f
                && Degrees(f.LeftSight.Rotation, ArcadeStancePose.Mirror(f.RightSight).Rotation) < .05f;
            moved |= Vector3.Distance(f.RightSight.Position, calmFrames[i].RightSight.Position) > .002f;
            turned |= Degrees(f.RightSight.Rotation, calmFrames[i].RightSight.Rotation) > .5f;
        }
        check("Rendered sway: EFT's sway carries both pistols the same way and the left turns as the mirror of the right, in frames with and without an arms tick",
            rigid && moved && turned);

        bool independent = true, kicked = false;
        for (int i = 0; i < fireFrames.Count; i++)
        {
            if (!Settled(fireFrames[i])) continue;
            independent &= Vector3.Distance(fireFrames[i].LeftSight.Position, calmFrames[i].LeftSight.Position) < 5e-4f
                && Degrees(fireFrames[i].LeftSight.Rotation, calmFrames[i].LeftSight.Rotation) < .05f;
            kicked |= Degrees(fireFrames[i].RightSight.Rotation, calmFrames[i].RightSight.Rotation) > 1f;
        }
        check("Rendered recoil: the right pistol kicks natively while the left stays on its stance pose", independent && kicked);
    }

    private static void CheckLifecycle(Action<string, bool> check)
    {
        var sim = new Simulation();
        Run(sim, 30, 120);
        bool stable = true;
        for (int i = 0; i < 300; i++)
        {
            var f = sim.Frame(Kind(i), aim: true);
            stable &= MathF.Abs(f.RightSight.Position.X - ArcadeFocus.DefaultSeparation * .5f) < 5e-4f && !f.LeftFallback;
        }
        for (int i = 0; i < 60; i++) sim.Frame(Kind(i), aim: false);
        sim.Frame(Pass.Normal, aim: false);
        check("Rendered lifecycle: 300 focused frames of mixed passes neither accumulate nor lose the shift, and releasing focus leaves EFT's own root build exactly",
            stable && Vector3.Distance(sim.RootLocal.Position, Simulation.EftHipRoot.Position) < 1e-6f && Degrees(sim.RootLocal.Rotation, Simulation.EftHipRoot.Rotation) < 1e-3f);
    }

    private static void CheckClassic(Action<string, bool> check)
    {
        var classic = new Simulation(arcade: false);
        var frames = Run(classic, 30, 90);
        check("Classic: holding the aim key never shifts the right root and never places a stance partner",
            frames.All(f => f.Weight == 0f && !f.LeftFallback) && Vector3.Distance(classic.RootLocal.Position, Simulation.EftHipRoot.Position) < 1e-6f);
    }

    // Both arms are slightly longer than the hip reach needs: the stance must keep the depths equal and the left IK unstretched.
    private static void CheckReach(Action<string, bool> check)
    {
        var probe = new Simulation();
        Run(probe, 30, 1);
        float arm = probe.HipLeftReach / .97f + .01f;
        var both = new Simulation { LeftArmLength = arm };
        var bothFull = Steady(Run(both, 30, 90));
        check("Rendered reach: with a short left arm the stance pulls both pistols back, so the depths stay equal and the left grip IK never moves the gun",
            bothFull.Count > 40 && both.Shape.ReachClamp > .005f && both.LeftReachPull == 0f
            && bothFull.All(f => MathF.Abs(f.RightSight.Position.Z - f.LeftSight.Position.Z) < 5e-4f && MathF.Abs(f.RightSight.Position.Y - f.LeftSight.Position.Y) < 5e-4f));
    }
}
