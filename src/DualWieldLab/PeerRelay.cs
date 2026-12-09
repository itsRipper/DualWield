using System.Collections.Generic;

namespace DualWieldLab;

// Which peers a Fika host forwards DualWield packets to. A peer that cannot parse them (DualWield missing or too old)
// loses every other Fika message of that network poll: NetPacketProcessor throws on an unregistered packet type and
// LiteNetLib's PollEvents has no handler, so players freeze and extracts hang. Fika's own broadcast relays to every
// peer
// before the host parses, so clients send to the host only and it forwards to peers that announced a compatible
// DualWield. Peers are Fika's connection ids (NetPeer.Id).
public sealed class PeerRelay
{
    private readonly List<int> _peers = new List<int>();

    public int Count => _peers.Count;

    public bool Announce(int peer)
    {
        if (_peers.Contains(peer)) return false;
        _peers.Add(peer);
        return true;
    }

    public void Forget(int peer) => _peers.Remove(peer);

    public void Clear() => _peers.Clear();

    public void Recipients(int sender, List<int> into)
    {
        into.Clear();
        foreach (int peer in _peers)
            if (peer != sender) into.Add(peer);
    }
}
