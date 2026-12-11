using System;
using System.Collections.Generic;
using System.Diagnostics;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonUtils;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Um fantoche por jogador do <see cref="RemoteRoster"/>, criados na cena do mapa. Toda criação de objeto do Unity passa
    /// pela mesma fila, com <see cref="BudgetMs"/> por quadro.
    /// </summary>
    internal sealed class PuppetDirector : IDisposable
    {
        internal const double BudgetMs = 4.0;

        readonly RemoteRoster _roster;
        readonly MapAnchor _anchor;
        readonly VisualLibrary _library;
        readonly FrameBudgetQueue _work;
        readonly Dictionary<ushort, RemotePuppet> _puppets = new();
        readonly Stopwatch _frame = new();

        internal PuppetDirector(RemoteRoster roster, MapAnchor anchor, ContentSession content)
        {
            _roster = roster;
            _anchor = anchor;
            _work = new FrameBudgetQueue(Stopwatch.GetTimestamp, Stopwatch.Frequency, (_, e) =>
                MelonLogger.Warning($"[Multiplayer] fantoche: {e.GetType().Name}: {e.Message}"));
            _library = new VisualLibrary(content, content.ContentRoot, _work);
            roster.PlayerRemoved += Remove;
            roster.PlayerVehicleChanged += Remove;
        }

        internal IReadOnlyCollection<RemotePuppet> Puppets => _puppets.Values;

        /// <summary>Só o autoteste: segura o holograma na tela mesmo com o pacote pronto.</summary>
        internal bool HoldPlaceholders { get; set; }

        /// <summary>Animação do holograma; desligada, o nível fica parado.</summary>
        internal bool Animate { get; set; } = true;

        /// <summary>Maior tempo gasto pelo multiplayer num quadro com fantoches, em ms.</summary>
        internal double WorstFrameMs { get; private set; }

        internal double WorstQueueRunMs => _work.WorstRunMs;

        internal bool TryGet(ushort id, out RemotePuppet puppet) => _puppets.TryGetValue(id, out puppet!);

        internal void Tick(long nowMs)
        {
            _frame.Restart();
            _library.Tick(nowMs);
            if (Sdk.Fase == Fase.Dirigindo && _anchor.SceneName.Length > 0)
            {
                foreach (RemotePlayer player in _roster.Players) Ensure(player);
                float time = Time.unscaledTime, delta = Time.unscaledDeltaTime;
                foreach (RemotePuppet puppet in _puppets.Values) puppet.Update(nowMs, time, delta, Animate, HoldPlaceholders);
            }
            _work.Run(BudgetMs);
            if (_puppets.Count > 0) WorstFrameMs = Math.Max(WorstFrameMs, _frame.Elapsed.TotalMilliseconds);
        }

        void Ensure(RemotePlayer player)
        {
            if (_puppets.TryGetValue(player.Id, out RemotePuppet? puppet))
            {
                if (!puppet.Lost) return;
                puppet.Dispose();
            }
            _puppets[player.Id] = new RemotePuppet(player, _library.For(player.Vehicle.VehicleId), _anchor, _work);
        }

        void Remove(RemotePlayer player)
        {
            if (!_puppets.Remove(player.Id, out RemotePuppet? puppet)) return;
            puppet.Dispose();
        }

        public void Dispose()
        {
            _roster.PlayerRemoved -= Remove;
            _roster.PlayerVehicleChanged -= Remove;
            foreach (RemotePuppet puppet in _puppets.Values) puppet.Dispose();
            _puppets.Clear();
            _library.Dispose();
        }
    }
}
