using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using LiteNetLib;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Host;
using PBSLoaderCommonMultiplayer.Protocol.Security;

namespace PBSLoaderCommonMultiplayer.Client
{
    internal sealed record ShareableAddress(string Label, string AddressText, int Priority);

    /// <summary>
    /// Host UDP embutido no próprio jogo para salas privadas P2P (LAN / Radmin VPN / Hamachi).
    /// Roda na thread principal em <see cref="Tick"/> sem precisar abrir <c>mp-servidor</c> nem configurar catálogo.
    /// </summary>
    internal sealed class PrivateRoomHost : IPrivateHostTransport, IDisposable
    {
        const int DisconnectTimeoutMs = 30_000;
        const int MaxReliableQueue = 16;

        readonly EventBasedNetListener _listener = new();
        readonly NetManager _net;
        readonly Dictionary<int, NetPeer> _peers = new();
        readonly PrivateRoomEngine _engine;
        readonly ServerIdentity _identity;
        bool _disposed;

        PrivateRoomHost(PrivateRoomConfig config, int port, ServerIdentity identity, long nowMs)
        {
            Port = port;
            _identity = identity;
            _engine = new PrivateRoomEngine(this, identity, config, nowMs);
            _net = new NetManager(_listener)
            {
                IPv6Enabled = true,
                AutoRecycle = true,
                UnconnectedMessagesEnabled = true,
                BroadcastReceiveEnabled = true,
                DisconnectTimeout = DisconnectTimeoutMs,
            };

            _listener.NetworkReceiveUnconnectedEvent += (endPoint, reader, messageType) =>
            {
                if (messageType is not (UnconnectedMessageType.BasicMessage or UnconnectedMessageType.Broadcast)) return;
                byte[]? reply = _engine.HandleUnconnectedInfo(reader.GetRemainingBytesSpan());
                if (reply != null) _net.SendUnconnectedMessage(reply, endPoint);
            };

            _listener.ConnectionRequestEvent += request =>
            {
                byte[] hello = request.Data.AvailableBytes > 0 ? request.Data.GetRemainingBytes() : Array.Empty<byte>();
                int tempId = request.RemoteEndPoint.GetHashCode();
                byte[]? rejected = _engine.AcceptConnection(tempId, hello, JoinFlow.NowMs);
                if (rejected != null)
                {
                    request.Reject(rejected);
                    return;
                }
                NetPeer? peer = request.Accept();
                if (peer == null)
                {
                    _engine.OnPeerDisconnected(tempId);
                    return;
                }
                if (peer.Id != tempId)
                {
                    // Reassocia sob o Id definitivo do LiteNetLib antes de enviar o Challenge.
                    _engine.OnPeerDisconnected(tempId);
                    byte[]? retry = _engine.AcceptConnection(peer.Id, hello, JoinFlow.NowMs);
                    if (retry != null)
                    {
                        peer.Disconnect(retry);
                        return;
                    }
                }
                _peers[peer.Id] = peer;
                _engine.OnPeerConnected(peer.Id);
            };

            _listener.NetworkReceiveEvent += (peer, reader, channel, method) =>
            {
                _engine.OnPacket(peer.Id, reader.GetRemainingBytesSpan(), JoinFlow.NowMs);
            };

            _listener.PeerDisconnectedEvent += (peer, info) =>
            {
                _peers.Remove(peer.Id);
                _engine.OnPeerDisconnected(peer.Id);
            };

            if (!_net.Start(port))
                throw new InvalidOperationException($"Não foi possível abrir a porta UDP {port}. Tente outra porta.");
        }

        internal int Port { get; }
        internal PrivateRoomConfig Config => _engine.Config;
        internal byte[] PublicKey => _engine.PublicKey;
        internal int JoinedCount => _engine.JoinedCount;
        internal IPEndPoint LoopbackEndPoint => new(IPAddress.Loopback, Port);

