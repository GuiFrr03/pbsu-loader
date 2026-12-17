using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Messages;

namespace PBSLoaderCommonMultiplayer.Protocol.Sync
{
    /// <summary>O que o servidor sabe dos dois jogadores no momento de um <see cref="RideRequest"/>.</summary>
    public readonly record struct BoardingView(bool DriverPresent, VehicleSnapshot? DriverSnapshot, PlayerWalkerState? PassengerWalker);

    /// <summary>Resultado de um pedido: <see cref="Granted"/> para difundir a todos ou <see cref="Refusal"/> para quem pediu.</summary>
    public readonly record struct RideDecision(RideState? Granted, RideRefusal? Refusal)
    {
        internal static RideDecision Refuse(RideRefusal reason) => new(null, reason);
    }

    /// <summary>Carona que acabou: <see cref="Message"/> vai para todos; <see cref="FormerDriverId"/> é para o log.</summary>
    public readonly record struct RideEnd(RideState Message, ushort FormerDriverId);

    /// <summary>
    /// Estado da carona de uma sessão (ADR-MP10), igual no servidor dedicado e no host P2P: bancos de cada motorista,
    /// quem recusa caronas e quem está sentado onde. Um passageiro ocupa um banco só e um banco tem um passageiro só.
    /// Não envia nada: devolve as mudanças para a sessão difundir.
    /// </summary>
    public sealed class RideBook
    {
        /// <summary>Bancos aceitos de um motorista sem <see cref="VehicleLayout"/> com bancos (o cliente usa a grade genérica).</summary>
        public const int GenericSeatLimit = 64;

        /// <summary>
        /// Distância no plano (m) do passageiro à origem de alguma seção do ônibus. Larga de propósito, porque a origem fica no
        /// meio da seção; o cliente confere a porta de perto.
        /// </summary>
        public const float MaxBoardingDistance = 16f;

        public const float MaxBoardingHeight = 6f;

        readonly Dictionary<ushort, VehicleLayout> _layouts = new();
        readonly HashSet<ushort> _refusingRides = new();
        readonly Dictionary<ushort, RideState> _ridesByPassenger = new();
        readonly Dictionary<ushort, HashSet<ushort>> _ejectedByDriver = new();

        public IEnumerable<VehicleLayout> Layouts => _layouts.Values;
        public IEnumerable<RideState> Rides => _ridesByPassenger.Values;
        public IEnumerable<RideOptions> RefusingDrivers => _refusingRides.Select(id => new RideOptions(id, AcceptsRides: false));

        public bool AcceptsRides(ushort driverId) => !_refusingRides.Contains(driverId);

        public RideState? RideOf(ushort passengerId) => _ridesByPassenger.TryGetValue(passengerId, out RideState? ride) ? ride : null;

        /// <summary>
        /// Guarda os bancos do motorista e tira quem estava num banco que deixou de existir. Lista sem bancos (o ônibus em
        /// jogo não tinha marcadores) mantém a grade genérica.
        /// </summary>
        public IReadOnlyList<RideEnd> SetLayout(VehicleLayout layout)
        {
            _layouts.TryGetValue(layout.PlayerId, out VehicleLayout? previous);
            _layouts[layout.PlayerId] = layout;
            int seats = SeatCountOf(layout.PlayerId);
            return EndRides(r => r.DriverId == layout.PlayerId && (r.SeatIndex >= seats || SeatMoved(previous, layout, r.SeatIndex)), RideChange.SeatRemoved);
        }

        static bool SeatMoved(VehicleLayout? previous, VehicleLayout current, int seatIndex) =>
            previous != null && seatIndex < previous.Seats.Count && seatIndex < current.Seats.Count
            && previous.Seats[seatIndex] != current.Seats[seatIndex];

        int SeatCountOf(ushort driverId) =>
            _layouts.TryGetValue(driverId, out VehicleLayout? layout) && layout.Seats.Count > 0 ? layout.Seats.Count : GenericSeatLimit;

        public void SetAcceptsRides(ushort driverId, bool accepts)
        {
            if (accepts) _refusingRides.Remove(driverId);
            else _refusingRides.Add(driverId);
        }

        public RideDecision Board(ushort passengerId, RideRequest request, BoardingView view)
        {
            RideState? current = RideOf(passengerId);
            bool changingSeat = current != null && current.DriverId == request.DriverId;
            RideRefusal? refusal = CheckDriver(passengerId, request.DriverId, view, current)
                ?? CheckSeat(passengerId, request)
                ?? (changingSeat ? null : CheckApproach(view));
            if (refusal != null) return RideDecision.Refuse(refusal.Value);

            var ride = new RideState(passengerId, request.DriverId, request.SeatIndex, RideChange.Boarded);
            _ridesByPassenger[passengerId] = ride;
            return new RideDecision(ride, null);
        }

        public RideEnd? Leave(ushort passengerId) => End(passengerId, RideChange.Left);

