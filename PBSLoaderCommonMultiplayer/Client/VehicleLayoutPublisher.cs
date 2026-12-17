using System;
using System.Collections.Generic;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Manda o <see cref="VehicleLayout"/> do ônibus do jogador depois de cada anúncio dele, só se a sessão aceitar
    /// (<see cref="SessionFeatures.HasVehicleLayouts"/>): o servidor antigo trata o tipo como pacote inválido.
    /// </summary>
    internal sealed class VehicleLayoutPublisher
    {
        // O jogo monta bancos e colisores aos poucos depois do ônibus aparecer: relê por uns 20 s e só reenvia se mudou.
        const float FirstReadDelaySeconds = 1f;
        const float ReadIntervalSeconds = 2f;
        const int MaxReads = 10;
        const float ResendToleranceMetres = 0.05f;

        readonly ServerConnection _connection;
        int _generation = -1;
        int _reads;
        float _nextReadAt;

        internal VehicleLayoutPublisher(ServerConnection connection) => _connection = connection;

        internal bool Supported { get; set; }

        /// <summary>Última lista enviada, para o autoteste e a carona.</summary>
        internal VehicleLayout? Current { get; private set; }

        internal VehicleLayoutReader.Summary LastSummary { get; private set; }

        internal int Sent { get; private set; }

        /// <param name="announced">As seções da <paramref name="generation"/> já foram anunciadas com <see cref="ChangeVehicle"/>.</param>
        internal void Tick(float timeSeconds, int generation, bool announced, IReadOnlyList<Transform> sections)
        {
            if (generation != _generation)
            {
                _generation = generation;
                _reads = 0;
                Current = null;
                _nextReadAt = timeSeconds + FirstReadDelaySeconds;
            }
            if (!Supported || !announced || _reads >= MaxReads || timeSeconds < _nextReadAt) return;
            _reads++;
            _nextReadAt = timeSeconds + ReadIntervalSeconds;

            VehicleLayout? layout = VehicleLayoutReader.Read(sections, out VehicleLayoutReader.Summary summary);
            if (layout == null) return;
            LastSummary = summary;
            if (Current != null && layout.IsCloseTo(Current, ResendToleranceMetres)) return;
            Current = layout;
            Sent++;
            _connection.Send(layout.Encode(), reliable: true);
            MelonLogger.Msg($"[Multiplayer] bancos e colisores anunciados: {layout.Seats.Count} banco(s), {layout.Colliders.Count} caixa(s) "
                + $"({summary.BoxColliders} BoxCollider, {summary.MeshColliders} MeshCollider, {summary.Skipped} ignorado(s))");
        }
    }
}
