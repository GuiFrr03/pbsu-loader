using System;
using System.Collections.Generic;
using System.Net;
using LiteNetLib;
using PBSLoaderCommonMultiplayer.Protocol.Joining;
using PBSLoaderCommonMultiplayer.Protocol.Messages;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Conexão com o servidor da sessão. A entrada segue o <see cref="JoinHandshake"/>; depois dela, a conexão fica aberta
    /// até <see cref="Dispose"/> ou queda, e todo pacote vai para <see cref="SessionPacket"/>. Os eventos chegam pela thread
    /// do LiteNetLib e só são tratados em <see cref="Poll"/>, na thread principal.
    /// </summary>
    internal sealed class ServerConnection : IDisposable
    {
        // A carga do ônibus prende a thread principal por até minutos (ADR-MP3); ping e ack seguem na thread do LiteNetLib,
        // e o prazo de queda fica folgado para um soluço de rede durante a carga.
        const int DisconnectTimeoutMs = 30_000;

        // Os pacotes que chegam no mesmo Poll do Welcome, antes de alguém assumir a sessão; acima disso, o mais velho sai.
        const int MaxPendingSessionPackets = 256;

        readonly EventBasedNetListener _listener = new();
        readonly NetManager _net;
        readonly JoinHandshake _handshake;
        readonly Queue<byte[]> _pendingSession = new();
        SessionPacketHandler? _sessionPacket;
        NetPeer? _server;

        internal ServerConnection(IPEndPoint server, JoinHandshake handshake)
        {
            _handshake = handshake;
            _net = new NetManager(_listener) { IPv6Enabled = true, AutoRecycle = true, DisconnectTimeout = DisconnectTimeoutMs };
            _listener.NetworkReceiveEvent += (peer, reader, channel, method) =>
            {
                if (_handshake.State == JoinState.Joined) OnSessionPacket(reader.GetRemainingBytesSpan());
                else if (method == DeliveryMethod.ReliableOrdered) OnReceive(reader.GetRemainingBytesSpan());
            };
            _listener.PeerDisconnectedEvent += (peer, info) => OnDisconnected(info);
            if (!_net.Start()) throw new InvalidOperationException("could not open a UDP socket");
            _server = _net.Connect(server, handshake.HelloPacket);
        }

        internal JoinHandshake Handshake => _handshake;

        /// <summary>A conexão caiu depois de entrar; <see cref="LostReason"/> diz o motivo dado pelo servidor, se houve.</summary>
        internal bool Lost { get; private set; }

        internal RejectReason? LostReason { get; private set; }

        /// <summary>
        /// Pacote do servidor depois da entrada, confiável ou não; o span só vale durante a chamada. Os que chegaram antes de
        /// haver quem os trate são entregues, em ordem, ao atribuir.
        /// </summary>
        internal SessionPacketHandler? SessionPacket
        {
            get => _sessionPacket;
            set
            {
                _sessionPacket = value;
                if (value == null) return;
                while (_pendingSession.Count > 0) value(_pendingSession.Dequeue());
            }
        }

        void OnSessionPacket(ReadOnlySpan<byte> packet)
        {
            if (_sessionPacket != null)
            {
                _sessionPacket(packet);
                return;
            }
            if (_pendingSession.Count == MaxPendingSessionPackets) _pendingSession.Dequeue();
            _pendingSession.Enqueue(packet.ToArray());
        }

        internal delegate void SessionPacketHandler(ReadOnlySpan<byte> packet);

        /// <summary>Manda um pacote da sessão; não faz nada antes da entrada ou depois da queda.</summary>
        internal void Send(byte[] packet, bool reliable)
        {
            if (_handshake.State != JoinState.Joined || Lost) return;
            _server?.Send(packet, reliable ? DeliveryMethod.ReliableOrdered : DeliveryMethod.Unreliable);
        }

        /// <summary>Verdadeiro quando a fila confiável do LiteNetLib tem folga para enviar mais um bloco visual P2P.</summary>
        internal bool CanSendReliable() =>
            _handshake.State == JoinState.Joined && !Lost && _server != null
            && _server.GetPacketsCountInReliableQueue(0, true) < 16;

        internal void Poll(long nowMs)
        {
            _net.PollEvents();
            _handshake.Tick(nowMs);
        }

        void OnReceive(ReadOnlySpan<byte> packet)
        {
            byte[]? reply = _handshake.Receive(packet);
            if (reply != null) _server?.Send(reply, DeliveryMethod.ReliableOrdered);
            else if (_handshake.State is JoinState.ContentChanged or JoinState.IdentityMismatch or JoinState.PasswordRequired or JoinState.Failed) _server?.Disconnect();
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
