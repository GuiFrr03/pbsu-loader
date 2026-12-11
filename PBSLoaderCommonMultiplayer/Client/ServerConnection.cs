using System;
using System.Net;
using LiteNetLib;
using PBSLoaderCommonMultiplayer.Protocol.Joining;
using PBSLoaderCommonMultiplayer.Protocol.Messages;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Conexão com o servidor da sessão. A entrada segue o <see cref="JoinHandshake"/>; depois dela, a conexão fica aberta
    /// até <see cref="Dispose"/> ou queda. Os eventos chegam pela thread do LiteNetLib e só são tratados em
    /// <see cref="Poll"/>, na thread principal.
    /// </summary>
    internal sealed class ServerConnection : IDisposable
    {
        // A carga do ônibus prende a thread principal por até minutos (ADR-MP3); ping e ack seguem na thread do LiteNetLib,
        // e o prazo de queda fica folgado para um soluço de rede durante a carga.
        const int DisconnectTimeoutMs = 30_000;

        readonly EventBasedNetListener _listener = new();
        readonly NetManager _net;
        readonly JoinHandshake _handshake;
        NetPeer? _server;

        internal ServerConnection(IPEndPoint server, JoinHandshake handshake)
        {
            _handshake = handshake;
            _net = new NetManager(_listener) { IPv6Enabled = true, AutoRecycle = true, DisconnectTimeout = DisconnectTimeoutMs };
            _listener.NetworkReceiveEvent += (peer, reader, channel, method) =>
            {
                if (method == DeliveryMethod.ReliableOrdered) OnReceive(reader.GetRemainingBytesSpan());
            };
            _listener.PeerDisconnectedEvent += (peer, info) => OnDisconnected(info);
            if (!_net.Start()) throw new InvalidOperationException("could not open a UDP socket");
            _server = _net.Connect(server, handshake.HelloPacket);
        }

        internal JoinHandshake Handshake => _handshake;

        /// <summary>A conexão caiu depois de entrar; <see cref="LostReason"/> diz o motivo dado pelo servidor, se houve.</summary>
        internal bool Lost { get; private set; }

        internal RejectReason? LostReason { get; private set; }

        internal void Poll(long nowMs)
        {
            _net.PollEvents();
            _handshake.Tick(nowMs);
        }

        void OnReceive(ReadOnlySpan<byte> packet)
        {
            byte[]? reply = _handshake.Receive(packet);
            if (reply != null) _server?.Send(reply, DeliveryMethod.ReliableOrdered);
            else if (_handshake.State is JoinState.ContentChanged or JoinState.PasswordRequired or JoinState.Failed) _server?.Disconnect();
        }

        void OnDisconnected(DisconnectInfo info)
        {
            byte[] data = info.AdditionalData.AvailableBytes > 0 ? info.AdditionalData.GetRemainingBytes() : Array.Empty<byte>();
            if (_handshake.State != JoinState.Joined)
            {
                _handshake.Disconnected(data);
                return;
            }
            Lost = true;
            if (MessageCodec.PeekType(data) == MessageType.Rejected)
            {
                try
                {
                    LostReason = Rejected.Decode(data).Reason;
                }
                catch (PBSLoaderCommonMultiplayer.Protocol.Wire.MalformedPacketException)
                {
                }
            }
        }

        public void Dispose()
        {
            _server?.Disconnect();
            _server = null;
            _net.Stop(true);
        }
    }
}
