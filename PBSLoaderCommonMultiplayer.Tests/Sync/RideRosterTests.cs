using System.Linq;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Sync
{
    public class RideRosterTests
    {
        const ushort Driver = 1;
        const ushort Passenger = 2;
        const ushort Other = 3;

        static RideState Boarded(ushort passenger, ushort driver, byte seat) => new(passenger, driver, seat, RideChange.Boarded);

        static RideState Ended(ushort passenger, RideChange change) => new(passenger, 0, 0, change);

        static readonly Vector3[] Seats = { new(0, 1, 4), new(0, 1, 2), new(0, 1, 0), new(0, 1, -2) };

        [Fact]
        public void BoardingAndLeavingFollowTheServer()
        {
            var roster = new RideRoster();

            Assert.Equal((ushort)0, roster.Apply(Boarded(Passenger, Driver, 3)));
            Assert.True(roster.IsRiding(Passenger));
            Assert.Equal((byte)3, roster.RideOf(Passenger)!.SeatIndex);
            Assert.True(roster.HasPassengers(Driver));

            Assert.Equal(Driver, roster.Apply(Ended(Passenger, RideChange.Left)));
            Assert.False(roster.IsRiding(Passenger));
            Assert.Null(roster.RideOf(Passenger));
            Assert.False(roster.HasPassengers(Driver));
        }

        [Fact]
        public void PassengersAreListedBySeat()
        {
            var roster = new RideRoster();
            roster.Apply(Boarded(Other, Driver, 5));
            roster.Apply(Boarded(Passenger, Driver, 1));
            roster.Apply(Boarded(7, 9, 0));

            Assert.Equal(new[] { Passenger, Other }, roster.PassengersOf(Driver).Select(r => r.PassengerId));
            Assert.Equal(3, roster.Rides.Count());
        }

        [Fact]
        public void DriverOptionsAreRemembered()
        {
            var roster = new RideRoster();
            Assert.True(roster.AcceptsRides(Driver));

            roster.Apply(new RideOptions(Driver, AcceptsRides: false));
            Assert.False(roster.AcceptsRides(Driver));

            roster.Apply(new RideOptions(Driver, AcceptsRides: true));
            Assert.True(roster.AcceptsRides(Driver));
        }

        [Fact]
        public void NearestFreeSeatSkipsOthersButNotYourOwn()
        {
            var roster = new RideRoster();
            Vector3 atMiddleDoor = new(1.5f, 0.5f, 0.2f);

            Assert.Equal(2, roster.NearestFreeSeat(Driver, Seats, atMiddleDoor, Passenger));

            roster.Apply(Boarded(Other, Driver, 2));
            Assert.Equal(1, roster.NearestFreeSeat(Driver, Seats, atMiddleDoor, Passenger));

            roster.Apply(Boarded(Passenger, 9, 2));
            Assert.Equal(1, roster.NearestFreeSeat(Driver, Seats, atMiddleDoor, Passenger));

            roster.Apply(Boarded(Passenger, Driver, 0));
            Assert.Equal(1, roster.NearestFreeSeat(Driver, Seats, atMiddleDoor, Passenger));
            Assert.Equal(2, roster.NearestFreeSeat(Driver, Seats, atMiddleDoor, Other));
        }

        [Fact]
        public void NoFreeSeatGivesMinusOne()
        {
            var roster = new RideRoster();
            for (byte seat = 0; seat < Seats.Length; seat++) roster.Apply(Boarded((ushort)(10 + seat), Driver, seat));

            Assert.Equal(-1, roster.NearestFreeSeat(Driver, Seats, Vector3.Zero, Passenger));
            Assert.Equal(-1, roster.NearestFreeSeat(Driver, System.Array.Empty<Vector3>(), Vector3.Zero, Passenger));
        }

        [Fact]
        public void AimedSeatIsTheFreeOneClosestToTheLine()
        {
            var roster = new RideRoster();
            roster.Apply(Boarded(Passenger, Driver, 0));
            Vector3 eye = new(0, 1.7f, 4f);
            Vector3 lookingBack = new(0, -0.1f, -1f);

            Assert.Equal(3, roster.AimedFreeSeat(Driver, Seats, eye, lookingBack, Passenger, 8f, 0.5f));

            roster.Apply(Boarded(Other, Driver, 3));
            Assert.Equal(2, roster.AimedFreeSeat(Driver, Seats, eye, lookingBack, Passenger, 8f, 0.5f));
            Assert.Equal(1, roster.AimedFreeSeat(Driver, Seats, eye, lookingBack, Passenger, 3f, 0.5f));
            Assert.Equal(-1, roster.AimedFreeSeat(Driver, Seats, eye, lookingBack, Passenger, 1.5f, 0.5f));
            Assert.Equal(-1, roster.AimedFreeSeat(Driver, Seats, eye, new Vector3(1, 0, 0), Passenger, 8f, 0.5f));
            Assert.Equal(-1, roster.AimedFreeSeat(Driver, Seats, eye, new Vector3(0, 0, 1), Passenger, 8f, 0.5f));
        }

        [Fact]
        public void PlayerWhoLeftTakesTheirRidesAlong()
        {
            var roster = new RideRoster();
            roster.Apply(Boarded(Passenger, Driver, 0));
            roster.Apply(Boarded(Other, Driver, 1));
            roster.Apply(Boarded(Driver, 9, 0));
            roster.Apply(new RideOptions(Driver, AcceptsRides: false));

            roster.RemovePlayer(Driver);

            Assert.Empty(roster.Rides);
            Assert.True(roster.AcceptsRides(Driver));
        }

        [Fact]
        public void VersionMovesWithEveryRideChange()
        {
            var roster = new RideRoster();
            int start = roster.Version;

            roster.Apply(Boarded(Passenger, Driver, 0));
            int boarded = roster.Version;
            roster.Apply(new RideOptions(Driver, AcceptsRides: false));
            roster.RemovePlayer(Driver);
            int removed = roster.Version;
            roster.Clear();

            Assert.True(boarded > start);
            Assert.True(removed > boarded);
            Assert.True(roster.Version > removed);
        }

        [Fact]
        public void ClearForgetsEverything()
        {
            var roster = new RideRoster();
            roster.Apply(Boarded(Passenger, Driver, 0));
            roster.Apply(new RideOptions(Driver, AcceptsRides: false));

            roster.Clear();

            Assert.Empty(roster.Rides);
            Assert.True(roster.AcceptsRides(Driver));
        }

        [Fact]
        public void BoardingReachUsesAnySection()
        {
            Vector3[] sections = { new(0, 0, 0), new(0, 0, -30) };

            Assert.True(RideBook.IsWithinBoardingReach(new Vector3(3, 1, -40), sections));
            Assert.False(RideBook.IsWithinBoardingReach(new Vector3(20, 0, -15), sections));
            Assert.False(RideBook.IsWithinBoardingReach(new Vector3(1, 7, 0), sections));
        }
    }
}
