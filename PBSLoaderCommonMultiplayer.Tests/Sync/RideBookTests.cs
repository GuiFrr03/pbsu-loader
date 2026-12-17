using System.Linq;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Tests.Protocol;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Sync
{
    public class RideBookTests
    {
        const ushort Driver = 1;
        const ushort Passenger = 2;
        const ushort Other = 3;

        static readonly Vector3 BusAt = new(100, 0, 200);

        static BoardingView NearOpenBus(Vector3? walkerAt = null, byte doors = 0b1) => new(
            true,
            MessageTests.Snapshot(1, BusAt) with { DoorsOpenMask = doors },
            new PlayerWalkerState(Passenger, WalkerFlags.Active, walkerAt ?? BusAt + new Vector3(2, 0, 3), 0f, 0f));

        static RideRefusal? Refusal(RideBook book, ushort passenger, RideRequest request, BoardingView view) =>
            book.Board(passenger, request, view).Refusal;

        [Fact]
        public void WalkerNearAnOpenDoorBoardsAFreeSeat()
        {
            var book = new RideBook();

            RideDecision decision = book.Board(Passenger, new RideRequest(Driver, 4), NearOpenBus());

            Assert.Equal(new RideState(Passenger, Driver, 4, RideChange.Boarded), decision.Granted);
            Assert.Null(decision.Refusal);
            Assert.Equal(decision.Granted, book.RideOf(Passenger));
            Assert.Single(book.Rides);
        }

        [Fact]
        public void BoardingNeedsAPresentDriverThatIsNotYourself()
        {
            var book = new RideBook();

            Assert.Equal(RideRefusal.OwnBus, Refusal(book, Driver, new RideRequest(Driver, 0), NearOpenBus()));
            Assert.Equal(RideRefusal.DriverNotFound, Refusal(book, Passenger, new RideRequest(Driver, 0), NearOpenBus() with { DriverPresent = false }));
        }

        [Fact]
        public void BoardingNeedsAWalkerCloseToAnOpenDoor()
        {
            var book = new RideBook();
            var request = new RideRequest(Driver, 0);

            Assert.Equal(RideRefusal.NotWalking, Refusal(book, Passenger, request, NearOpenBus() with { PassengerWalker = null }));
            Assert.Equal(RideRefusal.DoorsClosed, Refusal(book, Passenger, request, NearOpenBus(doors: 0)));
            Assert.Equal(RideRefusal.DoorsClosed, Refusal(book, Passenger, request, NearOpenBus() with { DriverSnapshot = null }));
            Assert.Equal(RideRefusal.TooFar, Refusal(book, Passenger, request, NearOpenBus(BusAt + new Vector3(RideBook.MaxBoardingDistance + 1, 0, 0))));
            Assert.Equal(RideRefusal.TooFar, Refusal(book, Passenger, request, NearOpenBus(BusAt + new Vector3(0, RideBook.MaxBoardingHeight + 1, 0))));
            Assert.Empty(book.Rides);
        }

        [Fact]
        public void DriverWhoRefusesRidesKeepsWhoIsAlreadyAboard()
        {
            var book = new RideBook();
            book.Board(Passenger, new RideRequest(Driver, 0), NearOpenBus());

            book.SetAcceptsRides(Driver, false);

            Assert.False(book.AcceptsRides(Driver));
            Assert.Equal(new RideOptions(Driver, false), Assert.Single(book.RefusingDrivers));
            Assert.Equal(RideRefusal.NotAccepting, Refusal(book, Other, new RideRequest(Driver, 1), NearOpenBus()));
            Assert.NotNull(book.RideOf(Passenger));
            Assert.NotNull(book.Board(Passenger, new RideRequest(Driver, 2), NearOpenBus()).Granted);

            book.SetAcceptsRides(Driver, true);
            Assert.True(book.AcceptsRides(Driver));
            Assert.Empty(book.RefusingDrivers);
        }

        [Fact]
        public void SeatHoldsOnePassengerAndMustExist()
        {
            var book = new RideBook();
            book.Board(Passenger, new RideRequest(Driver, 0), NearOpenBus());

            Assert.Equal(RideRefusal.SeatTaken, Refusal(book, Other, new RideRequest(Driver, 0), NearOpenBus()));
            Assert.Equal(RideRefusal.SeatInvalid, Refusal(book, Other, new RideRequest(Driver, RideBook.GenericSeatLimit), NearOpenBus()));

            book.SetLayout(RideMessageTests.Layout(seats: 3) with { PlayerId = Driver });
            Assert.Equal(RideRefusal.SeatInvalid, Refusal(book, Other, new RideRequest(Driver, 3), NearOpenBus()));
            Assert.NotNull(book.Board(Other, new RideRequest(Driver, 2), NearOpenBus()).Granted);
        }

        [Fact]
        public void PassengerChangesSeatInsideTheBusWithoutTheDoorCheck()
        {
            var book = new RideBook();
            book.Board(Passenger, new RideRequest(Driver, 0), NearOpenBus());
            BoardingView movingWithDoorsShut = NearOpenBus(doors: 0) with { PassengerWalker = null };

            RideDecision same = book.Board(Passenger, new RideRequest(Driver, 0), movingWithDoorsShut);
            RideDecision moved = book.Board(Passenger, new RideRequest(Driver, 5), movingWithDoorsShut);

            Assert.Equal((byte)0, same.Granted!.SeatIndex);
            Assert.Equal((byte)5, moved.Granted!.SeatIndex);
            Assert.Single(book.Rides);
        }

        [Fact]
        public void RidesDoNotChainOrLeaveABusWithPassengersBehind()
        {
            var book = new RideBook();
            book.Board(Passenger, new RideRequest(Driver, 0), NearOpenBus());

            Assert.Equal(RideRefusal.AlreadyRiding, Refusal(book, Passenger, new RideRequest(Other, 0), NearOpenBus()));
            Assert.Equal(RideRefusal.DriverIsRiding, Refusal(book, Other, new RideRequest(Passenger, 0), NearOpenBus()));
            Assert.Equal(RideRefusal.HasPassengers, Refusal(book, Driver, new RideRequest(Other, 0), NearOpenBus()));
        }

        [Fact]
        public void LeaveAndEjectEndOnlyTheRightRide()
        {
            var book = new RideBook();
            book.Board(Passenger, new RideRequest(Driver, 0), NearOpenBus());
            book.Board(Other, new RideRequest(Driver, 1), NearOpenBus());

            Assert.Null(book.Eject(Passenger, Other));
            Assert.Equal(new RideEnd(new RideState(Other, 0, 0, RideChange.Ejected), Driver), book.Eject(Driver, Other));
            Assert.Null(book.Eject(Driver, Other));
            Assert.Equal(new RideEnd(new RideState(Passenger, 0, 0, RideChange.Left), Driver), book.Leave(Passenger));
            Assert.Null(book.Leave(Passenger));
            Assert.Empty(book.Rides);
        }

        [Fact]
        public void EjectedPassengerCannotBoardThatBusAgainUntilTheDriverChangesBus()
        {
            var book = new RideBook();
            book.Board(Passenger, new RideRequest(Driver, 0), NearOpenBus());
            book.Eject(Driver, Passenger);

            Assert.Equal(RideRefusal.Ejected, Refusal(book, Passenger, new RideRequest(Driver, 1), NearOpenBus()));
            Assert.NotNull(book.Board(Other, new RideRequest(Driver, 1), NearOpenBus()).Granted);

            book.VehicleChanged(Driver);
            Assert.NotNull(book.Board(Passenger, new RideRequest(Driver, 2), NearOpenBus()).Granted);
        }

        [Fact]
        public void EjectionIsForgottenWhenEitherPlayerLeaves()
        {
            var book = new RideBook();
            book.Board(Passenger, new RideRequest(Driver, 0), NearOpenBus());
            book.Eject(Driver, Passenger);
            book.RemovePlayer(Passenger);
            Assert.NotNull(book.Board(Passenger, new RideRequest(Driver, 0), NearOpenBus()).Granted);

            book.Eject(Driver, Passenger);
            book.RemovePlayer(Driver);
            Assert.NotNull(book.Board(Passenger, new RideRequest(Driver, 0), NearOpenBus()).Granted);
        }

        [Fact]
        public void LayoutWithoutSeatsKeepsTheGenericGrid()
        {
            var book = new RideBook();
            book.Board(Passenger, new RideRequest(Driver, 40), NearOpenBus());

            Assert.Empty(book.SetLayout(RideMessageTests.Layout(seats: 0, colliders: 2) with { PlayerId = Driver }));

            Assert.NotNull(book.RideOf(Passenger));
            Assert.NotNull(book.Board(Other, new RideRequest(Driver, 41), NearOpenBus()).Granted);
            Assert.Equal(RideRefusal.SeatInvalid, Refusal(book, Other, new RideRequest(Driver, RideBook.GenericSeatLimit), NearOpenBus()));
        }

        [Fact]
        public void ShorterLayoutDropsOnlyPassengersOnRemovedSeats()
        {
            var book = new RideBook();
            book.Board(Passenger, new RideRequest(Driver, 1), NearOpenBus());
            book.Board(Other, new RideRequest(Driver, 10), NearOpenBus());

            RideEnd ended = Assert.Single(book.SetLayout(RideMessageTests.Layout(seats: 4) with { PlayerId = Driver }));

            Assert.Equal(new RideState(Other, 0, 0, RideChange.SeatRemoved), ended.Message);
            Assert.NotNull(book.RideOf(Passenger));
            Assert.Single(book.Layouts);
        }

        [Fact]
        public void ResentLayoutEndsOnlyRidesWhoseSeatMoved()
        {
            var book = new RideBook();
            VehicleLayout first = RideMessageTests.Layout(seats: 4) with { PlayerId = Driver };
            book.SetLayout(first);
            book.Board(Passenger, new RideRequest(Driver, 0), NearOpenBus());
            book.Board(Other, new RideRequest(Driver, 2), NearOpenBus());

            Assert.Empty(book.SetLayout(first with { Seats = first.Seats.ToArray() }));

            var shifted = first.Seats.ToList();
            shifted.Insert(1, new SeatPlace(0, new Vector3(-0.6f, 1.1f, -4.6f), 180f));
            RideEnd ended = Assert.Single(book.SetLayout(first with { Seats = shifted }));

            Assert.Equal(new RideState(Other, 0, 0, RideChange.SeatRemoved), ended.Message);
            Assert.NotNull(book.RideOf(Passenger));
        }

        [Fact]
        public void ChangingVehicleEndsRidesBothWaysAndForgetsTheLayout()
        {
            var book = new RideBook();
            book.SetLayout(RideMessageTests.Layout(seats: 4) with { PlayerId = Driver });
            book.Board(Passenger, new RideRequest(Driver, 1), NearOpenBus());

            RideEnd asDriver = Assert.Single(book.VehicleChanged(Driver));
            Assert.Equal(RideChange.DriverGone, asDriver.Message.Change);
            Assert.Equal(Driver, asDriver.FormerDriverId);
            Assert.Empty(book.Layouts);

            book.Board(Passenger, new RideRequest(Other, 1), NearOpenBus());
            RideEnd asPassenger = Assert.Single(book.VehicleChanged(Passenger));
            Assert.Equal(new RideEnd(new RideState(Passenger, 0, 0, RideChange.PassengerGone), Other), asPassenger);
            Assert.Empty(book.VehicleChanged(Passenger));
        }

        [Fact]
        public void RemovingAPlayerForgetsEverythingAboutThem()
        {
            var book = new RideBook();
            book.SetLayout(RideMessageTests.Layout(seats: 4) with { PlayerId = Driver });
            book.Board(Passenger, new RideRequest(Driver, 1), NearOpenBus());
            book.SetAcceptsRides(Driver, false);
            book.SetAcceptsRides(Other, true);

            Assert.Equal(RideChange.DriverGone, Assert.Single(book.RemovePlayer(Driver)).Message.Change);

            Assert.Empty(book.Layouts);
            Assert.Empty(book.RefusingDrivers);
            Assert.Empty(book.Rides);
            Assert.True(book.AcceptsRides(Driver));
            Assert.Empty(book.RemovePlayer(Driver).ToList());
        }
    }
}
