using System;
using System.Collections.Generic;
using BepInEx.Logging;
using EFT;
using Fika.Core.Main.Components;
using Fika.Core.Main.Players;
using Fika.Core.Main.Utils;
using Fika.Core.Modding;
using Fika.Core.Modding.Events;
using Fika.Core.Networking;
using Fika.Core.Networking.LiteNetLib;
using UnityEngine;

namespace DualWieldLab.Fika;

// Constructed by FikaIntegration only once Fika is loaded, so Fika.Core is never loaded in standalone SPT. Fika
// replicates everything native; this layer adds only the second pistol, its shots and state native Shot changes without
// an inventory operation. Relay rules: PeerRelay.
internal sealed class FikaBridge
{
    private readonly ManualLogSource Logger;

    internal FikaBridge(ManualLogSource logger)
    {
        Logger = logger;
        FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerCreatedEvent>(OnManagerCreated);
        FikaEventDispatcher.SubscribeEvent<FikaNetworkManagerDestroyedEvent>(OnManagerDestroyed);
        FikaEventDispatcher.SubscribeEvent<FikaRaidStartedEvent>(OnRaidStarted);
        FikaEventDispatcher.SubscribeEvent<PeerDisconnectedEvent>(OnPeerDisconnected);
        DualWieldNetwork.LocalStateChanged += OnLocalState;
        DualWieldNetwork.LocalShot += OnLocalShot;
    }
    private IFikaNetworkManager? _manager;
    private readonly Dictionary<int, DualWieldStatePacket> _latest = new Dictionary<int, DualWieldStatePacket>();
    private readonly Dictionary<int, Player> _appliedTo = new Dictionary<int, Player>();
    private readonly List<int> _pending = new List<int>();
    private readonly PeerRelay _relay = new PeerRelay();
    private readonly List<int> _recipients = new List<int>();
    private float _nextSweep;
    private bool _versionWarned;
    private int _sentState, _sentShot, _sentRequest, _recvState, _recvShot, _recvRequest, _ignoredOwn, _unknownPlayer, _rejectedVersion, _sendFailures, _forwarded;

    private void OnManagerCreated(FikaNetworkManagerCreatedEvent e)
    {
        try
        {
            _manager = e.Manager;
            _manager.RegisterPacket<DualWieldStatePacket, NetPeer>(OnStatePacket);
            _manager.RegisterPacket<DualWieldStateRequestPacket, NetPeer>(OnRequestPacket);
            _latest.Clear(); _appliedTo.Clear(); _relay.Clear();
            _sentState = _sentShot = _sentRequest = _recvState = _recvShot = _recvRequest = _ignoredOwn = _unknownPlayer = _rejectedVersion = _sendFailures = _forwarded = 0;
            DualWieldNetwork.ReplicationReady = true;
            Logger.LogInfo("DualWield packets registered (" + (FikaBackendUtils.IsServer ? "host" : "client") + ").");
        }
        catch (Exception ex)
        {
            _manager = null;
            DualWieldNetwork.ReplicationReady = false;
            Logger.LogError("DualWield packets could not be registered; dual wielding stays off in this raid: " + ex);
        }
    }

    private void OnManagerDestroyed(FikaNetworkManagerDestroyedEvent e)
    {
        LogStats();
        _manager = null;
        DualWieldNetwork.ReplicationReady = false;
        DualWieldNetwork.ForgetAllRemote();
        _latest.Clear(); _appliedTo.Clear(); _relay.Clear();
    }

    private void OnRaidStarted(FikaRaidStartedEvent e)
    {
        if (!FikaBackendUtils.IsServer) RequestStates();
        SendOwnState();
    }

    private void OnPeerDisconnected(PeerDisconnectedEvent e)
    {
        if (FikaBackendUtils.IsServer && e.Peer != null) _relay.Forget(e.Peer.Id);
    }

    private void RequestStates()
    {
        if (_manager == null || !TryGetMyNetId(out int netId)) return;
        var packet = new DualWieldStateRequestPacket { Version = DualWieldProtocol.Version, NetId = netId };
        _manager.SendData(ref packet, DeliveryMethod.ReliableOrdered, broadcast: false);
        _sentRequest++;
    }

    private void SendOwnState()
    {
        OnLocalState(DualWieldNetwork.CurrentLocalState());
    }

    private void OnLocalState(OffhandSnapshot state) => Send(state, hasShot: false, default);

    private void OnLocalShot(OffhandSnapshot state, OffhandShot shot) => Send(state, hasShot: true, shot);

    private void Send(OffhandSnapshot state, bool hasShot, OffhandShot shot)
    {
        if (_manager == null || !TryGetMyNetId(out int netId)) return;
        var packet = new DualWieldStatePacket { Version = DualWieldProtocol.Version, NetId = netId, State = state, HasShot = hasShot, Shot = shot };
        try
        {
            if (FikaBackendUtils.IsServer) Forward(ref packet, sender: -1);
            else _manager.SendData(ref packet, DeliveryMethod.ReliableOrdered, broadcast: false);
            if (hasShot) _sentShot++; else _sentState++;
        }
        catch (Exception e) { _sendFailures++; Logger.LogWarning("DualWield state could not be sent: " + e.Message); }
    }