        /// <summary>
        /// Só tira quem está no ônibus de <paramref name="driverId"/>. O passageiro não sobe de novo nesse ônibus até o
        /// motorista trocar de ônibus ou sair.
        /// </summary>
        public RideEnd? Eject(ushort driverId, ushort passengerId)
        {
            RideState? ride = RideOf(passengerId);
            if (ride == null || ride.DriverId != driverId) return null;
            if (!_ejectedByDriver.TryGetValue(driverId, out HashSet<ushort>? ejected))
                _ejectedByDriver[driverId] = ejected = new HashSet<ushort>();
            ejected.Add(passengerId);
            return End(passengerId, RideChange.Ejected);
        }

        /// <summary>Troca de ônibus: os bancos antigos deixam de valer, e acabam as caronas como motorista e como passageiro.</summary>
        public IReadOnlyList<RideEnd> VehicleChanged(ushort playerId)
        {
            _layouts.Remove(playerId);
            _ejectedByDriver.Remove(playerId);
            return EndAllOf(playerId);
        }

        public IReadOnlyList<RideEnd> RemovePlayer(ushort playerId)
        {
            _layouts.Remove(playerId);
            _refusingRides.Remove(playerId);
            _ejectedByDriver.Remove(playerId);
            foreach (HashSet<ushort> ejected in _ejectedByDriver.Values) ejected.Remove(playerId);
            return EndAllOf(playerId);
        }

        RideRefusal? CheckDriver(ushort passengerId, ushort driverId, BoardingView view, RideState? current)
        {
            if (driverId == passengerId) return RideRefusal.OwnBus;
            if (!view.DriverPresent) return RideRefusal.DriverNotFound;
            if (current != null && current.DriverId != driverId) return RideRefusal.AlreadyRiding;
            if (current == null && !AcceptsRides(driverId)) return RideRefusal.NotAccepting;
            if (current == null && WasEjected(driverId, passengerId)) return RideRefusal.Ejected;
            if (_ridesByPassenger.ContainsKey(driverId)) return RideRefusal.DriverIsRiding;
            if (_ridesByPassenger.Values.Any(r => r.DriverId == passengerId)) return RideRefusal.HasPassengers;
            return null;
        }

        RideRefusal? CheckSeat(ushort passengerId, RideRequest request)
        {
            if (request.SeatIndex >= SeatCountOf(request.DriverId)) return RideRefusal.SeatInvalid;
            bool taken = _ridesByPassenger.Values.Any(r =>
                r.PassengerId != passengerId && r.DriverId == request.DriverId && r.SeatIndex == request.SeatIndex);
            return taken ? RideRefusal.SeatTaken : null;
        }

        bool WasEjected(ushort driverId, ushort passengerId) =>
            _ejectedByDriver.TryGetValue(driverId, out HashSet<ushort>? ejected) && ejected.Contains(passengerId);

        static RideRefusal? CheckApproach(BoardingView view)
        {
            if (view.PassengerWalker is not { IsActive: true } walker) return RideRefusal.NotWalking;
            if (view.DriverSnapshot is not { } snapshot || snapshot.DoorsOpenMask == 0) return RideRefusal.DoorsClosed;
            return IsWithinBoardingReach(walker.Position, snapshot.Sections.Select(s => s.Position)) ? null : RideRefusal.TooFar;
        }

        /// <summary>A regra de distância do pedido, para o cliente só oferecer a carona quando o servidor vai aceitar.</summary>
        public static bool IsWithinBoardingReach(Vector3 position, IEnumerable<Vector3> sectionPositions)
        {
            foreach (Vector3 section in sectionPositions)
            {
                Vector3 delta = position - section;
                bool closeOnPlane = delta.X * delta.X + delta.Z * delta.Z <= MaxBoardingDistance * MaxBoardingDistance;
                if (closeOnPlane && MathF.Abs(delta.Y) <= MaxBoardingHeight) return true;
            }
            return false;
        }

        IReadOnlyList<RideEnd> EndAllOf(ushort playerId)
        {
            List<RideEnd> ended = new();
            ended.AddRange(EndRides(r => r.DriverId == playerId, RideChange.DriverGone));
            RideEnd? own = End(playerId, RideChange.PassengerGone);
            if (own != null) ended.Add(own.Value);
            return ended;
        }

        IReadOnlyList<RideEnd> EndRides(Func<RideState, bool> match, RideChange change)
        {
            List<ushort> passengers = _ridesByPassenger.Values.Where(match).Select(r => r.PassengerId).ToList();
            return passengers.Select(id => End(id, change)!.Value).ToList();
        }

        RideEnd? End(ushort passengerId, RideChange change)
        {
            if (!_ridesByPassenger.Remove(passengerId, out RideState? ride)) return null;
            return new RideEnd(new RideState(passengerId, 0, 0, change), ride.DriverId);
        }
    }
}
