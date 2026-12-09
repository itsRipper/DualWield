using System;
using System.IO;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using UnityEngine;

namespace DualWieldLab;

// Reflection only: that assembly references Fika.Core and is not a BepInEx plugin, so no Fika type is referenced here.
internal static class FikaIntegrationLoader
{
    internal const string FikaGuid = NetworkSessionPolicy.FikaCoreGuid;
    internal const string FileName = "DualWieldLab.Fika.dll";
    internal const string EntryType = "DualWieldLab.Fika.FikaIntegration";
    internal static readonly Version TestedFika = new Version(2, 4);

    // Called from Start, after every Awake: BepInEx lists a plugin in PluginInfos only once loaded, so Fika may be
    // missing during Awake.
    internal static void TryStart(GameObject host, ManualLogSource log)
    {
        if (!Chainloader.PluginInfos.TryGetValue(FikaGuid, out PluginInfo fika) || fika.Instance == null) return;
        Version version = fika.Metadata.Version;
        if (version.Major != TestedFika.Major || version.Minor != TestedFika.Minor)
        {
            DualWieldNetwork.ReplicationReady = false;
            log.LogError("Fika " + version + " is installed; this DualWield build supports Fika " + TestedFika + ".x (SPT 4.1). Dual wielding stays off in Fika raids.");
            return;
        }
        string path = Path.Combine(Path.GetDirectoryName(typeof(FikaIntegrationLoader).Assembly.Location) ?? "", FileName);
        if (!File.Exists(path))
        {
            log.LogError("Fika is installed but " + FileName + " is missing next to DualWieldLab.dll; dual wielding stays off in Fika raids. Reinstall the DualWield package.");
            return;
        }
        try
        {
            Type entry = Assembly.LoadFile(path).GetType(EntryType, throwOnError: true);
            host.AddComponent(entry);
        }
        catch (Exception e)
        {
            DualWieldNetwork.ReplicationReady = false;
            log.LogError("DualWield's Fika integration could not be loaded; dual wielding stays off in Fika raids: " + e);
        }
    }
}
