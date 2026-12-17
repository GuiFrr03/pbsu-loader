using System;
using System.Linq;
using System.Net;
using PBSLoaderCommonMultiplayer.Protocol.Joining;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Segundo jogador dentro do próprio jogo, só para o autoteste: entra no mesmo servidor e repete o ônibus local deslocado
    /// em X, para conferir o caminho captura → servidor → outro cliente nos dois sentidos.
    /// </summary>
    internal sealed class GhostClient : IDisposable
    {
        internal const string PlayerName = "fantasma";
        internal const float DefaultOffsetMetres = 15f;

        readonly ServerConnection _connection;
        SnapshotPacer? _pacer;

        internal GhostClient(IPEndPoint server, byte[] catalogSha256, byte[] serverPublicKey, VehicleChoice vehicle, long nowMs) =>
            _connection = new ServerConnection(server, new JoinHandshake(PlayerName, catalogSha256, null, vehicle, nowMs, serverPublicKey));

        internal RemoteRoster Roster { get; } = new();

        internal float OffsetMetres { get; set; } = DefaultOffsetMetres;

        internal byte Passengers { get; set; }

        // Com valor, o fantasma anda a pé nesta posição de mapa em vez de só dirigir.
        internal System.Numerics.Vector3? WalkingAt { get; set; }

        bool _sentWalking;

        internal bool Joined => _pacer != null && !_connection.Lost;

        internal void Tick(long nowMs, LocalVehicleState? mirror)
        {
            _connection.Poll(nowMs);
            if (_pacer == null && _connection.Handshake.State == JoinState.Joined && Roster.Start(_connection.Handshake.Welcome!))
            {
                _pacer = new SnapshotPacer(Roster.SnapshotRateHz);
                _connection.SessionPacket = packet =>
                {
                    if (!ApplyRide(packet)) Roster.Apply(packet, JoinFlow.NowMs);
                };
            }
            if (!Joined || mirror == null || !_pacer!.IsDue(nowMs)) return;
            SendWalkerState();
            var offset = new System.Numerics.Vector3(OffsetMetres, 0, 0);
            LocalVehicleState shifted = mirror with
            {
                Sections = mirror.Sections.Select(p => p with { Position = p.Position + offset }).ToArray(),
                Passengers = Passengers,
                DoorsOpenMask = DoorsOpen ? (byte)1 : mirror.DoorsOpenMask,
            };
            _connection.Send(_pacer.Build(shifted, nowMs).Encode(), reliable: false);
        }

        internal bool DoorsOpen { get; set; }

        internal RideRoster Rides { get; } = new();

        internal RideRefusal? LastRefusal { get; private set; }

        internal void RequestRide(ushort driverId, byte seat)
        {
            LastRefusal = null;
            _connection.Send(new RideRequest(driverId, seat).Encode(), reliable: true);
        }

        bool ApplyRide(ReadOnlySpan<byte> packet)
        {
            try
            {
                switch (MessageCodec.PeekType(packet))
                {
                    case MessageType.RideState: Rides.Apply(RideState.Decode(packet)); return true;
                    case MessageType.RideOptions: Rides.Apply(RideOptions.Decode(packet)); return true;
                    case MessageType.RideRefused: LastRefusal = RideRefused.Decode(packet).Reason; return true;
                    default: return false;
                }
            }
            catch (MalformedPacketException)
            {
                return true;
            }
        }

        internal void AnnounceSign(string sign) => _connection.Send(new SetSign(sign).Encode(), reliable: true);

        internal void AnnounceLayout(VehicleLayout layout) => _connection.Send((layout with { PlayerId = 0 }).Encode(), reliable: true);

        void SendWalkerState()
        {
            if (WalkingAt is { } position)
            {
                _connection.Send(new PlayerWalkerState(0, WalkerFlags.Active, position, 0f, 0f).Encode(), reliable: false);
                _sentWalking = true;
            }
            else if (_sentWalking)
            {
                _connection.Send(new PlayerWalkerState(0, WalkerFlags.None, System.Numerics.Vector3.Zero, 0f, 0f).Encode(), reliable: true);
                _sentWalking = false;
            }
        }

        public void Dispose() => _connection.Dispose();
    }
}
