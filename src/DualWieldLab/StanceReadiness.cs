namespace DualWieldLab;

internal enum StanceBlock { None, NotIdle, Sprinting, Drawing, NotAllowed }

// Why the right pistol's hip pose may not be measured as the stance rest right now. Recoil is not a
// reason: the plugin takes it off the sample, because EFT does not guarantee that it returns to zero.
internal static class StanceReadiness
{
    internal static StanceBlock RestBlock(bool rightIdle, bool sprinting, bool drawing, bool allowed)
        => !rightIdle ? StanceBlock.NotIdle
            : sprinting ? StanceBlock.Sprinting
            : drawing ? StanceBlock.Drawing
            : !allowed ? StanceBlock.NotAllowed
            : StanceBlock.None;
}
