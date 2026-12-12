using System;
using System.Linq;
using System.Net;
using PBSLoaderCommonMultiplayer.Protocol.Joining;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;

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

        internal bool Joined => _pacer != null && !_connection.Lost;

        internal void Tick(long nowMs, LocalVehicleState? mirror)
        {
            _connection.Poll(nowMs);
            if (_pacer == null && _connection.Handshake.State == JoinState.Joined && Roster.Start(_connection.Handshake.Welcome!))
            {
                _pacer = new SnapshotPacer(Roster.SnapshotRateHz);
                _connection.SessionPacket = packet => Roster.Apply(packet, JoinFlow.NowMs);
            }
            if (!Joined || mirror == null || !_pacer!.IsDue(nowMs)) return;
            var offset = new System.Numerics.Vector3(OffsetMetres, 0, 0);
            LocalVehicleState shifted = mirror with
            {
                Sections = mirror.Sections.Select(p => p with { Position = p.Position + offset }).ToArray(),
                Passengers = Passengers,
            };
            _connection.Send(_pacer.Build(shifted, nowMs).Encode(), reliable: false);
        }

        public void Dispose() => _connection.Dispose();
    }
}
