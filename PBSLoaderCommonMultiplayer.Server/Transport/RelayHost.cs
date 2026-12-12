using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Threading;
using LiteNetLib;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Logging;
using PBSLoaderCommonMultiplayer.Server.Session;

namespace PBSLoaderCommonMultiplayer.Server.Transport
{
    /// <summary>Todos os eventos e o tick rodam na thread que chama <see cref="Run"/>.</summary>
    internal sealed class RelayHost : ISessionTransport, IDisposable
    {
        const int DisconnectTimeoutMs = 10_000;
        const int LoopSleepMs = 5;

        readonly EventBasedNetListener _listener = new();
        readonly NetManager _net;
        readonly Dictionary<int, NetPeer> _peers = new();
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly ISessionLog _log;
        readonly ServerConfig _config;

        public RelayHost(ServerConfig config, ISessionLog log, ServerIdentity? identity = null)
        {
            _config = config;
            _log = log;
            _net = new NetManager(_listener)
            {
                UnconnectedMessagesEnabled = true,
                BroadcastReceiveEnabled = true,
                DisconnectTimeout = DisconnectTimeoutMs,
                EnableStatistics = true,
                AutoRecycle = true,
                IPv6Enabled = true,
            };
            Session = new GameSession(config, this, log, () => DateTime.UtcNow, NowMs, identity);
            _listener.ConnectionRequestEvent += OnConnectionRequest;
            _listener.PeerConnectedEvent += peer => _peers[peer.Id] = peer;
            _listener.PeerDisconnectedEvent += OnPeerDisconnected;
            _listener.NetworkReceiveEvent += OnReceive;
            _listener.NetworkReceiveUnconnectedEvent += OnReceiveUnconnected;
        }

        public GameSession Session { get; }

        public int Port => _net.LocalPort;

        public NetStatistics Statistics => _net.Statistics;

        long NowMs => _clock.ElapsedMilliseconds;

        public void Start()
        {
            if (!_net.Start(_config.Port)) throw new InvalidOperationException($"porta UDP {_config.Port} indisponível");
            _log.Write(new SessionEvent(DateTime.UtcNow, "server_started", Reason: $"port {Port}, map {_config.MapName}"));
        }

        public void Run(CancellationToken cancel, Action<long>? everyLoop = null)
        {
            while (!cancel.IsCancellationRequested)
            {
                RunOnce();
                everyLoop?.Invoke(NowMs);
                Thread.Sleep(LoopSleepMs);
            }
        }

        public void RunOnce()
        {
            _net.PollEvents();
            Session.Tick(NowMs);
        }

        void OnConnectionRequest(ConnectionRequest request)
        {
            IPAddress address = request.RemoteEndPoint.Address;
            ConnectionDecision decision = Session.EvaluateConnection(address, request.Data.GetRemainingBytesSpan(), NowMs);
            if (!decision.Accepted)
            {
                request.Reject(new Rejected(decision.Reason).Encode());
                return;
            }
            NetPeer peer = request.Accept();
            _peers[peer.Id] = peer;
            Session.OnConnected(peer.Id, address, decision.Name, NowMs);
        }

        void OnPeerDisconnected(NetPeer peer, DisconnectInfo info)
        {
            _peers.Remove(peer.Id);
            Session.OnDisconnected(peer.Id);
        }

        void OnReceive(NetPeer peer, NetPacketReader reader, byte channel, DeliveryMethod method) =>
            Session.OnPacket(peer.Id, reader.GetRemainingBytesSpan(), NowMs);

        void OnReceiveUnconnected(IPEndPoint endPoint, NetPacketReader reader, UnconnectedMessageType type)
        {
            if (type is not (UnconnectedMessageType.BasicMessage or UnconnectedMessageType.Broadcast)) return;
            byte[]? answer = Session.AnswerInfoRequest(endPoint.Address, reader.GetRemainingBytesSpan(), NowMs);
            if (answer != null) _net.SendUnconnectedMessage(answer, endPoint);
        }

        void ISessionTransport.Send(int peerId, byte[] packet, Delivery delivery)
        {
            if (!_peers.TryGetValue(peerId, out NetPeer? peer)) return;
            try
            {
                peer.Send(packet, delivery == Delivery.ReliableOrdered ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Unreliable);
            }
            catch (TooBigPacketException)
            {
                // O MTU do par pode encolher depois de montado o lote; perder um snapshot é aceitável, derrubar o laço não.
                Session.Stats.SendFailures++;
            }
        }

        int ISessionTransport.MaxUnreliableBytes(int peerId) =>
            _peers.TryGetValue(peerId, out NetPeer? peer)
                ? peer.GetMaxSinglePacketSize(DeliveryMethod.Unreliable)
                : ProtocolLimits.MaxBatchBytes;

        void ISessionTransport.Disconnect(int peerId, byte[] reason)
        {
            if (_peers.TryGetValue(peerId, out NetPeer? peer)) _net.DisconnectPeer(peer, reason);
        }

        public void Dispose()
        {
            Session.Shutdown();
            _net.PollEvents();
            _net.Stop(true);
            _log.Write(new SessionEvent(DateTime.UtcNow, "server_stopped"));
        }
    }
}
