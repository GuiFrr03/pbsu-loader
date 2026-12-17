using System;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Messages
{
    /// <summary>
    /// Sala privada P2P: o jogador <see cref="PlayerId"/> tem as imagens do letreiro <see cref="Sign"/> num
    /// <see cref="SignPackage"/> com hash <see cref="PackageSha256"/>. O pacote viaja por <see cref="VisualRequest"/> e
    /// <see cref="VisualChunk"/>, como o visual do ônibus. O cliente manda com <see cref="PlayerId"/> 0 e o host preenche.
    /// </summary>
    public sealed record SignOffer(ushort PlayerId, string Sign, byte[] PackageSha256, uint TotalBytes)
    {
        public byte[] Encode()
        {
            if (PackageSha256.Length != ProtocolLimits.CatalogDigestBytes)
                throw new ArgumentException("package hash size", nameof(PackageSha256));
            return MessageCodec.Begin(MessageType.SignOffer)
                .WriteUInt16(PlayerId)
                .WriteString(Sign, ProtocolLimits.MaxSignBytes)
                .WriteBytes(PackageSha256)
                .WriteUInt32(TotalBytes)
                .ToArray();
        }

        public static SignOffer Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.SignOffer);
            var offer = new SignOffer(r.ReadUInt16(), r.ReadString(ProtocolLimits.MaxSignBytes), r.ReadBytes(ProtocolLimits.CatalogDigestBytes), r.ReadUInt32());
            r.EnsureEnd();
            if (!TextRules.IsValidSign(offer.Sign) || !TextRules.IsSafeFileName(offer.Sign)) throw new MalformedPacketException("sign");
            if (offer.TotalBytes == 0 || offer.TotalBytes > SignPackage.MaxPackageBytes) throw new MalformedPacketException("sign package size");
            return offer;
        }
    }
}
