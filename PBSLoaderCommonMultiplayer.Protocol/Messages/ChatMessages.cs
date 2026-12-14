using System;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Messages
{
    /// <summary>Origem de uma mensagem difundida no chat da sessão.</summary>
    public enum ChatKind : byte
    {
        Player = 0,
        System = 1,
    }

    /// <summary>Pedido do cliente para enviar uma mensagem de chat para a sessão.</summary>
    public sealed record ChatSend(string Text)
    {
        public byte[] Encode() =>
            MessageCodec.Begin(MessageType.ChatSend)
                .WriteString(Text, ProtocolLimits.MaxChatBytes)
                .ToArray();

        public static ChatSend Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.ChatSend);
            string text = r.ReadString(ProtocolLimits.MaxChatBytes);
            r.EnsureEnd();
            return new ChatSend(text);
        }
    }

    /// <summary>Mensagem de chat ou aviso do servidor/host difundido para os clientes conectados.</summary>
    public sealed record ChatMessage(ushort SenderId, ChatKind Kind, string SenderName, string Text)
    {
        public byte[] Encode() =>
            MessageCodec.Begin(MessageType.ChatMessage)
                .WriteUInt16(SenderId)
                .WriteByte((byte)Kind)
                .WriteString(SenderName, ProtocolLimits.MaxNameBytes)
                .WriteString(Text, ProtocolLimits.MaxChatBytes)
                .ToArray();

        public static ChatMessage Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.ChatMessage);
            ushort senderId = r.ReadUInt16();
            byte rawKind = r.ReadByte();
            if (rawKind > (byte)ChatKind.System)
                throw new MalformedPacketException("unknown chat kind");
            string senderName = r.ReadString(ProtocolLimits.MaxNameBytes);
            string text = r.ReadString(ProtocolLimits.MaxChatBytes);
            r.EnsureEnd();
            if (!TextRules.IsDisplayText(senderName, ProtocolLimits.MaxNameBytes)
                || !TextRules.IsDisplayText(text, ProtocolLimits.MaxChatBytes))
                throw new MalformedPacketException("invalid chat text");
            return new ChatMessage(senderId, (ChatKind)rawKind, senderName, text);
        }
    }
}
