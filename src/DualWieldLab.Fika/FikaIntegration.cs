using System;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace DualWieldLab.Fika;

// DualWield's Fika network layer, deliberately not a BepInEx plugin: BepInEx never loads an assembly that does not
// reference BepInPlugin, so without Fika it never enters the game. A loaded assembly with unresolvable Fika references
// breaks the game's JSON converter discovery and raids cannot start. FikaIntegrationLoader loads it once a supported
// Fika is loaded. Never reference BepInEx.BepInPlugin here (also indirectly, e.g. via PluginInfo.Metadata).
public sealed class FikaIntegration : MonoBehaviour
{
    private FikaBridge? _bridge;
    private Harmony? _harmony;
    private ManualLogSource? _log;

    private const int RequiredApi = 4;

    private void Awake()
    {
        _log = BepInEx.Logging.Logger.CreateLogSource("DualWield Fika");
        try
        {
            if (DualWieldNetwork.ApiVersion != RequiredApi)
                throw new InvalidOperationException("DualWieldLab.dll has network API " + DualWieldNetwork.ApiVersion + ", DualWieldLab.Fika.dll needs " + RequiredApi
                    + ". Both files must come from the same DualWield package.");
            _harmony = new Harmony("itsripper.dualwield.fika");
            ObservedPass.Install(_harmony);
            _bridge = new FikaBridge(_log);
            _log.LogInfo("DualWield Fika integration loaded (protocol " + DualWieldProtocol.Version + ").");
        }
        catch (Exception e)
        {
            _harmony?.UnpatchSelf();
            DualWieldNetwork.ReplicationReady = false;
            _log.LogError("DualWield Fika integration not started, dual wielding stays off in Fika raids: "
                + (e is InvalidOperationException ? e.Message : e.ToString()));
            enabled = false;
        }
    }

    private void Update() => _bridge?.Update();
}
