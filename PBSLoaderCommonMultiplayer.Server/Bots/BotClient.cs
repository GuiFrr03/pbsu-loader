using System;
using System.Collections.Generic;
using System.Net;
using System.Numerics;
using LiteNetLib;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;

namespace PBSLoaderCommonMultiplayer.Server.Bots
{
    internal sealed class BotClient : IDisposable
    {
        readonly EventBasedNetListener _listener = new();
        readonly NetManager _net;
        readonly string _password;
        readonly Vector3 _center;
        readonly float _radius;
        readonly float _phase;
        NetPeer? _server;
        uint _sequence;
        long _nextSnapshotMs;

        public BotClient(int index, string password, Vector3 center, float radius)
        {
            Index = index;
            _password = password;
            _center = center;
            _radius = radius;
            _phase = index * 0.7f;
            _net = new NetManager(_listener) { EnableStatistics = true, AutoRecycle = true };
            _listener.NetworkReceiveEvent += (peer, reader, channel, method) => OnReceive(reader.GetRemainingBytesSpan());
            _listener.PeerDisconnectedEvent += (peer, info) => OnDisconnected(info);
        }

        public int Index { get; }
        public ushort? PlayerId { get; private set; }
        public RejectReason? RejectedWith { get; private set; }
        public bool Disconnected { get; private set; }
        public long SnapshotsReceived { get; private set; }
        public HashSet<ushort> SeenPlayers { get; } = new();
        public long BytesReceived => _net.Statistics.BytesReceived;
        public long BytesSent => _net.Statistics.BytesSent;

        public void Connect(IPEndPoint server)
        {
            _net.Start();
            _server = _net.Connect(server, new Hello(ProtocolLimits.Version, $"robo{Index:00}").Encode());
        }

        public void Update(long nowMs)
        {
            _net.PollEvents();
            if (PlayerId == null || _server == null || nowMs < _nextSnapshotMs) return;
            _nextSnapshotMs = Math.Max(_nextSnapshotMs + 1000 / SnapshotRateHz, nowMs - 1000 / SnapshotRateHz);
            _server.Send(BuildSnapshot(nowMs).Encode(), DeliveryMethod.Unreliable);
        }

        const int SnapshotRateHz = 20;

        VehicleSnapshot BuildSnapshot(long nowMs)
        {
            float angle = _phase + nowMs / 1000f * 0.2f;
            var position = _center + new Vector3(MathF.Cos(angle) * _radius, 0, MathF.Sin(angle) * _radius);
            var velocity = new Vector3(-MathF.Sin(angle), 0, MathF.Cos(angle)) * (_radius * 0.2f);
            var pose = new SectionPose(position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, -angle), velocity);
            return new VehicleSnapshot(++_sequence, (uint)nowMs, LightFlags.LowBeam, 0, VehicleExtras.EngineOn, 12, 0, new[] { pose, pose });
        }

        void OnReceive(ReadOnlySpan<byte> packet)
        {
            switch (MessageCodec.PeekType(packet))
            {
                case MessageType.Challenge:
                    Challenge challenge = Challenge.Decode(packet);
                    if (!ServerIdentity.VerifyChallenge(challenge.ServerPublicKey, ProtocolLimits.Version, challenge.Nonce,
                        challenge.CatalogSha256, challenge.Signature))
                    {
                        _server?.Disconnect();
                        break;
                    }
                    byte[] proof = challenge.PasswordRequired
                        ? PasswordProof.Compute(PasswordProof.DeriveKey(_password), challenge.Nonce)
                        : Array.Empty<byte>();
                    _server!.Send(new Join(proof, new VehicleChoice("robo.ini", "robo.txt", 2)).Encode(), DeliveryMethod.ReliableOrdered);
                    break;
                case MessageType.Welcome:
                    PlayerId = Welcome.Decode(packet).PlayerId;
                    break;
                case MessageType.SnapshotBatch:
                    foreach (RelayedSnapshot item in SnapshotBatch.Decode(packet))
                    {
                        SnapshotsReceived++;
                        SeenPlayers.Add(item.PlayerId);
                    }
                    break;
            }
        }

        void OnDisconnected(DisconnectInfo info)
        {
            Disconnected = true;
            if (info.AdditionalData.AvailableBytes > 0)
                RejectedWith = Rejected.Decode(info.AdditionalData.GetRemainingBytesSpan()).Reason;
        }

        public void Dispose() => _net.Stop(true);
    }
}
