using System;
using System.Security.Cryptography;
using System.Text;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Messages
{
    /// <summary>
    /// O hash do catálogo na rede: sempre <see cref="ProtocolLimits.CatalogDigestBytes"/> bytes, e zeros quando o servidor
    /// não tem conteúdo preparado. Salas privadas P2P anunciam <see cref="PrivateRoomSentinel"/> para se distinguirem de
    /// servidores dedicados sem quebrar o protocolo v3.
    /// </summary>
    public static class CatalogDigest
    {
        static readonly byte[] PrivateSentinelBytes = SHA256.HashData(Encoding.UTF8.GetBytes("pbsu-private-p2p-room-v1"));

        /// <summary>Digest fixo anunciado por salas privadas P2P (sem catálogo HTTP nem lista estática de mods).</summary>
        public static ReadOnlySpan<byte> PrivateRoomSentinel => PrivateSentinelBytes;

        /// <summary>Cópia alocada de <see cref="PrivateRoomSentinel"/> para preencher mensagens de protocolo.</summary>
        public static byte[] CreatePrivateRoomDigest() => (byte[])PrivateSentinelBytes.Clone();

        /// <summary>Verdadeiro quando o hash anunciado corresponde a uma sala privada P2P.</summary>
        public static bool IsPrivateRoom(ReadOnlySpan<byte> digest) =>
            digest.Length == ProtocolLimits.CatalogDigestBytes && CryptographicOperations.FixedTimeEquals(digest, PrivateSentinelBytes);

        internal static PacketWriter WriteCatalogDigest(this PacketWriter writer, byte[]? digest)
        {
            if (digest == null) return writer.WriteBytes(new byte[ProtocolLimits.CatalogDigestBytes]);
            if (digest.Length != ProtocolLimits.CatalogDigestBytes) throw new ArgumentException("catalog digest size", nameof(digest));
            return writer.WriteBytes(digest);
        }

        internal static byte[]? Read(ref PacketReader reader)
        {
            byte[] digest = reader.ReadBytes(ProtocolLimits.CatalogDigestBytes);
            return Array.TrueForAll(digest, b => b == 0) ? null : digest;
        }

        /// <summary>O hash em bytes de um SHA-256 em hexadecimal minúsculo, como o <c>ContentHash</c> escreve.</summary>
        public static byte[] FromHex(string sha256) => Convert.FromHexString(sha256);

        /// <summary>Se os bytes anunciados são o hash dos bytes do catálogo recebido.</summary>
        public static bool Matches(byte[] announced, byte[] catalog) =>
            CryptographicOperations.FixedTimeEquals(announced, SHA256.HashData(catalog));
    }
}
