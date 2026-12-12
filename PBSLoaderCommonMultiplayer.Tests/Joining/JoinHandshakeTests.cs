using System;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Joining;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Server.Session;
using PBSLoaderCommonMultiplayer.Tests.Server;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Joining
{
    public sealed class JoinHandshakeTests
    {
        static readonly byte[] Digest = Enumerable.Range(1, ProtocolLimits.CatalogDigestBytes).Select(i => (byte)i).ToArray();
        static readonly VehicleChoice Bus = new("Onibus A.ini", "Base.txt", 1);

        static JoinHandshake Handshake(string? password = null, byte[]? digest = null, long now = 0) =>
            new("Ana", digest ?? Digest, password, Bus, now);

        /// <summary>Conecta o handshake à sessão real e entrega o desafio; devolve o par e o que o cliente respondeu.</summary>
        static (int Peer, byte[]? Reply) Connect(SessionHarness h, JoinHandshake handshake)
        {
            const int peer = 50;
            ConnectionDecision decision = h.Session.EvaluateConnection(SessionHarness.Address(peer), handshake.HelloPacket, h.Now);
            Assert.True(decision.Accepted);
            h.Session.OnConnected(peer, SessionHarness.Address(peer), decision.Name, h.Now);
            return (peer, handshake.Receive(h.Transport.To(peer, MessageType.Challenge).Single()));
        }

        [Theory]
        [InlineData("", null)]
        [InlineData("segredo", "segredo")]
        public void JoinsARealSessionWithOrWithoutPassword(string serverPassword, string? clientPassword)
        {
            var h = new SessionHarness(serverPassword) { Session = { CatalogDigest = () => Digest } };
            h.Join("Bia", serverPassword);
            JoinHandshake handshake = Handshake(clientPassword);
            (int peer, byte[]? reply) = Connect(h, handshake);
            Assert.Equal(JoinState.AwaitingWelcome, handshake.State);
            h.Session.OnPacket(peer, reply!, h.Now);
            Assert.Null(handshake.Receive(h.Transport.To(peer, MessageType.Welcome).Single()));
            Assert.Equal(JoinState.Joined, handshake.State);
            Assert.True(handshake.Finished);
            Assert.Equal("Bia", Assert.Single(handshake.Welcome!.Players).Name);
            Assert.Equal(2, h.Session.JoinedCount);
        }

        [Fact]
        public void WrongPasswordEndsRejectedWithTheServerReason()
        {
            var h = new SessionHarness("segredo") { Session = { CatalogDigest = () => Digest } };
            JoinHandshake handshake = Handshake("errada");
            (int peer, byte[]? reply) = Connect(h, handshake);
            h.Session.OnPacket(peer, reply!, h.Now);
            (int kicked, RejectReason reason) = Assert.Single(h.Transport.Disconnected);
            Assert.Equal(peer, kicked);
            handshake.Disconnected(new Rejected(reason).Encode());
            Assert.Equal(JoinState.Rejected, handshake.State);
            Assert.Equal(RejectReason.WrongPassword, handshake.Reason);
        }

        [Fact]
        public void MissingPasswordStopsBeforeSendingTheJoin()
        {
            var h = new SessionHarness("segredo") { Session = { CatalogDigest = () => Digest } };
            JoinHandshake handshake = Handshake();
            Assert.Null(Connect(h, handshake).Reply);
            Assert.Equal(JoinState.PasswordRequired, handshake.State);
        }

        [Fact]
        public void ChangedOrMissingCatalogStopsBeforeSendingTheJoin()
        {
            byte[] other = Digest.Select(b => (byte)(b ^ 0xFF)).ToArray();
            var changed = new SessionHarness { Session = { CatalogDigest = () => other } };
            JoinHandshake first = Handshake();
            Assert.Null(Connect(changed, first).Reply);
            Assert.Equal(JoinState.ContentChanged, first.State);

            var none = new SessionHarness();
            JoinHandshake second = Handshake();
            Assert.Null(Connect(none, second).Reply);
            Assert.Equal(JoinState.ContentChanged, second.State);
        }

        [Fact]
        public void ServerRefusalOnConnectIsRejected()
        {
            var h = new SessionHarness(maxPlayers: 1) { Session = { CatalogDigest = () => Digest } };
            h.Join("Bia");
            JoinHandshake handshake = Handshake();
            ConnectionDecision decision = h.Session.EvaluateConnection(SessionHarness.Address(9), handshake.HelloPacket, h.Now);
            Assert.False(decision.Accepted);
            handshake.Disconnected(new Rejected(decision.Reason).Encode());
            Assert.Equal(RejectReason.ServerFull, handshake.Reason);
        }

        [Fact]
        public void TimeoutCountsFromTheStart()
        {
            JoinHandshake handshake = Handshake(now: 500);
            handshake.Tick(500 + JoinHandshake.TimeoutMs - 1);
            Assert.Equal(JoinState.Connecting, handshake.State);
            handshake.Tick(500 + JoinHandshake.TimeoutMs);
            Assert.Equal(JoinState.TimedOut, handshake.State);
            handshake.Disconnected(new Rejected(RejectReason.Kicked).Encode());
            Assert.Equal(JoinState.TimedOut, handshake.State);
        }

        [Fact]
        public void UnexpectedOrMalformedPacketsFail()
        {
            JoinHandshake notChallenge = Handshake();
            Assert.Null(notChallenge.Receive(new PlayerLeft(3).Encode()));
            Assert.Equal(JoinState.Failed, notChallenge.State);

            JoinHandshake truncated = Handshake();
            Assert.Null(truncated.Receive(new byte[] { (byte)MessageType.Challenge, 1, 2 }));
            Assert.Equal(JoinState.Failed, truncated.State);

            using ServerIdentity id = ServerIdentity.Create();
            byte[] nonce = new byte[ProtocolLimits.NonceBytes];
            byte[] validChallenge = new Challenge(nonce, false, Digest, id.PublicKey, id.SignChallenge(ProtocolLimits.Version, nonce, Digest)).Encode();

            JoinHandshake notWelcome = Handshake();
            notWelcome.Receive(validChallenge);
            Assert.Null(notWelcome.Receive(new PlayerLeft(3).Encode()));
            Assert.Equal(JoinState.Failed, notWelcome.State);
        }

        [Fact]
        public void PacketsAfterTheEndAreIgnored()
        {
            using ServerIdentity id = ServerIdentity.Create();
            byte[] nonce = new byte[ProtocolLimits.NonceBytes];
            byte[] validChallenge = new Challenge(nonce, false, Digest, id.PublicKey, id.SignChallenge(ProtocolLimits.Version, nonce, Digest)).Encode();

            JoinHandshake handshake = Handshake();
            handshake.Receive(validChallenge);
            handshake.Receive(new Welcome(7, 20, Array.Empty<PlayerDescriptor>()).Encode());
            Assert.Null(handshake.Receive(validChallenge));
            handshake.Disconnected(Array.Empty<byte>());
            handshake.Tick(long.MaxValue);
            Assert.Equal(JoinState.Joined, handshake.State);
            Assert.Equal(7, handshake.Welcome!.PlayerId);
        }

        [Theory]
        [InlineData(new byte[0])]
        [InlineData(new byte[] { (byte)MessageType.Rejected })]
        [InlineData(new byte[] { (byte)MessageType.Welcome, 1 })]
        public void DisconnectWithoutAReadableReasonFails(byte[] data)
        {
            JoinHandshake handshake = Handshake();
            handshake.Disconnected(data);
            Assert.Equal(JoinState.Failed, handshake.State);
            Assert.Null(handshake.Reason);
        }

        [Fact]
        public void InvalidInputsAreRefusedUpFront()
        {
            Assert.Throws<ArgumentException>(() => new JoinHandshake(" ", Digest, null, Bus, 0));
            Assert.Throws<ArgumentException>(() => new JoinHandshake("Ana", new byte[3], null, Bus, 0));
            Assert.Throws<ArgumentException>(() => new JoinHandshake("Ana", Digest, null, Bus with { VehicleId = "../x.ini" }, 0));
            Assert.Throws<ArgumentException>(() => new JoinHandshake("Ana", Digest, null, Bus with { Skin = "" }, 0));
            Assert.Throws<ArgumentException>(() => new JoinHandshake("Ana", Digest, null, Bus with { SectionCount = 0 }, 0));
            Assert.Throws<ArgumentException>(() => new JoinHandshake("Ana", Digest, null, Bus with { SectionCount = ProtocolLimits.MaxSections + 1 }, 0));
        }

        [Fact]
        public void HelloCarriesTheNormalizedNameAndVersion()
        {
            Hello hello = Hello.Decode(new JoinHandshake("  Ana  ", Digest, "", Bus, 0).HelloPacket);
            Assert.Equal(("Ana", ProtocolLimits.Version), (hello.PlayerName, hello.ProtocolVersion));
        }
    }
}
