using System;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Messages
{
    /// <summary>
    /// O hash do catálogo na rede: sempre <see cref="ProtocolLimits.CatalogDigestBytes"/> bytes, e zeros quando o servidor
    /// não tem conteúdo preparado.
    /// </summary>
    public static class CatalogDigest
    {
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
            System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(announced, System.Security.Cryptography.SHA256.HashData(catalog));
    }
}
