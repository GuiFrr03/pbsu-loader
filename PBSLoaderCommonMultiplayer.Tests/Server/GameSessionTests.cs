using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Server.Session;
using PBSLoaderCommonMultiplayer.Tests.Protocol;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Server
{
    public class GameSessionTests
    {
        [Fact]
        public void ConnectionGetsAChallengeWithoutPassword()
        {
            var h = new SessionHarness();
            int peer = h.Connect();
            Challenge challenge = Challenge.Decode(h.Transport.To(peer, MessageType.Challenge).Single());
            Assert.False(challenge.PasswordRequired);
            Assert.Equal(ProtocolLimits.NonceBytes, challenge.Nonce.Length);
            Assert.Equal(1, h.Session.SlotCount);
            Assert.Equal(0, h.Session.JoinedCount);
        }

        [Fact]
        public void WrongProtocolVersionIsRejected()
        {
            var h = new SessionHarness();
            ConnectionDecision d = h.Session.EvaluateConnection(SessionHarness.Address(1), new Hello(99, "Ana").Encode(), h.Now);
            Assert.Equal(ConnectionDecision.Reject(RejectReason.ProtocolMismatch), d);
            Assert.Equal(1, h.Session.Stats.ConnectionsRejected);
            Assert.Contains("rejected", h.Log.Operations);
        }

        [Fact]
        public void GarbageHelloIsRejected()
        {
            var h = new SessionHarness();
            Assert.Equal(RejectReason.MalformedHello, h.Session.EvaluateConnection(SessionHarness.Address(1), new byte[] { 1, 2, 3 }, h.Now).Reason);
        }

        [Fact]
        public void InvalidNameIsRejected()
        {
            var h = new SessionHarness();
            Assert.Equal(RejectReason.InvalidName, h.Session.EvaluateConnection(SessionHarness.Address(1), new Hello(ProtocolLimits.Version, "   ").Encode(), h.Now).Reason);
        }

        [Fact]
        public void FullServerRejects()
        {
            var h = new SessionHarness(maxPlayers: 2);
            h.Connect("A");
            h.Connect("B");
            Assert.Equal(-1, h.Connect("C"));
            Assert.Equal(2, h.Session.SlotCount);
        }

        [Fact]
        public void TooManyConnectionsFromOneAddressAreRejected()
        {
            var h = new SessionHarness(maxPerAddress: 2);
            IPAddress same = SessionHarness.Address(50);
            Assert.NotEqual(-1, h.Connect("A", same));
            Assert.NotEqual(-1, h.Connect("B", same));
            Assert.Equal(-1, h.Connect("C", same));
            Assert.NotEqual(-1, h.Connect("D", SessionHarness.Address(51)));
        }

        [Fact]
        public void ConnectionAttemptsFromOneAddressAreRateLimited()
        {
            var h = new SessionHarness();
            IPAddress address = SessionHarness.Address(60);
            byte[] bad = { 0 };
            for (int i = 0; i < 5; i++) Assert.Equal(RejectReason.MalformedHello, h.Session.EvaluateConnection(address, bad, h.Now).Reason);
            Assert.Equal(RejectReason.TooManyFromAddress, h.Session.EvaluateConnection(address, bad, h.Now).Reason);
            h.Now += 2_000;
            Assert.Equal(RejectReason.MalformedHello, h.Session.EvaluateConnection(address, bad, h.Now).Reason);
        }

        [Fact]
        public void RejectionLoggingIsRateLimited()
        {
            var h = new SessionHarness();
            for (int i = 0; i < 50; i++) h.Session.EvaluateConnection(SessionHarness.Address(i), new byte[] { 0 }, h.Now);
            Assert.Equal(50, h.Session.Stats.ConnectionsRejected);
            Assert.Equal(10, h.Log.Events.Count);
        }

        [Fact]
        public void JoinWithoutPasswordIsWelcomedAndAnnounced()
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            int bia = h.Join("Bia");

            Welcome welcome = Welcome.Decode(h.Transport.To(bia, MessageType.Welcome).Single());
            Assert.Equal(GameSession.SnapshotRateHz, welcome.SnapshotRateHz);
            Assert.Equal("Ana", welcome.Players.Single().Name);
            PlayerJoined joined = PlayerJoined.Decode(h.Transport.To(ana, MessageType.PlayerJoined).Single());
            Assert.Equal("Bia", joined.Player.Name);
            Assert.Equal(MessageTests.Bus, joined.Player.Vehicle);
            Assert.Equal(2, h.Session.JoinedCount);
            Assert.Equal(2, h.Log.Operations.Count(o => o == "joined"));
            Assert.Equal("10.0.0.0/24", h.Log.Events.First(e => e.Operation == "joined").Address);
        }

        [Fact]
        public void PlayerIdsAreNotReusedRightAway()
        {
            var h = new SessionHarness();
            int a = h.Join("A");
            ushort first = h.IdOf(a);
            h.Session.OnDisconnected(a);
            int b = h.Join("B");
            Assert.NotEqual(first, h.IdOf(b));
        }

        [Fact]
        public void PendingPeersDoNotSpendPlayerIds()
        {
            var h = new SessionHarness();
            for (int i = 0; i < 3; i++) h.Session.OnDisconnected(h.Connect($"X{i}"));
            Assert.Equal(1, h.IdOf(h.Join("Ana")));
        }

        [Fact]
        public void PlayerIdsWrapAroundAndSkipThoseInUse()
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            h.Session.NextPlayerId = ushort.MaxValue;
            Assert.Equal(ushort.MaxValue, h.IdOf(h.Join("Bia")));
            Assert.Equal(2, h.IdOf(h.Join("Caio")));
            Assert.Equal(1, h.IdOf(ana));
        }

        [Fact]
        public void ReusedPlayerIdStartsWithACleanRelayHistory()
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            int bia = h.Join("Bia");
            ushort biaId = h.IdOf(bia);
            h.Session.OnPacket(bia, MessageTests.Snapshot(1, Vector3.Zero).Encode(), h.Now);
            h.Session.Tick(h.Now);
            h.Session.OnDisconnected(bia);
            h.Transport.Clear();

            h.Session.NextPlayerId = biaId;
            int caio = h.Join("Caio");
            Assert.Equal(biaId, h.IdOf(caio));
            h.Session.OnPacket(caio, MessageTests.Snapshot(1, Vector3.Zero).Encode(), h.Now);
            h.Session.Tick(h.Now);
            Assert.Single(h.Transport.To(ana, MessageType.SnapshotBatch));
        }

        [Fact]
        public void RepeatedNamesGetANumber()
        {
            var h = new SessionHarness();
            h.Join("Ana");
            int second = h.Join("ana");
            int third = h.Join("Ana");
            int observer = h.Join("Bia");
            List<string> names = Welcome.Decode(h.Transport.To(observer, MessageType.Welcome).Single()).Players.Select(p => p.Name).ToList();
            Assert.Contains("ana (2)", names);
            Assert.Contains("Ana (3)", names);
            Assert.True(second > 0 && third > 0);
        }

        [Fact]
        public void NumberedNamesDoNotSplitAnEmoji()
        {
            var h = new SessionHarness();
            string name = new string('A', 19) + "\U0001F600BCD";
            h.Join(name);
            h.Join(name);
            int observer = h.Join("Bia");
            List<string> names = Welcome.Decode(h.Transport.To(observer, MessageType.Welcome).Single()).Players.Select(p => p.Name).ToList();
            Assert.Contains(new string('A', 19) + " (2)", names);
        }

        [Fact]
        public void IPv6AddressesAreGroupedBySlash64()
        {
            var h = new SessionHarness(maxPerAddress: 2);
            Assert.True(h.Connect("A", IPAddress.Parse("2001:db8::1")) > 0);
            Assert.True(h.Connect("B", IPAddress.Parse("2001:db8::2")) > 0);
            Assert.Equal(-1, h.Connect("C", IPAddress.Parse("2001:db8::ffff:3")));
            Assert.True(h.Connect("D", IPAddress.Parse("2001:db8:0:1::1")) > 0);
        }

        [Fact]
        public void JoinWithRightPasswordIsAccepted()
        {
            var h = new SessionHarness(password: "segredo");
            int peer = h.Join(password: "segredo");
            Assert.True(Challenge.Decode(h.Transport.To(peer, MessageType.Challenge).Single()).PasswordRequired);
            Assert.Single(h.Transport.To(peer, MessageType.Welcome));
        }

        [Theory]
        [InlineData("errada")]
        [InlineData("")]
        public void JoinWithWrongPasswordIsKicked(string password)
        {
            var h = new SessionHarness(password: "segredo");
            int peer = h.Join(password: password);
            Assert.Contains((peer, RejectReason.WrongPassword), h.Transport.Disconnected);
            Assert.Equal(0, h.Session.SlotCount);
            Assert.Equal("WrongPassword", h.Log.Events.Single(e => e.Operation == "kicked").Reason);
        }

        [Theory]
        [InlineData("..\\..\\mods.dll", "a.txt", 2)]
        [InlineData("bus.ini", "skins/a.txt", 2)]
        [InlineData("bus.ini", "a.txt", 0)]
        [InlineData("bus.ini", "a.txt", 5)]
        public void JoinWithInvalidVehicleIsKicked(string vehicle, string skin, byte sections)
        {
            var h = new SessionHarness();
            int peer = h.Join(vehicle: new VehicleChoice(vehicle, skin, sections));
            Assert.Contains((peer, RejectReason.InvalidVehicle), h.Transport.Disconnected);
        }

        [Fact]
        public void AnythingButJoinWhilePendingIsAFault()
        {
            var h = new SessionHarness();
            int peer = h.Connect();
            h.Session.OnPacket(peer, MessageTests.Snapshot(1, Vector3.Zero).Encode(), h.Now);
            Assert.Equal(1, h.Session.Stats.InvalidPackets);
            Assert.Equal(0, h.Session.JoinedCount);
        }

        [Fact]
        public void PendingPeerIsKickedAfterTheDeadline()
        {
            var h = new SessionHarness();
            int peer = h.Connect();
            h.Now += GameSession.JoinDeadlineMs;
            h.Session.Tick(h.Now);
            Assert.Empty(h.Transport.Disconnected);
            h.Now += 1;
            h.Session.Tick(h.Now);
            Assert.Contains((peer, RejectReason.AuthTimeout), h.Transport.Disconnected);
        }

        [Fact]
        public void PacketsFromUnknownPeersAreIgnored()
        {
            var h = new SessionHarness();
            h.Session.OnPacket(99, new byte[] { 1 }, h.Now);
            h.Session.OnDisconnected(99);
            Assert.False(h.Session.Kick(99, RejectReason.Kicked));
            Assert.Empty(h.Transport.Sent);
        }

        [Fact]
        public void LeavingIsAnnouncedOnlyForJoinedPlayers()
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            int pending = h.Connect("Bia");
            int caio = h.Join("Caio");
            ushort caioId = h.IdOf(caio);
            h.Transport.Clear();

            h.Session.OnDisconnected(pending);
            Assert.Empty(h.Transport.Sent);

            h.Session.OnDisconnected(caio);
            Assert.Equal(caioId, PlayerLeft.Decode(h.Transport.To(ana, MessageType.PlayerLeft).Single()).PlayerId);
            Assert.Contains("left", h.Log.Operations);
        }

        [Fact]
        public void ShutdownDisconnectsEveryone()
        {
            var h = new SessionHarness();
            h.Join("Ana");
            h.Connect("Bia");
            h.Session.Shutdown();
            Assert.Equal(2, h.Transport.Disconnected.Count(d => d.Reason == RejectReason.ServerShutdown));
            Assert.Equal(0, h.Session.SlotCount);
            Assert.Single(h.Log.Events, e => e.Operation == "left");
        }

        [Fact]
        public void SnapshotsAreRelayedToOthersOnly()
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            int bia = h.Join("Bia");
            h.Session.OnPacket(ana, MessageTests.Snapshot(1, Vector3.Zero).Encode(), h.Now);
            h.Session.Tick(h.Now);

            RelayedSnapshot relayed = SnapshotBatch.Decode(h.Transport.To(bia, MessageType.SnapshotBatch).Single()).Single();
            Assert.Equal(h.IdOf(ana), relayed.PlayerId);
            Assert.Empty(h.Transport.To(ana, MessageType.SnapshotBatch));
            Assert.Equal(1, h.Session.Stats.SnapshotsRelayed);
        }

        [Fact]
        public void SameSnapshotIsNotRelayedTwice()
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            int bia = h.Join("Bia");
            h.Session.OnPacket(ana, MessageTests.Snapshot(1, Vector3.Zero).Encode(), h.Now);
            h.Session.Tick(h.Now);
            h.Now += 1000;
            h.Session.Tick(h.Now);
            Assert.Single(h.Transport.To(bia, MessageType.SnapshotBatch));
        }

        [Fact]
        public void OlderSnapshotIsIgnored()
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            int bia = h.Join("Bia");
            h.Session.OnPacket(ana, MessageTests.Snapshot(5, Vector3.Zero).Encode(), h.Now);
            h.Session.OnPacket(ana, MessageTests.Snapshot(4, new Vector3(9, 0, 0)).Encode(), h.Now);
            h.Session.Tick(h.Now);
            Assert.Equal(5u, SnapshotBatch.Decode(h.Transport.To(bia, MessageType.SnapshotBatch).Single()).Single().Snapshot.Sequence);
        }

        [Theory]
        [InlineData(100f, 50)]
        [InlineData(400f, 200)]
        [InlineData(2000f, 1000)]
        public void RelayRateFollowsDistance(float distance, int intervalMs)
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            int bia = h.Join("Bia");
            h.Session.OnPacket(bia, MessageTests.Snapshot(1, Vector3.Zero).Encode(), h.Now);
            uint sequence = 1;
            h.Session.OnPacket(ana, MessageTests.Snapshot(sequence, new Vector3(distance, 0, 0)).Encode(), h.Now);
            h.Session.Tick(h.Now);
            h.Transport.Clear();

            h.Now += intervalMs - 1;
            h.Session.OnPacket(ana, MessageTests.Snapshot(++sequence, new Vector3(distance, 0, 0)).Encode(), h.Now);
            h.Session.Tick(h.Now);
            Assert.Empty(h.Transport.To(bia, MessageType.SnapshotBatch));

            h.Now += 1;
            h.Session.Tick(h.Now);
            Assert.Single(h.Transport.To(bia, MessageType.SnapshotBatch));
        }

        [Fact]
        public void BatchesStayUnderTheSizeLimit()
        {
            var h = new SessionHarness(maxPlayers: 40, maxPerAddress: 40);
            var peers = Enumerable.Range(0, 40).Select(i => h.Join($"P{i}", vehicle: new VehicleChoice("bus.ini", "a.txt", 4), address: SessionHarness.Address(1))).ToList();
            foreach (int peer in peers) h.Session.OnPacket(peer, MessageTests.Snapshot(1, Vector3.Zero, 4).Encode(), h.Now);
            h.Session.Tick(h.Now);

            List<byte[]> batches = h.Transport.To(peers[0], MessageType.SnapshotBatch).ToList();
            Assert.True(batches.Count > 1);
            Assert.All(batches, b => Assert.True(b.Length <= ProtocolLimits.MaxBatchBytes));
            Assert.Equal(39, batches.Sum(b => SnapshotBatch.Decode(b).Count));
        }

        [Fact]
        public void ImplausibleSnapshotIsAFault()
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            h.Session.OnPacket(ana, MessageTests.Snapshot(1, new Vector3(ProtocolLimits.MaxCoordinate * 2, 0, 0)).Encode(), h.Now);
            Assert.Equal(1, h.Session.Stats.InvalidPackets);
        }

        [Fact]
        public void SnapshotWithOtherSectionCountIsDroppedWithoutFault()
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            int bia = h.Join("Bia");
            for (int i = 0; i < 40; i++) h.Session.OnPacket(ana, MessageTests.Snapshot((uint)i + 1, Vector3.Zero, 3).Encode(), h.Now + i * 50);
            h.Session.Tick(h.Now);
            Assert.Equal(0, h.Session.Stats.InvalidPackets);
            Assert.Empty(h.Transport.Disconnected);
            Assert.Empty(h.Transport.To(bia, MessageType.SnapshotBatch));
        }

        [Fact]
        public void BatchesRespectThePeerMtu()
        {
            var h = new SessionHarness(maxPlayers: 10, maxPerAddress: 10);
            h.Transport.MaxUnreliableBytesValue = 300;
            var peers = Enumerable.Range(0, 10).Select(i => h.Join($"P{i}", address: SessionHarness.Address(1))).ToList();
            foreach (int peer in peers) h.Session.OnPacket(peer, MessageTests.Snapshot(1, Vector3.Zero).Encode(), h.Now);
            h.Session.Tick(h.Now);

            List<byte[]> batches = h.Transport.To(peers[0], MessageType.SnapshotBatch).ToList();
            Assert.All(batches, b => Assert.True(b.Length <= 300));
            Assert.Equal(9, batches.Sum(b => SnapshotBatch.Decode(b).Count));
        }

        [Fact]
        public void MalformedAndUnknownPacketsAreFaults()
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            h.Session.OnPacket(ana, new byte[] { (byte)MessageType.Snapshot, 1 }, h.Now);
            h.Session.OnPacket(ana, new byte[] { 250 }, h.Now);
            h.Session.OnPacket(ana, new PlayerLeft(1).Encode(), h.Now);
            Assert.Equal(3, h.Session.Stats.InvalidPackets);
        }

        [Fact]
        public void FloodingGetsThePlayerKicked()
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            int bia = h.Join("Bia");
            for (uint i = 1; i <= 40; i++) h.Session.OnPacket(ana, MessageTests.Snapshot(i, Vector3.Zero).Encode(), h.Now);

            Assert.Contains((ana, RejectReason.Flooding), h.Transport.Disconnected);
            Assert.True(h.Session.Stats.RateLimited >= 20);
            Assert.Single(h.Transport.To(bia, MessageType.PlayerLeft));
        }

        [Fact]
        public void ControlMessagesAreRateLimited()
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            for (int i = 0; i < 25; i++) h.Session.OnPacket(ana, new SetSign("x").Encode(), h.Now);
            Assert.Equal(5, h.Session.Stats.RateLimited);
            for (int i = 0; i < 25; i++) h.Session.OnPacket(ana, new ChangeVehicle(MessageTests.Bus).Encode(), h.Now);
            Assert.Equal(21, h.Session.Stats.RateLimited);
            Assert.Contains((ana, RejectReason.Flooding), h.Transport.Disconnected);
        }

        [Fact]
        public void VehicleChangeIsAnnouncedAndResetsTheSnapshot()
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            int bia = h.Join("Bia");
            h.Session.OnPacket(ana, MessageTests.Snapshot(1, Vector3.Zero).Encode(), h.Now);
            var single = new VehicleChoice("Rigido.ini", "1.txt", 1);
            h.Session.OnPacket(ana, new ChangeVehicle(single).Encode(), h.Now);
            h.Session.Tick(h.Now);

            Assert.Equal(single, VehicleChanged.Decode(h.Transport.To(bia, MessageType.VehicleChanged).Single()).Vehicle);
            Assert.Empty(h.Transport.To(bia, MessageType.SnapshotBatch));
            h.Session.OnPacket(ana, MessageTests.Snapshot(2, Vector3.Zero, 1).Encode(), h.Now);
            Assert.Equal(0, h.Session.Stats.InvalidPackets);
            Assert.Contains("vehicle_changed", h.Log.Operations);
        }

        [Fact]
        public void InvalidVehicleChangeIsAFault()
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            h.Session.OnPacket(ana, new ChangeVehicle(new VehicleChoice("../x", "a.txt", 1)).Encode(), h.Now);
            Assert.Equal(1, h.Session.Stats.InvalidPackets);
        }

        [Fact]
        public void SignIsAnnouncedAndValidated()
        {
            var h = new SessionHarness();
            int ana = h.Join("Ana");
            int bia = h.Join("Bia");
            h.Session.OnPacket(ana, new SetSign("800 Centro").Encode(), h.Now);
            Assert.Equal("800 Centro", SignChanged.Decode(h.Transport.To(bia, MessageType.SignChanged).Single()).Text);

            h.Session.OnPacket(ana, new SetSign("a\u0007").Encode(), h.Now);
            Assert.Equal(1, h.Session.Stats.InvalidPackets);

            int caio = h.Join("Caio");
            Assert.Contains(Welcome.Decode(h.Transport.To(caio, MessageType.Welcome).Single()).Players, p => p.Sign == "800 Centro");
        }

        [Fact]
        public void InfoRequestIsAnswered()
        {
            var h = new SessionHarness(password: "x");
            h.Join("Ana", password: "x");
            byte[]? answer = h.Session.AnswerInfoRequest(SessionHarness.Address(9), new InfoRequest(77).Encode(), h.Now);
            InfoResponse response = InfoResponse.Decode(answer);
            Assert.Equal(77u, response.Token);
            Assert.Equal("Teste", response.ServerName);
            Assert.Equal("GraficosLab", response.MapName);
            Assert.Equal(1, response.Players);
            Assert.Equal(32, response.MaxPlayers);
            Assert.True(response.PasswordRequired);
        }

        [Fact]
        public void MalformedInfoRequestIsDropped()
        {
            var h = new SessionHarness();
            Assert.Null(h.Session.AnswerInfoRequest(SessionHarness.Address(9), new byte[10], h.Now));
        }

        [Fact]
        public void InfoRequestsAreRateLimitedPerAddress()
        {
            var h = new SessionHarness();
            byte[] request = new InfoRequest(1).Encode();
            for (int i = 0; i < 5; i++) Assert.NotNull(h.Session.AnswerInfoRequest(SessionHarness.Address(9), request, h.Now));
            Assert.Null(h.Session.AnswerInfoRequest(SessionHarness.Address(9), request, h.Now));
            Assert.NotNull(h.Session.AnswerInfoRequest(SessionHarness.Address(10), request, h.Now));
        }

        [Fact]
        public void OneNoisyAddressDoesNotDrainTheGlobalInfoBudget()
        {
            var h = new SessionHarness();
            byte[] request = new InfoRequest(1).Encode();
            for (int i = 0; i < 1000; i++) h.Session.AnswerInfoRequest(SessionHarness.Address(9), request, h.Now);
            int answered = Enumerable.Range(10, 190).Count(i => h.Session.AnswerInfoRequest(SessionHarness.Address(i), request, h.Now) != null);
            Assert.Equal(190, answered);
        }

        [Fact]
        public void AddressTablesArePrunedAndCapped()
        {
            var h = new SessionHarness();
            byte[] request = new InfoRequest(1).Encode();
            for (int i = 0; i < 10_050; i++)
                h.Session.AnswerInfoRequest(new IPAddress(BitConverter.GetBytes(i + 1)), request, h.Now + i / 200 * 1000);
            Assert.True(h.Session.Stats.InfoRequestsAnswered > 10_000);

            h.Now += 120_000;
            h.Session.Tick(h.Now);
            Assert.NotNull(h.Session.AnswerInfoRequest(SessionHarness.Address(1), request, h.Now));
        }

        [Fact]
        public void TwoPlayersWithSameVehicleExchangeSnapshotsInBothDirections()
        {
            var h = new SessionHarness();
            int peerA = h.Join("Ana");
            int peerB = h.Join("Beto");
            ushort idA = h.IdOf(peerA);
            ushort idB = h.IdOf(peerB);

            Welcome welcomeB = Welcome.Decode(h.Transport.To(peerB, MessageType.Welcome).Single());
            Assert.Equal(idA, welcomeB.Players.Single().PlayerId);

            PlayerJoined joinedB = PlayerJoined.Decode(h.Transport.To(peerA, MessageType.PlayerJoined).Single());
            Assert.Equal(idB, joinedB.Player.PlayerId);
            Assert.Equal(welcomeB.Players.Single().Vehicle, joinedB.Player.Vehicle);

            h.Transport.Clear();
            h.Session.OnPacket(peerA, MessageTests.Snapshot(1, new Vector3(10, 0, 10)).Encode(), h.Now);
            h.Session.OnPacket(peerB, MessageTests.Snapshot(1, new Vector3(20, 0, 10)).Encode(), h.Now);
            h.Session.Tick(h.Now);

            IReadOnlyList<RelayedSnapshot> toA = SnapshotBatch.Decode(h.Transport.To(peerA, MessageType.SnapshotBatch).Single());
            IReadOnlyList<RelayedSnapshot> toB = SnapshotBatch.Decode(h.Transport.To(peerB, MessageType.SnapshotBatch).Single());
            Assert.Equal(idB, toA.Single().PlayerId);
            Assert.Equal(idA, toB.Single().PlayerId);
        }
    }
}
