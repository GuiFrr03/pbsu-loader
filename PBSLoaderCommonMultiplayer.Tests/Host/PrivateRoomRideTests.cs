using System.Linq;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Host;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Tests.Protocol;
using Xunit;
using static PBSLoaderCommonMultiplayer.Tests.Host.PrivateRoomTests;

namespace PBSLoaderCommonMultiplayer.Tests.Host
{
    public class PrivateRoomRideTests
    {
        const int DriverPeer = 10;
        const int PassengerPeer = 20;
        const int WatcherPeer = 30;
        static readonly Vector3 BusAt = new(10, 0, 20);

        sealed class Room : System.IDisposable
        {
            public readonly FakeHostTransport Transport = new();
            readonly ServerIdentity _identity = ServerIdentity.Create();
            public readonly PrivateRoomEngine Engine;
            public readonly ushort DriverId;
            public readonly ushort PassengerId;

            public Room()
            {
                Engine = new PrivateRoomEngine(Transport, _identity, new PrivateRoomConfig("Sala", "Mapa"), nowMs: 100);
                DriverId = JoinPeer(Engine, Transport, DriverPeer, "Host", "", new VehicleChoice("a.ini", "s.txt", 1), 110);
                PassengerId = JoinPeer(Engine, Transport, PassengerPeer, "Amigo", "", new VehicleChoice("b.ini", "s.txt", 1), 120);
                Send(DriverPeer, MessageTests.Snapshot(1, BusAt, sections: 1).Encode());
                Send(PassengerPeer, new PlayerWalkerState(0, WalkerFlags.Active, BusAt + new Vector3(2, 0, 0), 0f, 0f).Encode());
                Transport.ClearSent();
            }

            public void Send(int peer, byte[] packet) => Engine.OnPacket(peer, packet, 300);

            public RideState[] States(int peer) => Transport.OfType(peer, MessageType.RideState).Select(p => RideState.Decode(p)).ToArray();

            public void Dispose() => _identity.Dispose();
        }

        [Fact]
        public void RoomAnnouncesRidesAndLayoutsToEveryJoiner()
        {
            using var room = new Room();

            JoinPeer(room.Engine, room.Transport, WatcherPeer, "Plateia", "", new VehicleChoice("c.ini", "s.txt", 1), 200);

            SessionFeatures features = SessionFeatures.Decode(Assert.Single(room.Transport.OfType(WatcherPeer, MessageType.SessionFeatures)));
            Assert.True(features.HasRides && features.HasVehicleLayouts);
        }

        [Fact]
        public void BoardingIsBroadcastAndRefusalGoesOnlyToWhoAsked()
        {
            using var room = new Room();

            room.Send(PassengerPeer, new RideRequest(room.PassengerId, 0).Encode());
            Assert.Equal(RideRefusal.OwnBus, RideRefused.Decode(Assert.Single(room.Transport.OfType(PassengerPeer, MessageType.RideRefused))).Reason);
            Assert.Empty(room.Transport.OfType(DriverPeer, MessageType.RideRefused));

            room.Send(PassengerPeer, new RideRequest(room.DriverId, 1).Encode());
            var expected = new RideState(room.PassengerId, room.DriverId, 1, RideChange.Boarded);
            Assert.Equal(expected, Assert.Single(room.States(DriverPeer)));
            Assert.Equal(expected, Assert.Single(room.States(PassengerPeer)));
        }

