using System;
using System.Collections.Generic;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonUtils;
using PBSLoaderCommonUtils.Mapas;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Quem está de carona aparece sentado no banco dele, para o motorista (no ônibus local) e para os outros (no fantoche em
    /// LOD0). O próprio jogador de carona não ganha boneco: a câmera dele está no banco.
    /// </summary>
    internal sealed class RideAvatars : IDisposable
    {
        const int SpawnsPerFrame = 1;

        readonly RideRoster _rides;
        readonly RemoteRoster _roster;
        readonly PuppetDirector _puppets;
        readonly SeatLocator _seats;
        readonly Dictionary<ushort, PedestrianFigure> _figures = new();
        readonly List<ushort> _gone = new();

        internal RideAvatars(RideRoster rides, RemoteRoster roster, PuppetDirector puppets, SeatLocator seats)
        {
            _rides = rides;
            _roster = roster;
            _puppets = puppets;
            _seats = seats;
        }

        internal int Visible => _figures.Values.Count(f => f.Alive && f.Root.activeSelf);

        internal bool TryGetFigure(ushort passengerId, out GameObject? root)
        {
            root = _figures.TryGetValue(passengerId, out PedestrianFigure? figure) && figure.Alive ? figure.Root : null;
            return root != null;
        }

        /// <summary>No LateUpdate, depois que os fantoches e o ônibus local andaram neste quadro.</summary>
        internal void LateTick()
        {
            if (Sdk.Fase != Fase.Dirigindo || Mapa.CarregandoTiles)
            {
                Clear();
                return;
            }
            RemoveFinishedRides();
            int spawns = 0;
            foreach (RideState ride in _rides.Rides)
            {
                if (ride.PassengerId == _roster.OwnId) continue;
                Vector3 position = default;
                Quaternion rotation = default;
                bool seen = DriverInDetail(ride.DriverId) && _seats.TryGetSeat(ride.DriverId, ride.SeatIndex, out position, out rotation);
                _figures.TryGetValue(ride.PassengerId, out PedestrianFigure? figure);
                if (!seen)
                {
                    if (figure is { Alive: true }) figure.Root.SetActive(false);
                    continue;
                }
                if (figure is not { Alive: true })
                {
                    if (spawns++ >= SpawnsPerFrame) continue;
                    figure = PedestrianFigure.Spawn($"MP_Carona_{ride.PassengerId}", ride.PassengerId);
                    _figures[ride.PassengerId] = figure;
                }
                figure.Root.SetActive(true);
                figure.Root.transform.SetPositionAndRotation(position, rotation);
                figure.Animate(0f, seated: true);
            }
        }

        bool DriverInDetail(ushort driverId) =>
            driverId == _roster.OwnId || (_puppets.TryGet(driverId, out RemotePuppet puppet) && puppet.ActiveDisplay == DisplayLod.Lod0);

        void RemoveFinishedRides()
        {
            _gone.Clear();
            foreach (ushort passenger in _figures.Keys)
                if (!_rides.IsRiding(passenger) || passenger == _roster.OwnId) _gone.Add(passenger);
            foreach (ushort passenger in _gone)
            {
                _figures[passenger].Destroy();
                _figures.Remove(passenger);
            }
        }

        internal void Clear()
        {
            foreach (PedestrianFigure figure in _figures.Values) figure.Destroy();
            _figures.Clear();
        }

        public void Dispose() => Clear();
    }
}
