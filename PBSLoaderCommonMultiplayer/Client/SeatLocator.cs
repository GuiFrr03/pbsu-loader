using System.Collections.Generic;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Pose no mundo dos bancos de um motorista: no fantoche dele, ou no ônibus local quando o motorista é o jogador.
    /// </summary>
    internal sealed class SeatLocator
    {
        readonly RemoteRoster _roster;
        readonly PuppetDirector _puppets;
        readonly VehicleLayoutPublisher _localLayout;
        readonly System.Func<IReadOnlyList<Transform>> _localSections;
        readonly List<Vector3> _positions = new();

        internal SeatLocator(RemoteRoster roster, PuppetDirector puppets, VehicleLayoutPublisher localLayout,
            System.Func<IReadOnlyList<Transform>> localSections)
        {
            _roster = roster;
            _puppets = puppets;
            _localLayout = localLayout;
            _localSections = localSections;
        }

        internal bool TryGetSeat(ushort driverId, int seat, out Vector3 position, out Quaternion rotation)
        {
            position = default;
            rotation = Quaternion.identity;
            if (!TryGetBus(driverId, out VehicleLayout? layout, out IReadOnlyList<Transform>? sections)) return false;
            if (seat < 0 || seat >= layout!.Seats.Count) return false;
            SeatPlace place = layout.Seats[seat];
            if (place.Section >= sections!.Count) return false;
            Transform section = sections[place.Section];
            if (section == null || section.WasCollected) return false;
            position = section.position + section.rotation * LocalVehicleCapture.ToUnity(place.Local);
            rotation = section.rotation * Quaternion.Euler(0f, place.YawDegrees, 0f);
            return true;
        }

        /// <summary>Posição no mundo de cada banco, na ordem da lista; vazia sem lista com bancos.</summary>
        internal IReadOnlyList<Vector3> SeatPositions(ushort driverId)
        {
            _positions.Clear();
            if (!TryGetBus(driverId, out VehicleLayout? layout, out _)) return _positions;
            for (int i = 0; i < layout!.Seats.Count; i++)
                _positions.Add(TryGetSeat(driverId, i, out Vector3 position, out _) ? position : new Vector3(float.MaxValue, 0f, 0f));
            return _positions;
        }

        internal bool HasSeats(ushort driverId) => TryGetBus(driverId, out _, out _);

        bool TryGetBus(ushort driverId, out VehicleLayout? layout, out IReadOnlyList<Transform>? sections)
        {
            layout = null;
            sections = null;
            if (driverId != 0 && driverId == _roster.OwnId)
            {
                layout = _localLayout.Current;
                sections = _localSections();
            }
            else if (_roster.TryGet(driverId, out RemotePlayer player) && _puppets.TryGet(driverId, out RemotePuppet puppet))
            {
                layout = _puppets.LayoutOf(player);
                sections = puppet.SectionTransforms;
            }
            return layout is { Seats.Count: > 0 } && sections is { Count: > 0 };
        }
    }
}
