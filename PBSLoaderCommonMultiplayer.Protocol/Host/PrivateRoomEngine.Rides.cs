using System;
using System.Collections.Generic;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;

namespace PBSLoaderCommonMultiplayer.Protocol.Host
{
    /// <summary>Carona no ônibus de outro jogador e colisores reais dos ônibus na sala P2P (ADR-MP10).</summary>
    public sealed partial class PrivateRoomEngine
    {
        const SessionFeatureFlags RoomFeatures = SessionFeatureFlags.Rides | SessionFeatureFlags.VehicleLayouts;

        /// <summary>Mesmo ritmo do balde de controle do servidor dedicado.</summary>
        const double RideTokenCapacity = 20.0;
        const double RideTokensPerSecond = 10.0;

        void DispatchRide(Slot slot, MessageType type, ReadOnlySpan<byte> packet)
        {
            switch (type)
            {
                case MessageType.VehicleLayout:
                    HandleVehicleLayout(slot, VehicleLayout.Decode(packet));
                    break;
                case MessageType.RideRequest:
                    HandleRideRequest(slot, RideRequest.Decode(packet));
                    break;
                case MessageType.RideLeave:
                    RideLeave.Decode(packet);
                    AnnounceRideEnd(_rides.Leave(slot.PlayerId));
                    break;
                case MessageType.RideOptions:
                    HandleRideOptions(slot, RideOptions.Decode(packet));
                    break;
                case MessageType.RideEject:
                    AnnounceRideEnd(_rides.Eject(slot.PlayerId, RideEject.Decode(packet).PassengerId));
                    break;
            }
        }

        void SendRidesTo(Slot slot)
        {
            _transport.Send(slot.PeerId, new SessionFeatures(RoomFeatures).Encode(), reliable: true);
            foreach (VehicleLayout layout in _rides.Layouts) _transport.Send(slot.PeerId, layout.Encode(), reliable: true);
            foreach (RideOptions options in _rides.RefusingDrivers) _transport.Send(slot.PeerId, options.Encode(), reliable: true);
            foreach (RideState ride in _rides.Rides) _transport.Send(slot.PeerId, ride.Encode(), reliable: true);
        }

        void HandleVehicleLayout(Slot slot, VehicleLayout layout)
        {
            if (!layout.FitsSections(slot.Vehicle.SectionCount)) return;
            VehicleLayout stamped = layout with { PlayerId = slot.PlayerId };
            IReadOnlyList<RideEnd> ended = _rides.SetLayout(stamped);
            BroadcastExcept(slot.PeerId, stamped.Encode(), reliable: true);
            AnnounceRideEnds(ended);
        }

        void HandleRideRequest(Slot slot, RideRequest request)
        {
            Slot? driver = _slots.Values.FirstOrDefault(s => s.Joined && s.PlayerId == request.DriverId);
            var view = new BoardingView(driver != null, driver?.LatestSnapshot, slot.LatestWalker);
            RideDecision decision = _rides.Board(slot.PlayerId, request, view);
            byte[] answer = decision.Granted is { } ride
                ? ride.Encode()
                : new RideRefused(request.DriverId, request.SeatIndex, decision.Refusal!.Value).Encode();
            if (decision.Granted != null) BroadcastAll(answer, reliable: true);
            else _transport.Send(slot.PeerId, answer, reliable: true);
        }

        void HandleRideOptions(Slot slot, RideOptions options)
        {
            if (_rides.AcceptsRides(slot.PlayerId) == options.AcceptsRides) return;
            _rides.SetAcceptsRides(slot.PlayerId, options.AcceptsRides);
            BroadcastExcept(slot.PeerId, (options with { PlayerId = slot.PlayerId }).Encode(), reliable: true);
        }

        void AnnounceRideEnds(IReadOnlyList<RideEnd> ended)
        {
            foreach (RideEnd ride in ended) AnnounceRideEnd(ride);
        }

        void AnnounceRideEnd(RideEnd? ended)
        {
            if (ended != null) BroadcastAll(ended.Value.Message.Encode(), reliable: true);
        }
    }
}