    private void Forward(ref DualWieldStatePacket packet, int sender)
    {
        _relay.Recipients(sender, _recipients);
        foreach (int id in _recipients)
        {
            NetPeer peer = _manager!.GetPeerById(id);
            if (peer == null) { _relay.Forget(id); continue; }
            _manager.SendDataToPeer(ref packet, DeliveryMethod.ReliableOrdered, peer);
            if (sender >= 0) _forwarded++;
        }
    }

    private void OnRequestPacket(DualWieldStateRequestPacket packet, NetPeer peer)
    {
        _recvRequest++;
        if (_manager == null || !FikaBackendUtils.IsServer || !CompatibleVersion(packet.Version)) return;
        Announce(peer);
        if (TryGetMyNetId(out int netId))
        {
            var own = new DualWieldStatePacket { Version = DualWieldProtocol.Version, NetId = netId, State = DualWieldNetwork.CurrentLocalState() };
            _manager.SendDataToPeer(ref own, DeliveryMethod.ReliableOrdered, peer);
        }
        foreach (var entry in _latest)
        {
            if (entry.Key == packet.NetId) continue;
            DualWieldStatePacket latest = entry.Value;
            _manager.SendDataToPeer(ref latest, DeliveryMethod.ReliableOrdered, peer);
        }
    }

    private void Announce(NetPeer peer)
    {
        if (peer != null && _relay.Announce(peer.Id))
            Logger.LogInfo("DW_NET_PEER peer=" + peer.Id + " runs DualWield protocol " + DualWieldProtocol.Version + " (receiving peers: " + _relay.Count + ")");
    }

    private void OnStatePacket(DualWieldStatePacket packet, NetPeer peer)
    {
        if (packet.HasShot) _recvShot++; else _recvState++;
        if (!CompatibleVersion(packet.Version)) return;
        if (FikaBackendUtils.IsServer)
        {
            Announce(peer);
            Forward(ref packet, peer != null ? peer.Id : -1);
        }
        if (TryGetMyNetId(out int mine) && mine == packet.NetId) { _ignoredOwn++; return; }
        DualWieldStatePacket latest = packet;
        latest.HasShot = false;
        _latest[packet.NetId] = latest;
        if (!TryGetPlayer(packet.NetId, out Player player)) { _unknownPlayer++; _appliedTo.Remove(packet.NetId); return; }
        if (packet.HasShot) DualWieldNetwork.ApplyRemoteShot(player, packet.State, packet.Shot);
        else DualWieldNetwork.ApplyRemoteState(player, packet.State);
        _appliedTo[packet.NetId] = player;
    }

    internal void Update()
    {
        if (_latest.Count == 0 || Time.unscaledTime < _nextSweep) return;
        _nextSweep = Time.unscaledTime + .5f;
        _pending.Clear();
        foreach (var entry in _latest)
            if (TryGetPlayer(entry.Key, out Player player) && (!_appliedTo.TryGetValue(entry.Key, out Player applied) || applied != player))
                _pending.Add(entry.Key);
        foreach (int netId in _pending)
            if (TryGetPlayer(netId, out Player player))
            {
                DualWieldNetwork.ApplyRemoteState(player, _latest[netId].State);
                _appliedTo[netId] = player;
            }
    }

    private void LogStats()
    {
        Logger.LogInfo("DW_NET_STATS sent state=" + _sentState + " shot=" + _sentShot + " request=" + _sentRequest + " failed=" + _sendFailures
            + " forwarded=" + _forwarded + " receiving_peers=" + _relay.Count
            + " | received state=" + _recvState + " shot=" + _recvShot + " request=" + _recvRequest
            + " own=" + _ignoredOwn + " unknown_player=" + _unknownPlayer + " other_version=" + _rejectedVersion + " (raid ended)");
    }

    private bool CompatibleVersion(byte version)
    {
        if (version == DualWieldProtocol.Version) return true;
        _rejectedVersion++;
        if (!_versionWarned)
        {
            _versionWarned = true;
            Logger.LogWarning("A peer runs DualWield network protocol " + version + " (this machine: " + DualWieldProtocol.Version
                + "); its left pistol is not shown. Every player needs the same DualWield version.");
        }
        return false;
    }

    private static bool TryGetMyNetId(out int netId)
    {
        netId = 0;
        if (!CoopHandler.TryGetCoopHandler(out CoopHandler handler) || handler.MyPlayer == null) return false;
        netId = handler.MyPlayer.NetId;
        return true;
    }

    private static bool TryGetPlayer(int netId, out Player player)
    {
        player = null!;
        if (!CoopHandler.TryGetCoopHandler(out CoopHandler handler) || !handler.Players.TryGetValue(netId, out FikaPlayer fikaPlayer) || fikaPlayer == null)
            return false;
        player = fikaPlayer;
        return !fikaPlayer.IsYourPlayer;
    }
}