        [Fact]
        public void LateJoinerGetsLayoutsOptionsAndSeatedPassengers()
        {
            using var room = new Room();
            room.Send(DriverPeer, (RideMessageTests.Layout(seats: 4) with { PlayerId = 55 }).Encode());
            room.Send(PassengerPeer, new RideRequest(room.DriverId, 2).Encode());
            room.Send(DriverPeer, new RideOptions(0, false).Encode());
            room.Send(DriverPeer, new RideOptions(0, false).Encode());

            Assert.Equal(room.DriverId, VehicleLayout.Decode(Assert.Single(room.Transport.OfType(PassengerPeer, MessageType.VehicleLayout))).PlayerId);
            Assert.Single(room.Transport.OfType(PassengerPeer, MessageType.RideOptions));

            JoinPeer(room.Engine, room.Transport, WatcherPeer, "Plateia", "", new VehicleChoice("c.ini", "s.txt", 1), 400);
            Assert.Single(room.Transport.OfType(WatcherPeer, MessageType.VehicleLayout));
            Assert.Equal(new RideOptions(room.DriverId, false), RideOptions.Decode(Assert.Single(room.Transport.OfType(WatcherPeer, MessageType.RideOptions))));
            Assert.True(Assert.Single(room.States(WatcherPeer)).IsRiding);
        }

        [Fact]
        public void RideMessagesAreRateLimitedPerPlayer()
        {
            using var room = new Room();
            byte[] layout = RideMessageTests.Layout(seats: 2).Encode();

            for (int i = 0; i < 50; i++) room.Send(DriverPeer, layout);

            Assert.Equal(20, room.Transport.OfType(PassengerPeer, MessageType.VehicleLayout).Count);
            room.Engine.OnPacket(DriverPeer, layout, 1300);
            Assert.Equal(21, room.Transport.OfType(PassengerPeer, MessageType.VehicleLayout).Count);
        }

        [Fact]
        public void LayoutForMissingSectionsIsIgnored()
        {
            using var room = new Room();

            room.Send(DriverPeer, RideMessageTests.Layout(seats: 2, section: 1).Encode());

            Assert.Empty(room.Transport.OfType(PassengerPeer, MessageType.VehicleLayout));
        }

        [Fact]
        public void RideEndsOnLeaveEjectVehicleChangeAndDisconnect()
        {
            using var room = new Room();
            room.Send(DriverPeer, (RideMessageTests.Layout(seats: 8)).Encode());
            room.Send(PassengerPeer, new RideRequest(room.DriverId, 6).Encode());
            room.Send(DriverPeer, RideMessageTests.Layout(seats: 3).Encode());
            Assert.Equal(RideChange.SeatRemoved, room.States(PassengerPeer).Last().Change);

            room.Send(PassengerPeer, new RideRequest(room.DriverId, 0).Encode());
            room.Send(PassengerPeer, new RideLeave().Encode());
            Assert.Equal(RideChange.Left, room.States(DriverPeer).Last().Change);

            room.Send(PassengerPeer, new RideRequest(room.DriverId, 0).Encode());
            room.Send(DriverPeer, new ChangeVehicle(new VehicleChoice("z.ini", "s.txt", 1)).Encode());
            Assert.Equal(RideChange.DriverGone, room.States(PassengerPeer).Last().Change);

            room.Send(DriverPeer, MessageTests.Snapshot(2, BusAt, sections: 1).Encode());
            room.Send(PassengerPeer, new RideRequest(room.DriverId, 0).Encode());
            room.Send(DriverPeer, new RideEject(room.PassengerId).Encode());
            Assert.Equal(RideChange.Ejected, room.States(PassengerPeer).Last().Change);
            room.Send(PassengerPeer, new RideRequest(room.DriverId, 0).Encode());
            Assert.Equal(RideRefusal.Ejected, RideRefused.Decode(room.Transport.OfType(PassengerPeer, MessageType.RideRefused).Last()).Reason);

            room.Send(DriverPeer, new ChangeVehicle(new VehicleChoice("y.ini", "s.txt", 1)).Encode());
            room.Send(DriverPeer, MessageTests.Snapshot(3, BusAt, sections: 1).Encode());
            room.Send(PassengerPeer, new RideRequest(room.DriverId, 0).Encode());
            room.Engine.OnPeerDisconnected(PassengerPeer);
            Assert.Equal(RideChange.PassengerGone, room.States(DriverPeer).Last().Change);
        }
    }
}
