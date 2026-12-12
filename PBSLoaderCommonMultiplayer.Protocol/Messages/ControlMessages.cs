using System;
using System.Collections.Generic;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Messages
{
    public static class MessageCodec
    {
        /// <summary>Tipo do pacote, ou null quando ele está vazio ou o tipo é desconhecido.</summary>
        public static MessageType? PeekType(ReadOnlySpan<byte> packet)
        {
            if (packet.IsEmpty) return null;
            var type = (MessageType)packet[0];
            return Enum.IsDefined(typeof(MessageType), type) ? type : null;
        }

        internal static PacketWriter Begin(MessageType type) => new PacketWriter().WriteByte((byte)type);

        internal static PacketReader Open(ReadOnlySpan<byte> packet, MessageType expected)
        {
            var reader = new PacketReader(packet);
            if (reader.ReadByte() != (byte)expected) throw new MalformedPacketException("unexpected message type");
            return reader;
        }
    }

    /// <summary>Saudação do cliente, levada no pedido de conexão.</summary>
    public sealed record Hello(ushort ProtocolVersion, string PlayerName)
    {
        public byte[] Encode() => MessageCodec.Begin(MessageType.Hello)
            .WriteUInt32(ProtocolLimits.Magic).WriteUInt16(ProtocolVersion)
            .WriteString(PlayerName, ProtocolLimits.MaxNameBytes).ToArray();

        /// <summary>Lê um Hello; número mágico errado é pacote malformado.</summary>
        public static Hello Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.Hello);
            if (r.ReadUInt32() != ProtocolLimits.Magic) throw new MalformedPacketException("bad magic");
            var hello = new Hello(r.ReadUInt16(), r.ReadString(ProtocolLimits.MaxNameBytes));
            r.EnsureEnd();
            return hello;
        }
    }

    /// <summary>
    /// Desafio da entrada. <see cref="CatalogSha256"/> repete o hash do catálogo; <see cref="ServerPublicKey"/> e
    /// <see cref="Signature"/> assinam versão, nonce e catálogo com a identidade do servidor.
    /// </summary>
    public sealed record Challenge(byte[] Nonce, bool PasswordRequired, byte[]? CatalogSha256, byte[] ServerPublicKey, byte[] Signature)
    {
        public byte[] Encode()
        {
            if (Nonce.Length != ProtocolLimits.NonceBytes) throw new ArgumentException("nonce size", nameof(Nonce));
            if (ServerPublicKey.Length != ProtocolLimits.PublicKeyBytes) throw new ArgumentException("public key size", nameof(ServerPublicKey));
            if (Signature.Length != ProtocolLimits.SignatureBytes) throw new ArgumentException("signature size", nameof(Signature));
            return MessageCodec.Begin(MessageType.Challenge).WriteBytes(Nonce).WriteByte(PasswordRequired ? (byte)1 : (byte)0)
                .WriteCatalogDigest(CatalogSha256)
                .WriteBytes(ServerPublicKey)
                .WriteBytes(Signature)
                .ToArray();
        }

        public static Challenge Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.Challenge);
            var challenge = new Challenge(
                r.ReadBytes(ProtocolLimits.NonceBytes),
                r.ReadByte() != 0,
                CatalogDigest.Read(ref r),
                r.ReadBytes(ProtocolLimits.PublicKeyBytes),
                r.ReadBytes(ProtocolLimits.SignatureBytes));
            r.EnsureEnd();
            return challenge;
        }
    }

    /// <summary>Veículo do jogador: id do mod clássico, arquivo de pintura e número de seções rígidas.</summary>
    public sealed record VehicleChoice(string VehicleId, string Skin, byte SectionCount)
    {
        internal void Write(PacketWriter w) => w
            .WriteString(VehicleId, ProtocolLimits.MaxIdentifierBytes)
            .WriteString(Skin, ProtocolLimits.MaxIdentifierBytes)
            .WriteByte(SectionCount);

        internal static VehicleChoice Read(ref PacketReader r) => new(
            r.ReadString(ProtocolLimits.MaxIdentifierBytes),
            r.ReadString(ProtocolLimits.MaxIdentifierBytes),
            r.ReadByte());
    }

    /// <summary>Prova de senha do cliente (vazia quando o servidor não tem senha) e veículo.</summary>
    public sealed record Join(byte[] Proof, VehicleChoice Vehicle)
    {
        public byte[] Encode()
        {
            PacketWriter w = MessageCodec.Begin(MessageType.Join).WriteByte((byte)Proof.Length).WriteBytes(Proof);
            Vehicle.Write(w);
            return w.ToArray();
        }

        /// <summary>Lê um Join; prova que não seja vazia nem de 32 bytes é pacote malformado.</summary>
        public static Join Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.Join);
            int proofLength = r.ReadByte();
            if (proofLength != 0 && proofLength != ProtocolLimits.ProofBytes) throw new MalformedPacketException("proof size");
            var join = new Join(r.ReadBytes(proofLength), VehicleChoice.Read(ref r));
            r.EnsureEnd();
            return join;
        }
    }

    public sealed record PlayerDescriptor(ushort PlayerId, string Name, VehicleChoice Vehicle, string Sign)
    {
        internal void Write(PacketWriter w)
        {
            w.WriteUInt16(PlayerId).WriteString(Name, ProtocolLimits.MaxNameBytes);
            Vehicle.Write(w);
            w.WriteString(Sign, ProtocolLimits.MaxSignBytes);
        }

        internal static PlayerDescriptor Read(ref PacketReader r) => new(
            r.ReadUInt16(),
            r.ReadString(ProtocolLimits.MaxNameBytes),
            VehicleChoice.Read(ref r),
            r.ReadString(ProtocolLimits.MaxSignBytes));
    }

    public sealed record Welcome(ushort PlayerId, byte SnapshotRateHz, IReadOnlyList<PlayerDescriptor> Players)
    {
        public byte[] Encode()
        {
            if (Players.Count > byte.MaxValue) throw new ArgumentException("too many players", nameof(Players));
            PacketWriter w = MessageCodec.Begin(MessageType.Welcome).WriteUInt16(PlayerId).WriteByte(SnapshotRateHz).WriteByte((byte)Players.Count);
            foreach (PlayerDescriptor p in Players) p.Write(w);
            return w.ToArray();
        }

        public static Welcome Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.Welcome);
            ushort id = r.ReadUInt16();
            byte rate = r.ReadByte();
            int count = r.ReadByte();
            var players = new List<PlayerDescriptor>(count);
            for (int i = 0; i < count; i++) players.Add(PlayerDescriptor.Read(ref r));
            r.EnsureEnd();
            return new Welcome(id, rate, players);
        }
    }

    public sealed record PlayerJoined(PlayerDescriptor Player)
    {
        public byte[] Encode()
        {
            PacketWriter w = MessageCodec.Begin(MessageType.PlayerJoined);
            Player.Write(w);
            return w.ToArray();
        }

        public static PlayerJoined Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.PlayerJoined);
            var message = new PlayerJoined(PlayerDescriptor.Read(ref r));
            r.EnsureEnd();
            return message;
        }
    }

    public sealed record PlayerLeft(ushort PlayerId)
    {
        public byte[] Encode() => MessageCodec.Begin(MessageType.PlayerLeft).WriteUInt16(PlayerId).ToArray();

        public static PlayerLeft Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.PlayerLeft);
            var message = new PlayerLeft(r.ReadUInt16());
            r.EnsureEnd();
            return message;
        }
    }

    public sealed record ChangeVehicle(VehicleChoice Vehicle)
    {
        public byte[] Encode()
        {
            PacketWriter w = MessageCodec.Begin(MessageType.ChangeVehicle);
            Vehicle.Write(w);
            return w.ToArray();
        }

        public static ChangeVehicle Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.ChangeVehicle);
            var message = new ChangeVehicle(VehicleChoice.Read(ref r));
            r.EnsureEnd();
            return message;
        }
    }

    public sealed record VehicleChanged(ushort PlayerId, VehicleChoice Vehicle)
    {
        public byte[] Encode()
        {
            PacketWriter w = MessageCodec.Begin(MessageType.VehicleChanged).WriteUInt16(PlayerId);
            Vehicle.Write(w);
            return w.ToArray();
        }

        public static VehicleChanged Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.VehicleChanged);
            var message = new VehicleChanged(r.ReadUInt16(), VehicleChoice.Read(ref r));
            r.EnsureEnd();
            return message;
        }
    }

    public sealed record SetSign(string Text)
    {
        public byte[] Encode() => MessageCodec.Begin(MessageType.SetSign).WriteString(Text, ProtocolLimits.MaxSignBytes).ToArray();

        public static SetSign Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.SetSign);
            var message = new SetSign(r.ReadString(ProtocolLimits.MaxSignBytes));
            r.EnsureEnd();
            return message;
        }
    }

    public sealed record SignChanged(ushort PlayerId, string Text)
    {
        public byte[] Encode() => MessageCodec.Begin(MessageType.SignChanged).WriteUInt16(PlayerId).WriteString(Text, ProtocolLimits.MaxSignBytes).ToArray();

        public static SignChanged Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.SignChanged);
            var message = new SignChanged(r.ReadUInt16(), r.ReadString(ProtocolLimits.MaxSignBytes));
            r.EnsureEnd();
            return message;
        }
    }

    /// <summary>Recusa ou expulsão, levada nos dados da desconexão.</summary>
    public sealed record Rejected(RejectReason Reason)
    {
        public byte[] Encode() => MessageCodec.Begin(MessageType.Rejected).WriteByte((byte)Reason).ToArray();

        /// <summary>Lê um Rejected; código desconhecido fica como número, para versões futuras do servidor.</summary>
        public static Rejected Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.Rejected);
            var message = new Rejected((RejectReason)r.ReadByte());
            r.EnsureEnd();
            return message;
        }
    }
}
