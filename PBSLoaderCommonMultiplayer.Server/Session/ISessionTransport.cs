using System;

namespace PBSLoaderCommonMultiplayer.Server.Session
{
    internal enum Delivery
    {
        ReliableOrdered,
        Unreliable,
    }

    internal interface ISessionTransport
    {
        void Send(int peerId, byte[] packet, Delivery delivery);

        void Disconnect(int peerId, byte[] reason);

        /// <summary>
        /// Maior pacote sem garantia que a conexão aceita agora. Começa baixo e sobe com a descoberta de MTU da
        /// LiteNetLib; um lote acima disso derrubaria o envio.
        /// </summary>
        int MaxUnreliableBytes(int peerId);
    }

    internal sealed class SessionStats
    {
        public long SnapshotsReceived;
        public long SnapshotsRelayed;
        public long BatchesSent;
        public long BatchBytesSent;
        public long InvalidPackets;
        public long RateLimited;
        public long Kicked;
        public long ConnectionsRejected;
        public long InfoRequestsAnswered;
        public long SendFailures;

        public SessionStats Copy() => (SessionStats)MemberwiseClone();

        public override string ToString() => FormattableString.Invariant(
            $"snapshots in {SnapshotsReceived}, relayed {SnapshotsRelayed} in {BatchesSent} batches ({BatchBytesSent} B), invalid {InvalidPackets}, rate-limited {RateLimited}, kicked {Kicked}, rejected {ConnectionsRejected}, info {InfoRequestsAnswered}, send failures {SendFailures}");
    }
}
