using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Wire;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Protocol
{
    public class MessageTests
    {
        internal static readonly VehicleChoice Bus = new("[PHX] Marcopolo Torino Express BT6.ini", "24417.txt", 2);

        internal static VehicleSnapshot Snapshot(uint sequence, Vector3 position, int sections = 2) => new(
            sequence, 1000, LightFlags.LowBeam | LightFlags.Brake, 0b101, VehicleExtras.EngineOn, 30, -12,
            Enumerable.Repeat(new SectionPose(position, Quaternion.CreateFromYawPitchRoll(0.3f, 0, 0), new Vector3(1, 0, 2)), sections).ToArray());

        [Fact]
        public void HelloRoundTrips()
        {
            var hello = new Hello(ProtocolLimits.Version, "Motorista");
            Assert.Equal(hello, Hello.Decode(hello.Encode()));
        }

        [Fact]
        public void HelloWithWrongMagicIsMalformed()
        {
            byte[] packet = new Hello(1, "a").Encode();
            packet[1] ^= 0xFF;
            Assert.Throws<MalformedPacketException>(() => Hello.Decode(packet));
        }

        [Fact]
        public void DecodingTheWrongTypeIsMalformed()
        {
            Assert.Throws<MalformedPacketException>(() => Hello.Decode(new PlayerLeft(1).Encode()));
        }

        [Fact]
        public void ChallengeRoundTripsAndChecksNonceSize()
        {
            byte[] digest = Enumerable.Range(1, ProtocolLimits.CatalogDigestBytes).Select(i => (byte)i).ToArray();
            byte[] key = new byte[ProtocolLimits.PublicKeyBytes];
            byte[] sig = new byte[ProtocolLimits.SignatureBytes];
            var challenge = new Challenge(new byte[ProtocolLimits.NonceBytes], true, digest, key, sig);
            Challenge back = Challenge.Decode(challenge.Encode());
            Assert.True(back.PasswordRequired);
            Assert.Equal(challenge.Nonce, back.Nonce);
            Assert.Equal(digest, back.CatalogSha256);
            Assert.Equal(key, back.ServerPublicKey);
            Assert.Equal(sig, back.Signature);
            Assert.Null(Challenge.Decode(new Challenge(new byte[ProtocolLimits.NonceBytes], false, null, key, sig).Encode()).CatalogSha256);
            Assert.Throws<ArgumentException>(() => new Challenge(new byte[3], false, null, key, sig).Encode());
            Assert.Throws<ArgumentException>(() => new Challenge(new byte[ProtocolLimits.NonceBytes], false, new byte[5], key, sig).Encode());
            Assert.Throws<ArgumentException>(() => new Challenge(new byte[ProtocolLimits.NonceBytes], false, null, new byte[3], sig).Encode());
            Assert.Throws<ArgumentException>(() => new Challenge(new byte[ProtocolLimits.NonceBytes], false, null, key, new byte[3]).Encode());
        }

        [Fact]
        public void JoinRoundTripsWithAndWithoutProof()
        {
            Join empty = Join.Decode(new Join(Array.Empty<byte>(), Bus).Encode());
            Assert.Empty(empty.Proof);
            Assert.Equal(Bus, empty.Vehicle);
            Assert.Equal(ProtocolLimits.ProofBytes, Join.Decode(new Join(new byte[32], Bus).Encode()).Proof.Length);
        }

        [Fact]
        public void JoinWithOddProofSizeIsMalformed()
        {
            Assert.Throws<MalformedPacketException>(() => Join.Decode(new Join(new byte[5], Bus).Encode()));
        }

        [Fact]
        public void WelcomeRoundTripsPlayers()
        {
            var players = new List<PlayerDescriptor> { new(3, "Ana", Bus, "800 Centro"), new(4, "Bia", Bus, "") };
            Welcome back = Welcome.Decode(new Welcome(9, 20, players).Encode());
            Assert.Equal(9, back.PlayerId);
            Assert.Equal(20, back.SnapshotRateHz);
            Assert.Equal(players, back.Players);
        }

        [Fact]
        public void WelcomeRefusesMoreThan255Players()
        {
            var players = new List<PlayerDescriptor>();
            for (int i = 0; i < 256; i++) players.Add(new PlayerDescriptor((ushort)i, "x", Bus, ""));
            Assert.Throws<ArgumentException>(() => new Welcome(1, 20, players).Encode());
        }

        [Fact]
        public void ControlMessagesRoundTrip()
        {
            var descriptor = new PlayerDescriptor(5, "Caio", Bus, "Linha 1");
            Assert.Equal(descriptor, PlayerJoined.Decode(new PlayerJoined(descriptor).Encode()).Player);
            Assert.Equal(5, PlayerLeft.Decode(new PlayerLeft(5).Encode()).PlayerId);
            Assert.Equal(Bus, ChangeVehicle.Decode(new ChangeVehicle(Bus).Encode()).Vehicle);
            Assert.Equal(new VehicleChanged(5, Bus), VehicleChanged.Decode(new VehicleChanged(5, Bus).Encode()));
            Assert.Equal("Centro", SetSign.Decode(new SetSign("Centro").Encode()).Text);
            Assert.Equal(new SignChanged(5, "Centro"), SignChanged.Decode(new SignChanged(5, "Centro").Encode()));
            Assert.Equal(RejectReason.Flooding, Rejected.Decode(new Rejected(RejectReason.Flooding).Encode()).Reason);
        }

        [Fact]
        public void SnapshotRoundTripsWithinPrecision()
        {
            VehicleSnapshot snapshot = Snapshot(77, new Vector3(100.25f, 3, -4000));
            VehicleSnapshot back = VehicleSnapshot.Decode(snapshot.Encode());
            Assert.Equal(snapshot.Sequence, back.Sequence);
            Assert.Equal(snapshot.Lights, back.Lights);
            Assert.Equal(snapshot.DoorsOpenMask, back.DoorsOpenMask);
            Assert.Equal(snapshot.Extras, back.Extras);
            Assert.Equal(snapshot.Passengers, back.Passengers);
            Assert.Equal(snapshot.Steering, back.Steering);
            Assert.Equal(snapshot.Sections[1].Position, back.Sections[1].Position);
            Assert.True(Math.Abs(Quaternion.Dot(snapshot.Sections[0].Rotation, back.Sections[0].Rotation)) > 0.9999f);
            Assert.Equal(snapshot.Sections[0].Velocity, back.Sections[0].Velocity);
            Assert.Equal(snapshot.Encode().Length, 1 + snapshot.BodyBytes);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(5)]
        public void SnapshotWithInvalidSectionCountIsRefused(int sections)
        {
            VehicleSnapshot snapshot = Snapshot(1, Vector3.Zero, sections);
            Assert.Throws<ArgumentException>(() => snapshot.Encode());

            byte[] valid = Snapshot(1, Vector3.Zero, 1).Encode();
            valid[VehicleSnapshotHeaderCountOffset] = (byte)sections;
            Assert.Throws<MalformedPacketException>(() => VehicleSnapshot.Decode(valid));
        }

        const int VehicleSnapshotHeaderCountOffset = 1 + 4 + 4 + 4 + 1 + 1 + 1 + 1;

        [Fact]
        public void SnapshotWithNonFiniteVelocityIsMalformed()
        {
            byte[] packet = Snapshot(1, Vector3.Zero, 1).Encode();
            int velocityX = VehicleSnapshotHeaderCountOffset + 1 + 12 + 4;
            packet[velocityX] = 0x00;
            packet[velocityX + 1] = 0x7C;
            Assert.Throws<MalformedPacketException>(() => VehicleSnapshot.Decode(packet));
        }

        [Fact]
        public void BatchRoundTrips()
        {
            var items = new[] { new RelayedSnapshot(1, Snapshot(5, Vector3.One)), new RelayedSnapshot(2, Snapshot(6, Vector3.UnitX, 3)) };
            byte[] packet = SnapshotBatch.Encode(items);
            Assert.Equal(SnapshotBatch.HeaderBytes + items[0].WireBytes + items[1].WireBytes, packet.Length);
            IReadOnlyList<RelayedSnapshot> back = SnapshotBatch.Decode(packet);
            Assert.Equal(2, back.Count);
            Assert.Equal(2, back[1].PlayerId);
            Assert.Equal(3, back[1].Snapshot.Sections.Count);
        }

        [Fact]
        public void BatchRefusesMoreThan255Items()
        {
            var items = new RelayedSnapshot[256];
            Assert.Throws<ArgumentException>(() => SnapshotBatch.Encode(items));
        }

        [Fact]
        public void InfoRequestIsFixedSizeAndLargerThanAnyResponse()
        {
            byte[] request = new InfoRequest(123).Encode();
            Assert.Equal(ProtocolLimits.InfoRequestBytes, request.Length);
            Assert.Equal(123u, InfoRequest.Decode(request).Token);
            Assert.True(InfoResponse.MaxBytes < ProtocolLimits.InfoRequestBytes);

            string longest = new string('x', ProtocolLimits.MaxServerTextBytes);
            byte[] key = new byte[ProtocolLimits.PublicKeyBytes];
            byte[] sig = new byte[ProtocolLimits.SignatureBytes];
            Assert.True(new InfoResponse(1, 1, longest, longest, 32, 32, true, new byte[ProtocolLimits.CatalogDigestBytes], key, sig).Encode().Length <= InfoResponse.MaxBytes);
            Assert.Throws<ArgumentException>(() => new InfoResponse(1, 1, "a", "b", 0, 1, false, null, new byte[3], sig).Encode());
            Assert.Throws<ArgumentException>(() => new InfoResponse(1, 1, "a", "b", 0, 1, false, null, key, new byte[3]).Encode());
        }

        [Fact]
        public void InfoRequestWithWrongSizeOrMagicIsMalformed()
        {
            Assert.Throws<MalformedPacketException>(() => InfoRequest.Decode(new byte[10]));
            byte[] request = new InfoRequest(1).Encode();
            request[1] = 0;
            Assert.Throws<MalformedPacketException>(() => InfoRequest.Decode(request));
        }

        [Fact]
        public void InfoResponseRoundTrips()
        {
            byte[] key = Enumerable.Range(0, ProtocolLimits.PublicKeyBytes).Select(i => (byte)i).ToArray();
            byte[] sig = Enumerable.Range(10, ProtocolLimits.SignatureBytes).Select(i => (byte)i).ToArray();
            var response = new InfoResponse(9, 1, "Servidor", "GraficosLab", 3, 32, false, null, key, sig);
            InfoResponse decoded = InfoResponse.Decode(response.Encode());
            Assert.Equal(response.Token, decoded.Token);
            Assert.Equal(response.ServerName, decoded.ServerName);
            Assert.Equal(key, decoded.ServerPublicKey);
            Assert.Equal(sig, decoded.Signature);
            byte[] catalog = { 1, 2, 3 };
            byte[] digest = System.Security.Cryptography.SHA256.HashData(catalog);
            InfoResponse withContent = InfoResponse.Decode((response with { CatalogSha256 = digest }).Encode());
            Assert.True(CatalogDigest.Matches(withContent.CatalogSha256!, catalog));
            Assert.False(CatalogDigest.Matches(withContent.CatalogSha256!, new byte[] { 1, 2 }));
            Assert.Equal(digest, CatalogDigest.FromHex(Convert.ToHexString(digest).ToLowerInvariant()));
            byte[] bad = response.Encode();
            bad[1] = 0;
            Assert.Throws<MalformedPacketException>(() => InfoResponse.Decode(bad));
        }

        [Fact]
        public void PeekTypeRecognisesOnlyKnownTypes()
        {
            Assert.Null(MessageCodec.PeekType(ReadOnlySpan<byte>.Empty));
            Assert.Null(MessageCodec.PeekType(new byte[] { 200 }));
            Assert.Equal(MessageType.Snapshot, MessageCodec.PeekType(new byte[] { (byte)MessageType.Snapshot }));
        }
    }
}
