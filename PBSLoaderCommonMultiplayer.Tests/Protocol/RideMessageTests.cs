using System;
using System.Linq;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Wire;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Protocol
{
    public class RideMessageTests
    {
        internal static VehicleLayout Layout(int seats, int colliders = 1, byte section = 0) => new(
            0,
            Enumerable.Range(0, seats).Select(i => new SeatPlace(section, new Vector3(0.6f, 1.1f, i * 0.8f - 5f), 180f)).ToArray(),
            Enumerable.Range(0, colliders).Select(_ => new ColliderBox(section, new Vector3(0, 1.98f, 0.77f), new Vector3(2.55f, 3.01f, 10.16f))).ToArray());

        [Fact]
        public void FeaturesRoundTripAndExposeEachFlag()
        {
            var both = SessionFeatures.Decode(new SessionFeatures(SessionFeatureFlags.Rides | SessionFeatureFlags.VehicleLayouts).Encode());
            Assert.True(both.HasRides);
            Assert.True(both.HasVehicleLayouts);

            var none = SessionFeatures.Decode(new SessionFeatures(SessionFeatureFlags.None).Encode());
            Assert.False(none.HasRides);
            Assert.False(none.HasVehicleLayouts);
            AssertRejectsExtraByte(new SessionFeatures(SessionFeatureFlags.Rides).Encode(), p => SessionFeatures.Decode(p));
        }

        [Fact]
        public void LayoutRoundTripsSeatsAndColliders()
        {
            VehicleLayout layout = Layout(seats: 3, colliders: 2) with { PlayerId = 9 };

            VehicleLayout decoded = VehicleLayout.Decode(layout.Encode());

            Assert.Equal((ushort)9, decoded.PlayerId);
            Assert.Equal(layout.Seats, decoded.Seats);
            Assert.Equal(layout.Colliders, decoded.Colliders);
            AssertRejectsExtraByte(layout.Encode(), p => VehicleLayout.Decode(p));
        }

        [Fact]
        public void LayoutRejectsWhatABusCannotHave()
        {
            Assert.Throws<ArgumentException>(() => Layout(VehicleLayout.MaxSeats + 1).Encode());
            Assert.Throws<ArgumentException>(() => Layout(1, VehicleLayout.MaxColliders + 1).Encode());

            Assert.Throws<ArgumentException>(() => Layout(1, section: 4).Encode());
            Assert.Throws<ArgumentException>(() => new VehicleLayout(0, Array.Empty<SeatPlace>(), new[] { new ColliderBox(0, Vector3.Zero, -Vector3.One) }).Encode());

            Assert.Throws<MalformedPacketException>(() => VehicleLayout.Decode(RawSeat(4, Vector3.Zero)));
            Assert.Throws<MalformedPacketException>(() => VehicleLayout.Decode(RawSeat(0, new Vector3(41f, 0, 0))));
            Assert.Throws<MalformedPacketException>(() => VehicleLayout.Decode(RawCollider(new Vector3(0, -50f, 0), Vector3.One)));
            Assert.Throws<MalformedPacketException>(() => VehicleLayout.Decode(RawCollider(Vector3.Zero, new Vector3(2f, -1f, 3f))));

            byte[] tooManySeats = MessageCodec.Begin(MessageType.VehicleLayout).WriteUInt16(0).WriteByte(VehicleLayout.MaxSeats + 1).ToArray();
            Assert.Throws<MalformedPacketException>(() => VehicleLayout.Decode(tooManySeats));

            byte[] badAngle = MessageCodec.Begin(MessageType.VehicleLayout).WriteUInt16(0).WriteByte(1)
                .WriteByte(0).WriteSingle(0).WriteSingle(0).WriteSingle(0).WriteUInt16(36000).WriteByte(0).ToArray();
            Assert.Throws<MalformedPacketException>(() => VehicleLayout.Decode(badAngle));
        }

        [Fact]
        public void LayoutsWithinToleranceCountAsTheSame()
        {
            VehicleLayout layout = Layout(seats: 2, colliders: 2);
            VehicleLayout swayed = layout with
            {
                Seats = new[] { layout.Seats[0] with { Local = layout.Seats[0].Local + new Vector3(0.03f, 0, 0), YawDegrees = 180.5f }, layout.Seats[1] },
                Colliders = new[] { layout.Colliders[0] with { Size = layout.Colliders[0].Size + new Vector3(0, 0.04f, 0) }, layout.Colliders[1] },
            };

            Assert.True(layout.IsCloseTo(swayed, 0.05f));
            Assert.True((layout with { Seats = new[] { layout.Seats[0] with { YawDegrees = -179.6f }, layout.Seats[1] } }).IsCloseTo(layout, 0.05f));
            Assert.False(layout.IsCloseTo(swayed, 0.02f));
            Assert.False(layout.IsCloseTo(Layout(seats: 3, colliders: 2), 0.05f));
            Assert.False(layout.IsCloseTo(Layout(seats: 2, colliders: 1), 0.05f));
            Assert.False(layout.IsCloseTo(Layout(seats: 2, colliders: 2, section: 1), 0.05f));
            Assert.False(layout.IsCloseTo(layout with { Seats = new[] { layout.Seats[0] with { YawDegrees = 185f }, layout.Seats[1] } }, 0.05f));
            Assert.False(layout.IsCloseTo(layout with { Colliders = new[] { layout.Colliders[0] with { Section = 1 }, layout.Colliders[1] } }, 0.05f));
            Assert.False(layout.IsCloseTo(layout with { Colliders = new[] { layout.Colliders[0] with { Center = Vector3.Zero }, layout.Colliders[1] } }, 0.05f));
        }

        [Fact]
        public void LayoutFitsOnlyBusesWithEverySectionItUses()
        {
            Assert.True(Layout(2, 1, section: 1).FitsSections(2));
            Assert.False(Layout(2, 0, section: 1).FitsSections(1));
            Assert.False(new VehicleLayout(0, Array.Empty<SeatPlace>(), new[] { new ColliderBox(1, Vector3.Zero, Vector3.One) }).FitsSections(1));
        }

        [Fact]
        public void SeatAngleIsNormalizedLikeTheWalkerYaw()
        {
            var layout = new VehicleLayout(0, new[] { new SeatPlace(0, Vector3.Zero, -90f), new SeatPlace(0, Vector3.Zero, float.NaN) }, Array.Empty<ColliderBox>());

            VehicleLayout decoded = VehicleLayout.Decode(layout.Encode());

            Assert.Equal(270f, decoded.Seats[0].YawDegrees);
            Assert.Equal(0f, decoded.Seats[1].YawDegrees);
        }

        [Fact]
        public void RequestRoundTripsAndNeedsADriver()
        {
            Assert.Equal(new RideRequest(3, 7), RideRequest.Decode(new RideRequest(3, 7).Encode()));
            Assert.Throws<MalformedPacketException>(() => RideRequest.Decode(new RideRequest(0, 7).Encode()));
            AssertRejectsExtraByte(new RideRequest(3, 7).Encode(), p => RideRequest.Decode(p));
        }

        [Fact]
        public void StateRoundTripsAndMustBeConsistent()
        {
            var boarded = new RideState(4, 3, 7, RideChange.Boarded);
            Assert.Equal(boarded, RideState.Decode(boarded.Encode()));
            Assert.True(boarded.IsRiding);
            var left = new RideState(4, 0, 0, RideChange.Ejected);
            Assert.Equal(left, RideState.Decode(left.Encode()));
            Assert.False(left.IsRiding);

            Assert.Throws<MalformedPacketException>(() => RideState.Decode(new RideState(4, 0, 0, RideChange.Boarded).Encode()));
            Assert.Throws<MalformedPacketException>(() => RideState.Decode(new RideState(4, 3, 0, RideChange.Left).Encode()));
            Assert.Throws<MalformedPacketException>(() => RideState.Decode(new RideState(4, 0, 0, (RideChange)99).Encode()));
            AssertRejectsExtraByte(boarded.Encode(), p => RideState.Decode(p));
        }

        [Fact]
        public void RefusalRoundTripsAndRejectsUnknownReasons()
        {
            var refused = new RideRefused(3, 7, RideRefusal.DoorsClosed);
            Assert.Equal(refused, RideRefused.Decode(refused.Encode()));
            Assert.Throws<MalformedPacketException>(() => RideRefused.Decode(new RideRefused(3, 7, (RideRefusal)0).Encode()));
            AssertRejectsExtraByte(refused.Encode(), p => RideRefused.Decode(p));
        }

        [Fact]
        public void LeaveOptionsAndEjectRoundTrip()
        {
            Assert.NotNull(RideLeave.Decode(new RideLeave().Encode()));
            AssertRejectsExtraByte(new RideLeave().Encode(), p => RideLeave.Decode(p));

            Assert.Equal(new RideOptions(5, false), RideOptions.Decode(new RideOptions(5, false).Encode()));
            Assert.True(RideOptions.Decode(new RideOptions(5, true).Encode()).AcceptsRides);
            byte[] badFlag = MessageCodec.Begin(MessageType.RideOptions).WriteUInt16(5).WriteByte(2).ToArray();
            Assert.Throws<MalformedPacketException>(() => RideOptions.Decode(badFlag));
            AssertRejectsExtraByte(new RideOptions(5, true).Encode(), p => RideOptions.Decode(p));

            Assert.Equal(new RideEject(8), RideEject.Decode(new RideEject(8).Encode()));
            AssertRejectsExtraByte(new RideEject(8).Encode(), p => RideEject.Decode(p));
        }

        [Fact]
        public void CreateKeepsOnlyWhatDecodeAcceptsAndFlatBoxesSurvive()
        {
            var flatFloor = new ColliderBox(0, new Vector3(0, 0.3f, 0), new Vector3(2.5f, 0f, 12f));
            VehicleLayout layout = VehicleLayout.Create(
                Enumerable.Repeat(new SeatPlace(0, Vector3.One, 0f), VehicleLayout.MaxSeats + 5)
                    .Append(new SeatPlace(9, Vector3.One, 0f))
                    .Prepend(new SeatPlace(0, new Vector3(float.NaN, 0, 0), 0f)),
                new[] { flatFloor, new ColliderBox(0, Vector3.Zero, new Vector3(1, 50f, 1)), new ColliderBox(5, Vector3.Zero, Vector3.One) });

            Assert.Equal(VehicleLayout.MaxSeats, layout.Seats.Count);
            Assert.Equal(flatFloor, Assert.Single(layout.Colliders));
            Assert.Equal(layout.Colliders, VehicleLayout.Decode(layout.Encode()).Colliders);
        }

        [Fact]
        public void CreateOrdersIndependentlyOfReadingOrder()
        {
            SeatPlace front = new(0, new Vector3(0.6f, 1f, 4f), 0f), frontLeft = new(0, new Vector3(-0.6f, 1f, 4.002f), 0f);
            SeatPlace back = new(0, new Vector3(0.6f, 1f, -3f), 0f), trailer = new(1, new Vector3(0.6f, 1f, 2f), 0f);
            ColliderBox body = new(0, new Vector3(0, 2, 0.8f), new Vector3(2.5f, 3f, 10f));
            ColliderBox trailerBody = new(1, new Vector3(0, 2, -9f), new Vector3(2.5f, 3f, 6.7f));
            ColliderBox wallLeft = new(0, new Vector3(-1.2f, 1, 0), new Vector3(0.1f, 2f, 9f));
            ColliderBox wallRight = new(0, new Vector3(1.2f, 1, 0), new Vector3(0.1f, 2f, 9.0001f));

            VehicleLayout a = VehicleLayout.Create(new[] { trailer, back, front, frontLeft }, new[] { wallRight, trailerBody, wallLeft, body });
            VehicleLayout b = VehicleLayout.Create(new[] { frontLeft, front, trailer, back }, new[] { body, wallLeft, wallRight, trailerBody });

            Assert.Equal(new[] { frontLeft, front, back, trailer }, a.Seats);
            Assert.Equal(a.Seats, b.Seats);
            Assert.Equal(new[] { body, trailerBody, wallLeft, wallRight }, a.Colliders);
            Assert.Equal(a.Colliders, b.Colliders);
        }

        static byte[] RawSeat(byte section, Vector3 local) => MessageCodec.Begin(MessageType.VehicleLayout).WriteUInt16(0).WriteByte(1)
            .WriteByte(section).WriteSingle(local.X).WriteSingle(local.Y).WriteSingle(local.Z).WriteUInt16(0).WriteByte(0).ToArray();

        static byte[] RawCollider(Vector3 center, Vector3 size) => MessageCodec.Begin(MessageType.VehicleLayout).WriteUInt16(0).WriteByte(0)
            .WriteByte(1).WriteByte(0).WriteSingle(center.X).WriteSingle(center.Y).WriteSingle(center.Z)
            .WriteSingle(size.X).WriteSingle(size.Y).WriteSingle(size.Z).ToArray();

        delegate object Decoder(ReadOnlySpan<byte> packet);

        static void AssertRejectsExtraByte(byte[] wire, Decoder decode)
        {
            Array.Resize(ref wire, wire.Length + 1);
            Assert.Throws<MalformedPacketException>(() => decode(wire));
        }
    }
}
