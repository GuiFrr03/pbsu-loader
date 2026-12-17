using System;
using System.Collections.Generic;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;

namespace PBSLoaderCommonMultiplayer.Server.Session
{
    /// <summary>Carona no ônibus de outro jogador e colisores reais dos ônibus (ADR-MP10).</summary>
    internal sealed partial class GameSession
    {
        SessionFeatureFlags Features =>
            SessionFeatureFlags.VehicleLayouts | (_config.Rides ? SessionFeatureFlags.Rides : SessionFeatureFlags.None);

        void DispatchRide(PlayerSlot slot, MessageType type, ReadOnlySpan<byte> packet)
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
                    if (_config.Rides) AnnounceRideEnd(_rides.Leave(slot.PlayerId), actor: slot);
                    break;
                case MessageType.RideOptions:
                    HandleRideOptions(slot, RideOptions.Decode(packet));
                    break;
                case MessageType.RideEject:
                    RideEject eject = RideEject.Decode(packet);
                    if (_config.Rides) AnnounceRideEnd(_rides.Eject(slot.PlayerId, eject.PassengerId), actor: slot);
                    break;
            }
        }

        /// <summary>Recursos da sessão e tudo que já existe de carona, para quem acabou de entrar.</summary>
        void SendRidesTo(PlayerSlot slot)
        {
            Send(slot, new SessionFeatures(Features).Encode());
            foreach (VehicleLayout layout in _rides.Layouts) Send(slot, layout.Encode());
            if (!_config.Rides) return;
            foreach (RideOptions options in _rides.RefusingDrivers) Send(slot, options.Encode());
            foreach (RideState ride in _rides.Rides) Send(slot, ride.Encode());
        }

        void HandleVehicleLayout(PlayerSlot slot, VehicleLayout layout)
        {
            // A lista é do ônibus de antes de uma troca que o servidor já processou; o cliente manda a nova em seguida.
            if (!layout.FitsSections(slot.Vehicle!.SectionCount)) return;
            VehicleLayout stamped = layout with { PlayerId = slot.PlayerId };
            IReadOnlyList<RideEnd> ended = _rides.SetLayout(stamped);
            Broadcast(stamped.Encode(), except: slot);
            AnnounceRideEnds(ended, actor: slot);
        }

        void HandleRideRequest(PlayerSlot slot, RideRequest request)
        {
            if (!_config.Rides)
            {
                Refuse(slot, request, RideRefusal.Unavailable);
                return;
            }
            PlayerSlot? driver = Joined().FirstOrDefault(s => s.PlayerId == request.DriverId);
            var view = new BoardingView(driver != null, driver?.LastSnapshot, slot.LastWalker);
            RideDecision decision = _rides.Board(slot.PlayerId, request, view);
            if (decision.Granted is { } ride)
            {
                BroadcastAll(ride.Encode());
                Log("ride_boarded", slot, reason: $"driver {ride.DriverId} seat {ride.SeatIndex}");
            }
            else
            {
                Refuse(slot, request, decision.Refusal!.Value);
            }
        }

        void HandleRideOptions(PlayerSlot slot, RideOptions options)
        {
            if (!_config.Rides || _rides.AcceptsRides(slot.PlayerId) == options.AcceptsRides) return;
            _rides.SetAcceptsRides(slot.PlayerId, options.AcceptsRides);
            Broadcast((options with { PlayerId = slot.PlayerId }).Encode(), except: slot);
            Log("ride_options", slot, reason: options.AcceptsRides ? "accepts" : "refuses");
        }

        void Refuse(PlayerSlot slot, RideRequest request, RideRefusal reason)
        {
            Send(slot, new RideRefused(request.DriverId, request.SeatIndex, reason).Encode());
            Log("ride_refused", slot, reason: $"driver {request.DriverId} seat {request.SeatIndex}: {reason}");
        }

        void AnnounceRideEnds(IReadOnlyList<RideEnd> ended, PlayerSlot actor)
        {
            foreach (RideEnd ride in ended) AnnounceRideEnd(ride, actor);
        }

        /// <summary><paramref name="actor"/> é quem causou o fim: o passageiro que desceu, o motorista que tirou, quem trocou de ônibus ou saiu.</summary>
        void AnnounceRideEnd(RideEnd? ended, PlayerSlot actor)
        {
            if (ended is not { } end) return;
            BroadcastAll(end.Message.Encode());
            Log("ride_ended", actor, reason: $"{end.Message.Change}: passenger {end.Message.PassengerId} driver {end.FormerDriverId}");
        }

        void Send(PlayerSlot slot, byte[] packet) => _transport.Send(slot.PeerId, packet, Delivery.ReliableOrdered);

        void BroadcastAll(byte[] packet)
        {
            foreach (PlayerSlot slot in Joined()) Send(slot, packet);
        }
    }
}
