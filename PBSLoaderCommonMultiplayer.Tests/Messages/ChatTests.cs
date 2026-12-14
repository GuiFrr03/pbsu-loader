using System.Collections.Generic;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Host;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using PBSLoaderCommonMultiplayer.Protocol.Wire;
using PBSLoaderCommonMultiplayer.Tests.Server;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Messages
{
    public class ChatTests
    {
        [Fact]
        public void ChatSendAndMessageRoundTrip()
        {
            byte[] sendBytes = new ChatSend("Olá pessoal na linha 101!").Encode();
            ChatSend decodedSend = ChatSend.Decode(sendBytes);
            Assert.Equal("Olá pessoal na linha 101!", decodedSend.Text);

            byte[] msgBytes = new ChatMessage(7, ChatKind.Player, "Carlos", "Partiu terminal").Encode();
            ChatMessage decodedMsg = ChatMessage.Decode(msgBytes);
            Assert.Equal((ushort)7, decodedMsg.SenderId);
            Assert.Equal(ChatKind.Player, decodedMsg.Kind);
            Assert.Equal("Carlos", decodedMsg.SenderName);
            Assert.Equal("Partiu terminal", decodedMsg.Text);

            byte[] sysBytes = new ChatMessage(0, ChatKind.System, "", "Servidor reinicia em 5 min").Encode();
            ChatMessage decodedSys = ChatMessage.Decode(sysBytes);
            Assert.Equal(ChatKind.System, decodedSys.Kind);
            Assert.Equal("", decodedSys.SenderName);
            Assert.Equal("Servidor reinicia em 5 min", decodedSys.Text);
        }

        [Fact]
        public void NormalizeChatMessageCleansWhitespaceAndRejectsInvalid()
        {
            Assert.Equal("oi galera", TextRules.NormalizeChatMessage("  oi\ngalera\t "));
            Assert.Null(TextRules.NormalizeChatMessage("   "));
            Assert.Null(TextRules.NormalizeChatMessage(""));
            Assert.Null(TextRules.NormalizeChatMessage(new string('a', ProtocolLimits.MaxChatChars + 1)));
            Assert.Equal(new string('a', ProtocolLimits.MaxChatChars), TextRules.NormalizeChatMessage(new string('a', ProtocolLimits.MaxChatChars)));
            Assert.Null(TextRules.NormalizeChatMessage("oi\u200Boculto"));
        }

        [Fact]
        public void DedicatedServerRelaysChatToAllJoinedAndRateLimits()
        {
            var h = new SessionHarness();
            int p1 = h.Join("Ana", address: SessionHarness.Address(1));
            int p2 = h.Join("Bruno", address: SessionHarness.Address(2));
            h.Transport.Clear();

            h.Session.OnPacket(p1, new ChatSend("  E aí Bruno!\n").Encode(), h.Now);

            ChatMessage toP1 = ChatMessage.Decode(h.Transport.To(p1, MessageType.ChatMessage).Single());
            ChatMessage toP2 = ChatMessage.Decode(h.Transport.To(p2, MessageType.ChatMessage).Single());
            Assert.Equal("Ana", toP1.SenderName);
            Assert.Equal("E aí Bruno!", toP1.Text);
            Assert.Equal(toP1, toP2);
            Assert.Contains("chat", h.Log.Operations);

            // Estoura o balde de 5 mensagens sem desconectar o jogador.
            h.Transport.Clear();
            for (int i = 0; i < 8; i++)
                h.Session.OnPacket(p1, new ChatSend($"msg {i}").Encode(), h.Now);
            Assert.Equal(4, h.Transport.To(p2, MessageType.ChatMessage).Count());
            Assert.Empty(h.Transport.Disconnected);
        }

        [Fact]
        public void PrivateRoomRelaysChatAndBroadcastsKickSystemMessage()
        {
            var transport = new FakePrivateTransport();
            var engine = new PrivateRoomEngine(transport, ServerIdentity.Create(), new PrivateRoomConfig("Sala Teste", "MapaX"), nowMs: 1_000);

            int hostPeer = JoinPrivate(engine, transport, 1, "Host", 1_000);
            int guestPeer = JoinPrivate(engine, transport, 2, "Amigo", 1_050);
            transport.Sent.Clear();

            engine.OnPacket(guestPeer, new ChatSend("Bora comboio!").Encode(), 1_100);

            List<ChatMessage> hostMsgs = transport.Sent
                .Where(s => s.PeerId == hostPeer && MessageCodec.PeekType(s.Packet) == MessageType.ChatMessage)
                .Select(s => ChatMessage.Decode(s.Packet))
                .ToList();
            List<ChatMessage> guestMsgs = transport.Sent
                .Where(s => s.PeerId == guestPeer && MessageCodec.PeekType(s.Packet) == MessageType.ChatMessage)
                .Select(s => ChatMessage.Decode(s.Packet))
                .ToList();
            Assert.Single(hostMsgs);
            Assert.Single(guestMsgs);
            Assert.Equal("Amigo", hostMsgs[0].SenderName);
            Assert.Equal("Bora comboio!", hostMsgs[0].Text);

            transport.Sent.Clear();
            Assert.True(engine.Kick(guestMsgs[0].SenderId));
            ChatMessage sys = transport.Sent
                .Where(s => s.PeerId == hostPeer && MessageCodec.PeekType(s.Packet) == MessageType.ChatMessage)
                .Select(s => ChatMessage.Decode(s.Packet))
                .Single();
            Assert.Equal(ChatKind.System, sys.Kind);
            Assert.Contains("Amigo", sys.Text);
        }

        sealed class FakePrivateTransport : IPrivateHostTransport
        {
            public readonly List<(int PeerId, byte[] Packet, bool Reliable)> Sent = new();
            public void Send(int peerId, byte[] packet, bool reliable) => Sent.Add((peerId, packet, reliable));
            public void Disconnect(int peerId, byte[]? reasonPacket) { }
            public bool CanSendReliable(int peerId) => true;
        }

        static int JoinPrivate(PrivateRoomEngine engine, FakePrivateTransport transport, int peerId, string name, long nowMs)
        {
            byte[]? reject = engine.AcceptConnection(peerId, new Hello(ProtocolLimits.Version, name).Encode(), nowMs);
            Assert.Null(reject);
            engine.OnPeerConnected(peerId);
            engine.OnPacket(peerId, new Join(System.Array.Empty<byte>(), new VehicleChoice("bus.ini", "default", 1)).Encode(), nowMs);
            return peerId;
        }
    }
}
