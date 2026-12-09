using System.Numerics;
using DualWieldLab;

// In Arcade the right pistol's fire-mode clip must not drag the left pistol and hand with it, although every
// Arcade placement of the left follows the right gun. ArcadeSelectorHold keeps the left where it was in the
// look frame for the clip, driven here through a clip of 40 frames while the player turns and walks.
internal static class SelectorHoldChecks
{
    private static float Distance(Vector3 a, Vector3 b) => Vector3.Distance(a, b);

    private static float Degrees(Quaternion a, Quaternion b)
        => 2f * MathF.Acos(MathF.Min(1f, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))))) * 180f / MathF.PI;

    // The look frame of a player at frame f: walking forward 4 cm and turning 1.5 degrees per frame.
    private static RigidPose View(int f)
        => new RigidPose(new Vector3(0.04f * f, 1.6f, 0f), Quaternion.CreateFromYawPitchRoll(1.5f * f * MathF.PI / 180f, 0f, 0f));

    internal static void Run(Action<string, bool> check)
    {
        const int Start = 100;
        RigidPose view = View(Start);
        RigidPose gunInView = new RigidPose(new Vector3(-0.09f, -0.05f, 0.42f), Quaternion.CreateFromYawPitchRoll(0.1f, 0f, -0.05f));
        RigidPose handInGun = new RigidPose(new Vector3(0.01f, -0.06f, -0.03f), Quaternion.CreateFromYawPitchRoll(0f, 0.3f, 0.2f));
        Vector3 elbowInGun = new Vector3(-0.08f, -0.2f, -0.25f);
        RigidPose gun = view * gunInView, hand = gun * handInGun;

        var hold = new ArcadeSelectorHold();
        bool emptyBefore = !hold.Holds(Start);
        hold.Record(Start, view, gun, hand, gun.Transform(elbowInGun), carried: true);

        // The clip: the right gun moves; the left is placed from the hold in every pass, two passes per frame.
        float gunDrift = 0f, gunTurn = 0f, handDrift = 0f, handTurn = 0f, elbowDrift = 0f;
        bool heldThroughout = true, carried = true;
        for (int f = Start + 1; f <= Start + 40; f++)
            for (int pass = 0; pass < 2; pass++)
            {
                heldThroughout &= hold.Holds(f);
                carried &= hold.Place(f, View(f), out RigidPose g, out RigidPose h, out Vector3 e);
                RigidPose expected = View(f) * gunInView;
                gunDrift = MathF.Max(gunDrift, Distance(g.Position, expected.Position));
                gunTurn = MathF.Max(gunTurn, Degrees(g.Rotation, expected.Rotation));
                RigidPose expectedHand = expected * handInGun;
                handDrift = MathF.Max(handDrift, Distance(h.Position, expectedHand.Position));
                handTurn = MathF.Max(handTurn, Degrees(h.Rotation, expectedHand.Rotation));
                elbowDrift = MathF.Max(elbowDrift, Distance(e, expected.Transform(elbowInGun)));
            }
        check("Selector hold: through a 40-frame clip while turning and walking, the left gun, hand and elbow keep their place in the view and the focus carry is kept",
            emptyBefore && heldThroughout && carried && gunDrift < 1e-4f && gunTurn < .01f && handDrift < 1e-4f && handTurn < .01f && elbowDrift < 1e-4f);

        int resumed = Start + 41;
        bool staleNotHeld = !hold.Holds(resumed + 1);
        hold.Record(resumed, View(resumed), View(resumed) * gunInView, View(resumed) * gunInView * handInGun, default, carried: false);
        bool hipLeavesHand = hold.Holds(resumed + 1) && !hold.Place(resumed + 1, View(resumed + 1), out _, out _, out _);
        hold.Forget();
        check("Selector hold: a placement two frames old is not held, at the hip the hand is left to the grip solve, unpairing forgets the hold",
            staleNotHeld && hipLeavesHand && !hold.Holds(resumed + 1));
    }
}
