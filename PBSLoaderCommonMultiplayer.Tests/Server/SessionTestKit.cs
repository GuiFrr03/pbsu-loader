using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Logging;
using PBSLoaderCommonMultiplayer.Server.Session;
using PBSLoaderCommonMultiplayer.Tests.Protocol;

namespace PBSLoaderCommonMultiplayer.Tests.Server
{
    internal sealed class FakeTransport : ISessionTransport
    {
        public readonly List<(int Peer, byte[] Packet, Delivery Delivery)> Sent = new();
        public readonly List<(int Peer, RejectReason Reason)> Disconnected = new();

        public void Send(int peerId, byte[] packet, Delivery delivery) => Sent.Add((peerId, packet, delivery));

        public void Disconnect(int peerId, byte[] reason) => Disconnected.Add((peerId, Rejected.Decode(reason).Reason));

        public int MaxUnreliableBytesValue = 1000;

        public int MaxUnreliableBytes(int peerId) => MaxUnreliableBytesValue;

        public IEnumerable<byte[]> To(int peer, MessageType type) =>
            Sent.Where(s => s.Peer == peer && MessageCodec.PeekType(s.Packet) == type).Select(s => s.Packet);

        public void Clear()
        {
            Sent.Clear();
            Disconnected.Clear();
        }
    }

    internal sealed class MemoryLog : ISessionLog
    {
        public readonly List<SessionEvent> Events = new();

        public void Write(SessionEvent entry) => Events.Add(entry);

        public IEnumerable<string> Operations => Events.Select(e => e.Operation);
    }

    internal sealed class SessionHarness
    {
        public readonly FakeTransport Transport = new();
        public readonly MemoryLog Log = new();
        public readonly GameSession Session;
        public readonly ServerConfig Config;
        public long Now = 1_000;
        int _nextPeer = 1;

        public SessionHarness(string password = "", int maxPlayers = 32, int maxPerAddress = 4, bool sharedMapRandom = true, bool rides = true)
        {
            Config = new ServerConfig("Teste", 7777, maxPlayers, maxPerAddress, password, "GraficosLab", "logs") { SharedMapRandom = sharedMapRandom, Rides = rides };
            Session = new GameSession(Config, Transport, Log, () => new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc), Now);
        }

        public static IPAddress Address(int last) => IPAddress.Parse($"10.0.0.{last}");

        /// <summary>Conecta um par até o Challenge; devolve o id do par, ou -1 se recusado.</summary>
        public int Connect(string name = "Ana", IPAddress? address = null)
        {
            address ??= Address(_nextPeer);
            ConnectionDecision decision = Session.EvaluateConnection(address, new Hello(ProtocolLimits.Version, name).Encode(), Now);
            if (!decision.Accepted) return -1;
            int peer = _nextPeer++;
            Session.OnConnected(peer, address, decision.Name, Now);
            return peer;
        }

        public byte[] NonceOf(int peer) => Challenge.Decode(Transport.To(peer, MessageType.Challenge).Last()).Nonce;

        public int Join(string name = "Ana", string password = "", VehicleChoice? vehicle = null, IPAddress? address = null)
        {
            int peer = Connect(name, address);
            byte[] proof = password.Length == 0 ? Array.Empty<byte>() : PasswordProof.Compute(PasswordProof.DeriveKey(password), NonceOf(peer));
            Session.OnPacket(peer, new Join(proof, vehicle ?? MessageTests.Bus).Encode(), Now);
            return peer;
        }

        public ushort IdOf(int peer) => Welcome.Decode(Transport.To(peer, MessageType.Welcome).Last()).PlayerId;
    }
}
