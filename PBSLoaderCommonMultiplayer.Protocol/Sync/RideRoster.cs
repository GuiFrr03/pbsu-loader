using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Messages;

namespace PBSLoaderCommonMultiplayer.Protocol.Sync
{
    /// <summary>
    /// As caronas como o cliente as vê, montadas só com o que o servidor ou o host anunciou (<see cref="RideState"/> e
    /// <see cref="RideOptions"/>). Quem decide é o <see cref="RideBook"/> do outro lado; aqui só se desenha e se escolhe banco.
    /// </summary>
    public sealed class RideRoster
    {
        readonly Dictionary<ushort, RideState> _byPassenger = new();
        readonly HashSet<ushort> _refusing = new();

        public IEnumerable<RideState> Rides => _byPassenger.Values;

        /// <summary>Muda a cada carona que começa, troca de banco ou acaba, para quem guarda algo calculado a partir delas.</summary>
        public int Version { get; private set; }

        /// <summary>Aplica a mudança e devolve o motorista que o passageiro tinha antes (0 se não estava de carona).</summary>
        public ushort Apply(RideState state)
        {
            ushort former = _byPassenger.TryGetValue(state.PassengerId, out RideState? previous) ? previous.DriverId : (ushort)0;
            if (state.IsRiding) _byPassenger[state.PassengerId] = state;
            else _byPassenger.Remove(state.PassengerId);
            Version++;
            return former;
        }

        public void Apply(RideOptions options)
        {
            if (options.AcceptsRides) _refusing.Remove(options.PlayerId);
            else _refusing.Add(options.PlayerId);
        }

        public bool AcceptsRides(ushort driverId) => !_refusing.Contains(driverId);

        public RideState? RideOf(ushort passengerId) => _byPassenger.TryGetValue(passengerId, out RideState? ride) ? ride : null;

        public bool IsRiding(ushort playerId) => _byPassenger.ContainsKey(playerId);

        public IReadOnlyList<RideState> PassengersOf(ushort driverId) =>
            _byPassenger.Values.Where(r => r.DriverId == driverId).OrderBy(r => r.SeatIndex).ToList();

        public bool HasPassengers(ushort driverId) => _byPassenger.Values.Any(r => r.DriverId == driverId);

        /// <summary>
        /// Banco livre mais perto de <paramref name="from"/>, ou -1. <paramref name="seats"/> são as posições dos bancos do
        /// motorista no mesmo referencial de <paramref name="from"/>; o banco do próprio <paramref name="passengerId"/> conta
        /// como livre, para trocar de lugar.
        /// </summary>
        public int NearestFreeSeat(ushort driverId, IReadOnlyList<Vector3> seats, Vector3 from, ushort passengerId)
        {
            var taken = new HashSet<int>(_byPassenger.Values
                .Where(r => r.DriverId == driverId && r.PassengerId != passengerId)
                .Select(r => (int)r.SeatIndex));
            int best = -1;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < seats.Count && i <= byte.MaxValue; i++)
            {
                if (taken.Contains(i)) continue;
                float distance = Vector3.DistanceSquared(seats[i], from);
                if (distance >= bestDistance) continue;
                best = i;
                bestDistance = distance;
            }
            return best;
        }

        /// <summary>
        /// Banco livre (que não é o atual do passageiro) mais perto da linha de visão, ou -1: o ponto do banco precisa
        /// estar à frente, a até <paramref name="maxDistance"/> do olho e a até <paramref name="radius"/> da linha.
        /// </summary>
        public int AimedFreeSeat(ushort driverId, IReadOnlyList<Vector3> seats, Vector3 eye, Vector3 direction, ushort passengerId,
            float maxDistance, float radius)
        {
            Vector3 forward = Vector3.Normalize(direction);
            int current = RideOf(passengerId) is { } ride && ride.DriverId == driverId ? ride.SeatIndex : -1;
            var taken = new HashSet<int>(_byPassenger.Values.Where(r => r.DriverId == driverId).Select(r => (int)r.SeatIndex));
            int best = -1;
            float bestOffset = radius;
            for (int i = 0; i < seats.Count && i <= byte.MaxValue; i++)
            {
                if (i == current || taken.Contains(i)) continue;
                Vector3 toSeat = seats[i] - eye;
                float along = Vector3.Dot(toSeat, forward);
                if (along <= 0f || along > maxDistance) continue;
                float offset = (toSeat - forward * along).Length();
                if (offset > bestOffset) continue;
                best = i;
                bestOffset = offset;
            }
            return best;
        }

        /// <summary>
        /// Jogador que saiu da sessão. O servidor também anuncia o fim das caronas dele; limpar aqui evita desenhar alguém
        /// sentado num ônibus que já sumiu até essa mensagem chegar.
        /// </summary>
        public void RemovePlayer(ushort playerId)
        {
            _byPassenger.Remove(playerId);
            foreach (ushort passenger in _byPassenger.Values.Where(r => r.DriverId == playerId).Select(r => r.PassengerId).ToList())
                _byPassenger.Remove(passenger);
            _refusing.Remove(playerId);
            Version++;
        }

        public void Clear()
        {
            _byPassenger.Clear();
            _refusing.Clear();
            Version++;
        }
    }
}
