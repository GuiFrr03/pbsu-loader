using System;
using System.Collections.Generic;
using PBSLoaderCommonMultiplayer.Protocol.Messages;

namespace PBSLoaderCommonMultiplayer.Protocol.Sync
{
    /// <summary>O que o cliente lê do próprio ônibus a cada envio; as posições já em coordenadas de mapa.</summary>
    public sealed record LocalVehicleState(
        IReadOnlyList<SectionPose> Sections,
        LightFlags Lights,
        byte DoorsOpenMask,
        VehicleExtras Extras,
        byte Passengers,
        sbyte Steering);

    /// <summary>Decide quando mandar o snapshot do ônibus local e numera os snapshots.</summary>
    public sealed class SnapshotPacer
    {
        readonly long _intervalMs;
        long _nextMs = long.MinValue;
        uint _sequence;

        public SnapshotPacer(byte rateHz)
        {
            if (rateHz == 0) throw new ArgumentOutOfRangeException(nameof(rateHz));
            _intervalMs = 1000 / rateHz;
        }

        public bool IsDue(long nowMs) => nowMs >= _nextMs;

        /// <summary>
        /// Monta o snapshot e, se ele estava na hora, marca o próximo envio. Quadro atrasado não acumula envios: o próximo fica
        /// a um intervalo de agora, salvo quando o atraso é menor que um intervalo, que mantém a cadência. Envio antes da hora
        /// não mexe na cadência.
        /// </summary>
        public VehicleSnapshot Build(LocalVehicleState state, long nowMs)
        {
            if (_nextMs == long.MinValue || nowMs - _nextMs >= _intervalMs) _nextMs = nowMs + _intervalMs;
            else if (nowMs >= _nextMs) _nextMs += _intervalMs;
            _sequence = unchecked(_sequence + 1);
            return new VehicleSnapshot(_sequence, unchecked((uint)nowMs), state.Lights, state.DoorsOpenMask, state.Extras, state.Passengers,
                state.Steering, state.Sections);
        }
    }
}
