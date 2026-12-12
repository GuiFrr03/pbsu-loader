using System;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Messages
{
    /// <summary>
    /// Consulta sem conexão da lista de servidores. É preenchida até um tamanho fixo maior que a resposta, para que
    /// um endereço de origem forjado não faça do servidor um amplificador de tráfego.
    /// </summary>
    public sealed record InfoRequest(uint Token)
    {
        const int UsedBytes = 1 + 4 + 4;

        /// <summary>Serializa com o byte de tipo e o preenchimento de zeros.</summary>
        public byte[] Encode()
        {
            PacketWriter w = MessageCodec.Begin(MessageType.InfoRequest).WriteUInt32(ProtocolLimits.Magic).WriteUInt32(Token);
            w.WriteBytes(new byte[ProtocolLimits.InfoRequestBytes - UsedBytes]);
            return w.ToArray();
        }

        /// <summary>Lê a consulta; qualquer tamanho diferente do preenchido é pacote malformado.</summary>
        public static InfoRequest Decode(ReadOnlySpan<byte> packet)
        {
            if (packet.Length != ProtocolLimits.InfoRequestBytes) throw new MalformedPacketException("info request size");
            PacketReader r = MessageCodec.Open(packet, MessageType.InfoRequest);
            if (r.ReadUInt32() != ProtocolLimits.Magic) throw new MalformedPacketException("bad magic");
            return new InfoRequest(r.ReadUInt32());
        }
    }

    /// <summary>
    /// Resposta sem conexão mostrada na lista de servidores. <see cref="CatalogSha256"/> é o hash do catálogo que o HTTP do
    /// servidor entrega, ou null quando ele não tem conteúdo preparado; <see cref="ServerPublicKey"/> e
    /// <see cref="Signature"/> autenticam o token, a versão e o hash do catálogo com a identidade do servidor.
    /// </summary>
    public sealed record InfoResponse(
        uint Token,
        ushort ProtocolVersion,
        string ServerName,
        string MapName,
        byte Players,
        byte MaxPlayers,
        bool PasswordRequired,
        byte[]? CatalogSha256,
        byte[] ServerPublicKey,
        byte[] Signature)
    {
        /// <summary>Maior tamanho possível depois de serializada; precisa ficar abaixo de <see cref="ProtocolLimits.InfoRequestBytes"/>.</summary>
        public const int MaxBytes = 1 + 4 + 4 + 2 + (1 + ProtocolLimits.MaxServerTextBytes) * 2 + 3
            + ProtocolLimits.CatalogDigestBytes + ProtocolLimits.PublicKeyBytes + ProtocolLimits.SignatureBytes;

        public byte[] Encode()
        {
            if (ServerPublicKey.Length != ProtocolLimits.PublicKeyBytes) throw new ArgumentException("public key size", nameof(ServerPublicKey));
            if (Signature.Length != ProtocolLimits.SignatureBytes) throw new ArgumentException("signature size", nameof(Signature));
            return MessageCodec.Begin(MessageType.InfoResponse)
                .WriteUInt32(ProtocolLimits.Magic).WriteUInt32(Token).WriteUInt16(ProtocolVersion)
                .WriteString(ServerName, ProtocolLimits.MaxServerTextBytes)
                .WriteString(MapName, ProtocolLimits.MaxServerTextBytes)
                .WriteByte(Players).WriteByte(MaxPlayers).WriteByte(PasswordRequired ? (byte)1 : (byte)0)
                .WriteCatalogDigest(CatalogSha256)
                .WriteBytes(ServerPublicKey)
                .WriteBytes(Signature)
                .ToArray();
        }

        public static InfoResponse Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.InfoResponse);
            if (r.ReadUInt32() != ProtocolLimits.Magic) throw new MalformedPacketException("bad magic");
            var response = new InfoResponse(
                r.ReadUInt32(), r.ReadUInt16(),
                r.ReadString(ProtocolLimits.MaxServerTextBytes), r.ReadString(ProtocolLimits.MaxServerTextBytes),
                r.ReadByte(), r.ReadByte(), r.ReadByte() != 0, CatalogDigest.Read(ref r),
                r.ReadBytes(ProtocolLimits.PublicKeyBytes), r.ReadBytes(ProtocolLimits.SignatureBytes));
            r.EnsureEnd();
            return response;
        }
    }
}
