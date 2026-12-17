using System.IO;
using System.Linq;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Tests.Protocol;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Server
{
    public class RideSessionTests
    {
        static readonly Vector3 BusAt = new(50, 0, 80);

        sealed class Ride
        {
            public readonly SessionHarness Harness;
            public readonly int Driver;
            public readonly int Passenger;
            public readonly ushort DriverId;
            public readonly ushort PassengerId;

            public Ride(bool rides = true)
            {
                Harness = new SessionHarness(rides: rides);
                Driver = Harness.Join("Motorista");
                Passenger = Harness.Join("Passageiro");
                DriverId = Harness.IdOf(Driver);
                PassengerId = Harness.IdOf(Passenger);
                Send(Driver, MessageTests.Snapshot(1, BusAt).Encode());
                Send(Passenger, new PlayerWalkerState(0, WalkerFlags.Active, BusAt + new Vector3(3, 0, 0), 0f, 0f).Encode());
                Harness.Transport.Clear();
            }

            public void Send(int peer, byte[] packet) => Harness.Session.OnPacket(peer, packet, Harness.Now);

            public RideState[] States(int peer) => Harness.Transport.To(peer, MessageType.RideState).Select(p => RideState.Decode(p)).ToArray();

            public RideRefused[] Refusals(int peer) => Harness.Transport.To(peer, MessageType.RideRefused).Select(p => RideRefused.Decode(p)).ToArray();

            public void Board(byte seat = 0) => Send(Passenger, new RideRequest(DriverId, seat).Encode());
        }

        [Fact]
        public void JoiningPlayerLearnsWhatTheServerSupports()
        {
            var on = new SessionHarness();
            SessionFeatures features = SessionFeatures.Decode(Assert.Single(on.Transport.To(on.Join(), MessageType.SessionFeatures)));
            Assert.True(features.HasRides);
            Assert.True(features.HasVehicleLayouts);

            var off = new SessionHarness(rides: false);
            SessionFeatures limited = SessionFeatures.Decode(Assert.Single(off.Transport.To(off.Join(), MessageType.SessionFeatures)));
            Assert.False(limited.HasRides);
            Assert.True(limited.HasVehicleLayouts);
        }

        [Fact]
        public void GrantedRideReachesEveryoneAndIsLogged()
        {
            var ride = new Ride();
            int watcher = ride.Harness.Join("Plateia");
            ride.Harness.Transport.Clear();

            ride.Board(seat: 3);

            var expected = new RideState(ride.PassengerId, ride.DriverId, 3, RideChange.Boarded);
            Assert.Equal(expected, Assert.Single(ride.States(ride.Passenger)));
            Assert.Equal(expected, Assert.Single(ride.States(ride.Driver)));
            Assert.Equal(expected, Assert.Single(ride.States(watcher)));
            Assert.Contains("ride_boarded", ride.Harness.Log.Operations);
        }

        [Fact]
        public void RefusalGoesOnlyToWhoAskedAndIsNotAFault()
        {
            var ride = new Ride();
            ride.Send(ride.Driver, (MessageTests.Snapshot(2, BusAt) with { DoorsOpenMask = 0 }).Encode());

            ride.Board();

            Assert.Equal(new RideRefused(ride.DriverId, 0, RideRefusal.DoorsClosed), Assert.Single(ride.Refusals(ride.Passenger)));
            Assert.Empty(ride.Refusals(ride.Driver));
            Assert.Empty(ride.States(ride.Driver));
            Assert.Contains("ride_refused", ride.Harness.Log.Operations);
            Assert.Equal(0L, ride.Harness.Session.Stats.InvalidPackets);
        }

        [Fact]
        public void RequestToAMissingDriverIsRefused()
        {
            var ride = new Ride();

            ride.Send(ride.Passenger, new RideRequest(999, 0).Encode());

            Assert.Equal(RideRefusal.DriverNotFound, Assert.Single(ride.Refusals(ride.Passenger)).Reason);
        }

        [Fact]
        public void LayoutIsStampedRelayedAndKeptForLateJoiners()
        {
            var ride = new Ride();

            ride.Send(ride.Driver, (RideMessageTests.Layout(seats: 2) with { PlayerId = 77 }).Encode());

            VehicleLayout relayed = VehicleLayout.Decode(Assert.Single(ride.Harness.Transport.To(ride.Passenger, MessageType.VehicleLayout)));
            Assert.Equal(ride.DriverId, relayed.PlayerId);
            Assert.Empty(ride.Harness.Transport.To(ride.Driver, MessageType.VehicleLayout));

            int late = ride.Harness.Join("Atrasado");
            Assert.Equal(ride.DriverId, VehicleLayout.Decode(Assert.Single(ride.Harness.Transport.To(late, MessageType.VehicleLayout))).PlayerId);
        }

        [Fact]
        public void LayoutForSectionsTheBusDoesNotHaveIsDropped()
        {
            var ride = new Ride();

            ride.Send(ride.Driver, RideMessageTests.Layout(seats: 2, section: 3).Encode());

            Assert.Empty(ride.Harness.Transport.To(ride.Passenger, MessageType.VehicleLayout));
            Assert.Equal(0L, ride.Harness.Session.Stats.InvalidPackets);
        }

        [Fact]
        public void ShorterLayoutEndsTheRideOnTheRemovedSeat()
        {
            var ride = new Ride();
            ride.Board(seat: 10);

            ride.Send(ride.Driver, RideMessageTests.Layout(seats: 4).Encode());

            Assert.Equal(RideChange.SeatRemoved, ride.States(ride.Passenger).Last().Change);
        }

        [Fact]
        public void DriverOptionIsRelayedOnceAndSentToLateJoiners()
        {
            var ride = new Ride();

            ride.Send(ride.Driver, new RideOptions(0, false).Encode());
            ride.Send(ride.Driver, new RideOptions(0, false).Encode());

            Assert.Single(ride.Harness.Log.Operations, "ride_options");
            RideOptions relayed = RideOptions.Decode(Assert.Single(ride.Harness.Transport.To(ride.Passenger, MessageType.RideOptions)));
            Assert.Equal(new RideOptions(ride.DriverId, false), relayed);
            ride.Board();
            Assert.Equal(RideRefusal.NotAccepting, Assert.Single(ride.Refusals(ride.Passenger)).Reason);

            int late = ride.Harness.Join("Atrasado");
            Assert.Single(ride.Harness.Transport.To(late, MessageType.RideOptions));
        }

        [Fact]
        public void LateJoinerSeesWhoIsSeated()
        {
            var ride = new Ride();
            ride.Board(seat: 2);

            int late = ride.Harness.Join("Atrasado");

            Assert.Equal(new RideState(ride.PassengerId, ride.DriverId, 2, RideChange.Boarded), Assert.Single(ride.States(late)));
        }

        [Fact]
        public void PassengerLeavesAndDriverEjects()
        {
            var ride = new Ride();
            ride.Board();
            ride.Send(ride.Passenger, new RideLeave().Encode());
            Assert.Equal(RideChange.Left, ride.States(ride.Driver).Last().Change);

            ride.Send(ride.Passenger, new PlayerWalkerState(0, WalkerFlags.Active, BusAt, 0f, 0f).Encode());
            ride.Board();
            ride.Send(ride.Passenger, new RideEject(ride.PassengerId).Encode());
            Assert.True(ride.States(ride.Driver).Last().IsRiding);

            ride.Send(ride.Driver, new RideEject(ride.PassengerId).Encode());
            Assert.Equal(RideChange.Ejected, ride.States(ride.Passenger).Last().Change);
            var ejected = ride.Harness.Log.Events.Last(e => e.Operation == "ride_ended");
            Assert.Equal(ride.DriverId, ejected.PlayerId);
            Assert.Equal($"Ejected: passenger {ride.PassengerId} driver {ride.DriverId}", ejected.Reason);

            ride.Board();
            Assert.Equal(RideRefusal.Ejected, ride.Refusals(ride.Passenger).Last().Reason);
        }

        [Fact]
        public void RealVehicleChangeEndsTheRideButTheSpawnRepeatDoesNot()
        {
            var ride = new Ride();
            ride.Board();

            ride.Send(ride.Driver, new ChangeVehicle(MessageTests.Bus).Encode());
            Assert.DoesNotContain(ride.States(ride.Passenger), s => !s.IsRiding);

            ride.Send(ride.Driver, new ChangeVehicle(new VehicleChoice("Outro.ini", "x.txt", 1)).Encode());
            Assert.Equal(RideChange.DriverGone, ride.States(ride.Passenger).Last().Change);
        }

        [Fact]
        public void DriverDisconnectingEndsTheRideBeforeLeaving()
        {
            var ride = new Ride();
            ride.Board();

            ride.Harness.Session.OnDisconnected(ride.Driver);

            Assert.Equal(RideChange.DriverGone, ride.States(ride.Passenger).Last().Change);
        }

        [Fact]
        public void DisabledRidesRefuseRequestsAndIgnoreTheRest()
        {
            var ride = new Ride(rides: false);

            ride.Board();
            ride.Send(ride.Passenger, new RideLeave().Encode());
            ride.Send(ride.Driver, new RideOptions(0, false).Encode());
            ride.Send(ride.Driver, new RideEject(ride.PassengerId).Encode());

            Assert.Equal(RideRefusal.Unavailable, Assert.Single(ride.Refusals(ride.Passenger)).Reason);
            Assert.Empty(ride.States(ride.Passenger));
            Assert.Empty(ride.Harness.Transport.To(ride.Passenger, MessageType.RideOptions));
            Assert.Empty(ride.Harness.Transport.To(ride.Harness.Join("Atrasado"), MessageType.RideOptions));
            Assert.Equal(0L, ride.Harness.Session.Stats.InvalidPackets);
        }

        [Fact]
        public void MalformedRideMessageCountsAsInvalid()
        {
            var ride = new Ride();
            byte[] wire = new RideLeave().Encode();
            System.Array.Resize(ref wire, wire.Length + 1);

            ride.Send(ride.Passenger, wire);

            Assert.Equal(1L, ride.Harness.Session.Stats.InvalidPackets);
        }

        [Fact]
        public void RideRequestsShareTheControlRateLimit()
        {
            var ride = new Ride();

            for (int i = 0; i < 40; i++) ride.Board((byte)(i % 3));

            Assert.True(ride.Harness.Session.Stats.RateLimited > 0);
        }

        [Fact]
        public void ConfigOffersRidesByDefaultAndCanTurnThemOff()
        {
            Assert.True(ServerConfigLoader.Parse("[mapa]\nnome = \"M\"", Path.GetTempPath()).Config!.Rides);
            Assert.False(ServerConfigLoader.Parse("[mapa]\nnome = \"M\"\n[carona]\nhabilitado = false", Path.GetTempPath()).Config!.Rides);

            ServerConfigLoader.Result bad = ServerConfigLoader.Parse("[mapa]\nnome = \"M\"\n[carona]\nhabilitado = \"sim\"", Path.GetTempPath());
            Assert.Null(bad.Config);
            Assert.Contains(bad.Errors, e => e.Contains("carona.habilitado"));
        }
    }
}
