namespace DualWieldLab;

internal static class NativeFeed
{
    internal static bool Feeds(bool chamberEmpty, int magazineCount, bool ammoCompatible)
        => chamberEmpty && magazineCount > 0 && ammoCompatible;
}
