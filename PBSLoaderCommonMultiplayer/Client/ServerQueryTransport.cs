using System;
using System.Net;
using LiteNetLib;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Consulta sem conexão (<c>InfoRequest</c>) por LiteNetLib. Os pacotes chegam pela thread de rede do LiteNetLib e só
    /// são entregues em <see cref="Poll"/>, chamado na thread principal.
    /// </summary>
    internal sealed class ServerQueryTransport : IDisposable
    {
        readonly EventBasedNetListener _listener = new();
        readonly NetManager _net;

        internal ServerQueryTransport(Action<IPEndPoint, byte[]> received)
        {
            _net = new NetManager(_listener) { UnconnectedMessagesEnabled = true, IPv6Enabled = true, AutoRecycle = true };
            _listener.NetworkReceiveUnconnectedEvent += (from, reader, _) => received(from, reader.GetRemainingBytes());
        }

        internal bool Start() => _net.IsRunning || _net.Start();

        internal void Send(IPEndPoint target, byte[] packet) => _net.SendUnconnectedMessage(packet, target);

        internal void Broadcast(byte[] packet, int port) => _net.SendBroadcast(packet, port);

        internal void Poll() => _net.PollEvents();

        public void Dispose() => _net.Stop();
    }
}