        internal static PrivateRoomHost Start(PrivateRoomConfig config, int port, string modDataRoot, long nowMs)
        {
            string keyPath = Path.Combine(modDataRoot, "host_identidade.key");
            ServerIdentity identity = ServerIdentity.LoadOrCreate(keyPath);
            var host = new PrivateRoomHost(config, port, identity, nowMs);
            MelonLogger.Msg($"[Multiplayer] sala privada \"{config.RoomName}\" aberta na porta UDP {port} (mapa: {config.MapName})");
            return host;
        }

        internal void Tick(long nowMs)
        {
            if (_disposed) return;
            _net.PollEvents();
            _engine.Tick(nowMs);
        }

        internal bool Kick(ushort playerId) => !_disposed && _engine.Kick(playerId);

        public void Send(int peerId, byte[] packet, bool reliable)
        {
            if (_peers.TryGetValue(peerId, out NetPeer? peer))
                peer.Send(packet, reliable ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Unreliable);
        }

        public void Disconnect(int peerId, byte[]? reasonPacket)
        {
            if (!_peers.TryGetValue(peerId, out NetPeer? peer)) return;
            if (reasonPacket != null && reasonPacket.Length > 0) peer.Disconnect(reasonPacket);
            else peer.Disconnect();
            _peers.Remove(peerId);
        }

        public bool CanSendReliable(int peerId) =>
            _peers.TryGetValue(peerId, out NetPeer? peer) && peer.GetPacketsCountInReliableQueue(0, true) < MaxReliableQueue;

        /// <summary>
        /// Lista os endereços IPv4 ativos da máquina ordenados por utilidade para compartilhar com amigos
        /// (Radmin VPN 26.x, Hamachi 25.x, Tailscale 100.x e rede local 192.168.x / 10.x).
        /// </summary>
        internal static IReadOnlyList<ShareableAddress> DetectShareAddresses(int port)
        {
            var found = new List<ShareableAddress>();
            try
            {
                foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (UnicastIPAddressInformation uni in nic.GetIPProperties().UnicastAddresses)
                    {
                        IPAddress ip = uni.Address;
                        if (ip.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(ip)) continue;
                        byte[] b = ip.GetAddressBytes();
                        if (b[0] == 169 && b[1] == 254) continue; // link-local sem DHCP

                        (string label, int priority) = ClassifyAddress(b, nic.Name, nic.Description);
                        string addr = port == Protocol.Servers.ServerAddress.DefaultPort ? ip.ToString() : $"{ip}:{port}";
                        found.Add(new ShareableAddress(label, addr, priority));
                    }
                }
            }
            catch
            {
            }

            return found
                .OrderBy(a => a.Priority)
                .ThenBy(a => a.AddressText, StringComparer.Ordinal)
                .ToList();
        }

        static (string Label, int Priority) ClassifyAddress(byte[] b, string name, string desc)
        {
            string info = (name + " " + desc).ToLowerInvariant();
            if (b[0] == 26 || info.Contains("radmin")) return ("Radmin VPN", 1);
            if (b[0] == 25 || info.Contains("hamachi")) return ("Hamachi", 2);
            if ((b[0] == 100 && b[1] >= 64 && b[1] <= 127) || info.Contains("tailscale")) return ("Tailscale", 3);
            if (info.Contains("zerotier")) return ("ZeroTier", 4);
            if (b[0] == 192 && b[1] == 168) return ("Rede local", 5);
            if (b[0] == 10) return ("Rede local", 6);
            if (b[0] == 172 && b[1] >= 16 && b[1] <= 31) return ("Rede local", 7);
            return ("IPv4", 8);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            MelonLogger.Msg($"[Multiplayer] encerrando sala privada \"{_engine.Config.RoomName}\"");
            _engine.Shutdown();
            _net.Stop(true);
            _peers.Clear();
            _identity.Dispose();
        }
    }
}
