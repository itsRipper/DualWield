using System;
using System.Diagnostics;
using System.IO;

namespace DualWieldLab;

internal static class SupportedGame
{
    internal const string Build = "0.16.9.40743";
    private static readonly Guid Inspected = new Guid("cc2d80b0-6d5b-4cb1-a581-6d2cc901d4c7");

    internal static string Running()
    {
        // The numeric fields: under the game's Mono runtime the FileVersion string loses its last digit.
        try
        {
            var v = FileVersionInfo.GetVersionInfo(Path.Combine(BepInEx.Paths.GameRootPath, "EscapeFromTarkov.exe"));
            return v.FileMajorPart + "." + v.FileMinorPart + "." + v.FileBuildPart + "." + v.FilePrivatePart;
        }
        catch { return "unknown"; }
    }

    internal static bool IsSupported(Type eftType)
        => Running() == Build || eftType.Assembly.ManifestModule.ModuleVersionId == Inspected;
}
