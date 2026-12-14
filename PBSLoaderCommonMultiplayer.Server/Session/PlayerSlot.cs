using System.Collections.Generic;
using System.Net;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Messages;

namespace PBSLoaderCommonMultiplayer.Server.Session
{
    internal enum SlotState
    {
        Pending,
        Joined,
    }

    internal struct RelayMark
    {
        public uint Sequence;
        public long SentAtMs;
        public bool Sent;
    }

    internal sealed class PlayerSlot
    {
        public PlayerSlot(int peerId, IPAddress address, string name, byte[] nonce, long nowMs)
        {
            PeerId = peerId;
            Address = address;
            AddressKey = AddressGrouping.KeyOf(address);
            Name = name;
            Nonce = nonce;
            ConnectedAtMs = nowMs;
            SnapshotBucket = new TokenBucket(capacity: 10, refillPerSecond: 25, nowMs);
            ControlBucket = new TokenBucket(capacity: 20, refillPerSecond: 10, nowMs);
            WalkerBucket = new TokenBucket(capacity: 15, refillPerSecond: 20, nowMs);
            ChatBucket = new TokenBucket(capacity: 5, refillPerSecond: 1, nowMs);
            AbuseBucket = new TokenBucket(capacity: 20, refillPerSecond: 2, nowMs);
        }

        public int PeerId { get; }

        /// <summary>Id público, dado só na entrada; zero enquanto pendente.</summary>
        public ushort PlayerId { get; set; }

        public IPAddress Address { get; }
        public IPAddress AddressKey { get; }
        public string Name { get; }
        public byte[] Nonce { get; }
        public long ConnectedAtMs { get; }
        public SlotState State { get; set; } = SlotState.Pending;
        public VehicleChoice? Vehicle { get; set; }
        public string Sign { get; set; } = "";
        public VehicleSnapshot? LastSnapshot { get; set; }
        public PlayerWalkerState? LastWalker { get; set; }

        public TokenBucket SnapshotBucket { get; }
        public TokenBucket ControlBucket { get; }
        public TokenBucket WalkerBucket { get; }
        public TokenBucket ChatBucket { get; }

        /// <summary>Cada falta (pacote inválido, taxa estourada) gasta uma ficha; sem fichas, o jogador sai.</summary>
        public TokenBucket AbuseBucket { get; }

        public Dictionary<ushort, RelayMark> Relays { get; } = new();

        public Vector3? CabPosition => LastSnapshot?.Sections[0].Position;

        public PlayerDescriptor Describe() => new(PlayerId, Name, Vehicle!, Sign);
    }
}
