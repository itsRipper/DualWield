using EFT;
using UnityEngine;

namespace DualWieldLab;

// Arm bones are overwritten after each native pass and restored before the next, like LeftArmHandoff.
internal sealed class ArcadeReloadHold
{
    private readonly NativeArmRetarget _arms;
    private readonly Quaternion[] _left, _right;
    private readonly PrimaryPistolCarry _carry;
    internal bool Finished { get; private set; }

    private ArcadeReloadHold(NativeArmRetarget arms, Quaternion[] left, Quaternion[] right, PrimaryPistolCarry carry)
    { _arms = arms; _left = left; _right = right; _carry = carry; }

    internal static ArcadeReloadHold? TryCreate(Player player, Quaternion[] left, Quaternion[] right, Transform? weapon, out string reason)
    {
        reason = "";
        if (weapon == null) { reason = "no_weapon_node"; return null; }
        try
        {
            var arms = NativeArmRetarget.Create(player);
            if (arms.ChainLength != left.Length || arms.RightChainLength != right.Length)
            {
                arms.Restore();
                reason = "arm_chain_mismatch";
                return null;
            }
            return new ArcadeReloadHold(arms, (Quaternion[])left.Clone(), (Quaternion[])right.Clone(), new PrimaryPistolCarry(weapon));
        }
        catch (System.InvalidOperationException e) { reason = e.Message; return null; }
    }

    internal void BeforeNativePose()
    {
        _arms.RestoreBeforeNativePose();
        _carry.BeforeNativePose();
    }

    internal void Apply()
    {
        if (Finished) return;
        _carry.Capture(_arms.RightPalm);
        _arms.BlendLeftFrom(_left, 0f);
        _arms.BlendRightFrom(_right, 0f);
        _carry.Follow(_arms.RightPalm, false);
    }

    internal void Restore()
    {
        if (Finished) return;
        Finished = true;
        _carry.Restore();
        _arms.Restore();
    }
}
