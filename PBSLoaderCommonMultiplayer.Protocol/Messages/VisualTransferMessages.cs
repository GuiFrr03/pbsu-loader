using System;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Messages
{
    /// <summary>
    /// Anuncia em sala privada P2P que o jogador <see cref="PlayerId"/> está dirigindo um veículo cujo pacote visual LOD0
    /// (malha + pintura já aplicada) tem o hash <see cref="VisualSha256"/> e tamanho <see cref="TotalBytes"/>.
    /// Quando enviado pelo cliente ao host, <see cref="PlayerId"/> vai como 0 e o host preenche com o id real ao repassar.
    /// </summary>
    public sealed record VisualOffer(ushort PlayerId, byte[] VisualSha256, uint TotalBytes)
    {
        public byte[] Encode()
        {
            if (VisualSha256.Length != ProtocolLimits.CatalogDigestBytes)
                throw new ArgumentException("visual hash size", nameof(VisualSha256));
            return MessageCodec.Begin(MessageType.VisualOffer)
                .WriteUInt16(PlayerId)
                .WriteBytes(VisualSha256)
                .WriteUInt32(TotalBytes)
                .ToArray();
        }

        public static VisualOffer Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.VisualOffer);
            var offer = new VisualOffer(r.ReadUInt16(), r.ReadBytes(ProtocolLimits.CatalogDigestBytes), r.ReadUInt32());
            r.EnsureEnd();
            return offer;
        }
    }

    /// <summary>Pedido de transferência de um pacote visual P2P pelo seu SHA-256.</summary>
    public sealed record VisualRequest(byte[] VisualSha256)
    {
        public byte[] Encode()
        {
            if (VisualSha256.Length != ProtocolLimits.CatalogDigestBytes)
                throw new ArgumentException("visual hash size", nameof(VisualSha256));
            return MessageCodec.Begin(MessageType.VisualRequest)
                .WriteBytes(VisualSha256)
                .ToArray();
        }

        public static VisualRequest Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.VisualRequest);
            var request = new VisualRequest(r.ReadBytes(ProtocolLimits.CatalogDigestBytes));
            r.EnsureEnd();
            return request;
        }
    }

    /// <summary>Fatia confiável de um pacote visual P2P (máximo <see cref="MaxChunkBytes"/> bytes por pacote).</summary>
    public sealed record VisualChunk(byte[] VisualSha256, uint Offset, uint TotalBytes, byte[] Data)
    {
        public const int MaxChunkBytes = 16 * 1024;
        public const uint MaxTotalBytes = 48u << 20;

        public byte[] Encode()
        {
            if (VisualSha256.Length != ProtocolLimits.CatalogDigestBytes)
                throw new ArgumentException("visual hash size", nameof(VisualSha256));
            if (Data.Length == 0 || Data.Length > MaxChunkBytes)
                throw new ArgumentException("visual chunk data size", nameof(Data));
            if (TotalBytes == 0 || TotalBytes > MaxTotalBytes || (ulong)Offset + (ulong)Data.Length > TotalBytes)
                throw new ArgumentException("visual chunk bounds", nameof(Offset));

            return MessageCodec.Begin(MessageType.VisualChunk)
                .WriteBytes(VisualSha256)
                .WriteUInt32(Offset)
                .WriteUInt32(TotalBytes)
                .WriteUInt16((ushort)Data.Length)
                .WriteBytes(Data)
                .ToArray();
        }

        public static VisualChunk Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.VisualChunk);
            byte[] sha = r.ReadBytes(ProtocolLimits.CatalogDigestBytes);
            uint offset = r.ReadUInt32();
            uint total = r.ReadUInt32();
            ushort len = r.ReadUInt16();
            if (len == 0 || len > MaxChunkBytes) throw new MalformedPacketException("visual chunk size");
            if (total == 0 || total > MaxTotalBytes || (ulong)offset + len > total)
                throw new MalformedPacketException("visual chunk bounds");
            byte[] data = r.ReadBytes(len);
            r.EnsureEnd();
            return new VisualChunk(sha, offset, total, data);
        }
    }
}
