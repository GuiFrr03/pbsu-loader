using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonUtils;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Um fantoche por jogador do <see cref="RemoteRoster"/>, criados na cena do mapa. A cada quadro aplica a
    /// <see cref="LodPolicy"/> (exibição com histerese, pré-busca por distância e teto de LOD0), e toda criação de objeto do
    /// Unity passa pela mesma fila com <see cref="BudgetMs"/> por quadro.
    /// </summary>
    internal sealed class PuppetDirector : IDisposable
    {
        internal const double BudgetMs = 4.0;
        const double SlowStepMs = 8.0;

        readonly RemoteRoster _roster;
        readonly MapAnchor _anchor;
        readonly VisualLibrary _library;
        readonly VisualSkinLibrary _skins;
        readonly VisualSignLibrary _signs;
        readonly PuppetAudioLibrary _audio;

        internal PuppetAudioLibrary Audio => _audio;

        internal VisualSignLibrary Signs => _signs;
        readonly FrameBudgetQueue _work;
        readonly bool _p2pNoLod;
        readonly Dictionary<ushort, RemotePuppet> _puppets = new();
        readonly Dictionary<ushort, (VehicleChoice Vehicle, VehicleLayout Layout)> _layouts = new();
        readonly Dictionary<ushort, (VehicleLayout Layout, int RideVersion, IReadOnlyList<SeatPlace> Free)> _freeSeats = new();
        readonly RideRoster _rides;
        readonly List<RemotePuppet> _ordered = new();
        readonly List<LodPlayerInput> _inputs = new();
        readonly PuppetNameplates _nameplates = new();
        readonly Stopwatch _frame = new();
        readonly List<(ushort Id, float? Distance, bool Visible)> _shadowInputs = new();
        readonly PuppetLoadReport _load = new();
        readonly SlowWorkReport _slow = new();
        double _lastTickMs;
        bool _skippedWork;

        internal PuppetDirector(RemoteRoster roster, RideRoster rides, MapAnchor anchor, ContentSession? content, string cacheRoot)
        {
            _roster = roster;
            _rides = rides;
            _anchor = anchor;
            _p2pNoLod = content == null;
            _work = new FrameBudgetQueue(Stopwatch.GetTimestamp, Stopwatch.Frequency, (_, e) =>
                MelonLogger.Warning($"[Multiplayer] fantoche: {e.GetType().Name}: {e.Message}"));
            _work.SlowStepMs = SlowStepMs;
            _work.SlowStep += OnSlowStep;
            _library = new VisualLibrary(content, cacheRoot, _work);
            _skins = new VisualSkinLibrary(content, cacheRoot, _work);
            _signs = new VisualSignLibrary(content, _work);
            _audio = new PuppetAudioLibrary(content);
            roster.PlayerRemoved += Remove;
            roster.PlayerVehicleChanged += OnVehicleChanged;
            roster.PlayerSignChanged += OnSignChanged;
            _nameplates.WarmUp();
        }

        internal VisualLibrary Visuals => _library;

        internal bool P2pNoLodMode => _p2pNoLod;

        internal IReadOnlyCollection<RemotePuppet> Puppets => _puppets.Values;

        internal LodSettings LodSettings { get; set; } = LodSettings.Default;

        internal long CacheQuotaBytes
        {
            get => _library.QuotaBytes;
            set => _library.QuotaBytes = value;
        }

        /// <summary>Só o autoteste: segura o holograma na tela mesmo com o pacote pronto.</summary>
        internal bool HoldPlaceholders { get; set; }

        /// <summary>Animação do holograma; desligada, o nível fica parado.</summary>
        internal bool Animate { get; set; } = true;

        /// <summary>Volume geral (0..1) dos sons 3D dos outros jogadores.</summary>
        internal float AudioVolume
        {
            get => _audio.VolumeScale;
            set => _audio.VolumeScale = value;
        }

        /// <summary>Maior tempo gasto pelo multiplayer num quadro com fantoches, em ms.</summary>
        internal double WorstFrameMs { get; private set; }

        internal string WorstFrameDetail { get; private set; } = "";

        internal double WorstQueueRunMs => _work.WorstRunMs;

        internal bool TryGet(ushort id, out RemotePuppet puppet) => _puppets.TryGetValue(id, out puppet!);

        /// <summary>
        /// Bancos e colisores reais do ônibus do jogador. Vale só para o veículo com que chegou: depois de uma troca, o
        /// fantoche volta à caixa das malhas até o novo chegar.
        /// </summary>
        internal VehicleLayout? LayoutOf(RemotePlayer player) =>
            _layouts.TryGetValue(player.Id, out (VehicleChoice Vehicle, VehicleLayout Layout) entry) && entry.Vehicle == player.Vehicle
                ? entry.Layout
                : null;

        /// <summary>Bancos da lista do motorista sem jogador de carona; a mesma lista até a lista ou as caronas mudarem.</summary>
        IReadOnlyList<SeatPlace>? FreeSeatsOf(RemotePlayer player)
        {
            if (LayoutOf(player) is not { Seats.Count: > 0 } layout) return null;
            if (_freeSeats.TryGetValue(player.Id, out var cached) && ReferenceEquals(cached.Layout, layout) && cached.RideVersion == _rides.Version)
                return cached.Free;
            var taken = new HashSet<int>(_rides.PassengersOf(player.Id).Select(r => (int)r.SeatIndex));
            List<SeatPlace> free = layout.Seats.Where((_, index) => !taken.Contains(index)).ToList();
            _freeSeats[player.Id] = (layout, _rides.Version, free);
            return free;
        }

        internal void ApplyLayout(VehicleLayout layout)
        {
            if (!_roster.TryGet(layout.PlayerId, out RemotePlayer player)) return;
            _layouts[player.Id] = (player.Vehicle, layout);
            if (_puppets.TryGetValue(player.Id, out RemotePuppet? puppet)) puppet.ApplyLayout(layout);
        }

        internal void DisableAllColliders(float timeSeconds, float graceSeconds)
        {
            foreach (RemotePuppet puppet in _puppets.Values)
                puppet.DisableColliders(timeSeconds, graceSeconds);
        }

        /// <summary>
        /// Destrói os fantoches da cena atual (antes de recarregar o mapa na troca de veículo) e descarrega assets
        /// visuais, skins, letreiros e áudios de veículos que ninguém mais está usando.
        /// </summary>
        internal void ResetScene()
        {
            foreach (RemotePuppet puppet in _puppets.Values) puppet.Dispose();
            _puppets.Clear();
            PuppetMapMarker.ResetCache();
            PruneUnusedAssets();
        }

        internal void PruneUnusedAssets()
        {
            var activeVehicles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (RemotePlayer player in _roster.Players)
                activeVehicles.Add(player.Vehicle.VehicleId);
            _library.PruneUnused(activeVehicles);
            _skins.PruneUnused();
            _signs.PruneUnused();
            _audio.PruneUnused(activeVehicles);
        }

        internal void Tick(long nowMs, bool localProtected = false, RemoteWalkerManager? walkers = null)
        {
            _frame.Restart();
            _slow.AddFrame(Time.unscaledTime, Time.unscaledDeltaTime * 1000.0, _lastTickMs);
            _library.Tick(nowMs);
            _skins.Tick(nowMs);
            _signs.Tick();
            _audio.Tick();
            double tLib = _frame.Elapsed.TotalMilliseconds;
            double tApply = tLib;
            if (Sdk.Fase == Fase.Dirigindo && _anchor.SceneName.Length > 0)
            {
                foreach (RemotePlayer player in _roster.Players) Ensure(player);
                float time = Time.unscaledTime, delta = Time.unscaledDeltaTime;
                _ordered.Clear();
                _inputs.Clear();
                foreach (RemotePuppet puppet in _puppets.Values)
                {
                    double poseStart = _frame.Elapsed.TotalMilliseconds;
                    puppet.UpdatePose(nowMs, time);
                    NoteIfSlow("pose e som do fantoche", poseStart);
                    _ordered.Add(puppet);
                    _inputs.Add(new LodPlayerInput(
                        puppet.Player.Id,
                        puppet.DistanceToCamera,
                        puppet.ActiveDisplay,
                        puppet.HasReady(0),
                        puppet.HasReady(1),
                        puppet.HasReady(2)));
                }
                IReadOnlyList<LodDecision> decisions = _p2pNoLod ? P2pDecisions() : LodPolicy.Evaluate(_inputs, LodSettings);
                _shadowInputs.Clear();
                for (int i = 0; i < decisions.Count; i++)
                    _shadowInputs.Add((_ordered[i].Player.Id, _ordered[i].DistanceToCamera, decisions[i].DesiredDisplay != DisplayLod.Hidden));
                HashSet<int> shadowed = PuppetShadowPolicy.ShadowedIndices(_shadowInputs, LodSettings.MaxLod0);
                for (int i = 0; i < decisions.Count; i++)
                {
                    RemotePuppet puppet = _ordered[i];
                    LodDecision decision = decisions[i];
                    if (!_p2pNoLod)
                    {
                        for (int lod = 0; lod <= 2; lod++)
                        {
                            if (decision.WantsLod(lod)) _library.Request(puppet.Entry(lod), nowMs);
                        }
                    }
                    if (decision.DesiredDisplay != DisplayLod.Hidden)
                    {
                        if (!_p2pNoLod) _skins.Request(puppet.Skin, nowMs);
                        _signs.Request(puppet.Sign);
                    }
                    puppet.PassengerSeats = FreeSeatsOf(puppet.Player);
                    double lodStart = _frame.Elapsed.TotalMilliseconds;
                    puppet.ApplyLod(decision, time, delta, Animate, HoldPlaceholders, localProtected, shadowed.Contains(i));
                    NoteIfSlow("troca de LOD", lodStart);
                }
                tApply = _frame.Elapsed.TotalMilliseconds;
            }
            _nameplates.Update(_puppets.Values, walkers);
            double remaining = BudgetMs - _frame.Elapsed.TotalMilliseconds;
            if (remaining > 0 || _skippedWork)
            {
                _skippedWork = false;
                _work.Run(Math.Max(0, remaining));
            }
            else if (_work.Count > 0)
            {
                _skippedWork = true;
            }
            double total = _frame.Elapsed.TotalMilliseconds;
            if (_puppets.Count > 0 && total > WorstFrameMs)
            {
                WorstFrameMs = total;
                WorstFrameDetail = $"lib={tLib:0.0} apply={tApply - tLib:0.0} fila={total - tApply:0.0}";
            }
            ReportLoad(total);
            _lastTickMs = total;
            if (_slow.TakeReport(Time.unscaledTime) is { } slowLine) MelonLogger.Msg("[Multiplayer] [Desempenho] " + slowLine);
        }

        void OnSlowStep(string label, double ms) => _slow.AddStep(Time.unscaledTime, label, ms);

        void NoteIfSlow(string label, double startMs)
        {
            double ms = _frame.Elapsed.TotalMilliseconds - startMs;
            if (ms > SlowStepMs) _slow.AddStep(Time.unscaledTime, label, ms);
        }

        // Em sala privada P2P não há LOD1/LOD2: cada ônibus remoto aparece direto em detalhe total (LOD0).
        List<LodDecision> P2pDecisions()
        {
            var decisions = new List<LodDecision>(_ordered.Count);
            foreach (RemotePuppet puppet in _ordered)
            {
                DisplayLod desired = puppet.DistanceToCamera is float d && float.IsFinite(d) && d <= 500f
                    ? DisplayLod.Lod0
                    : DisplayLod.Hidden;
                DisplayLod effective = desired == DisplayLod.Hidden
                    ? DisplayLod.Hidden
                    : (puppet.HasReady(0) ? DisplayLod.Lod0 : DisplayLod.Placeholder);
                decisions.Add(new LodDecision(puppet.Player.Id, desired, effective, false, false, false));
            }
            return decisions;
        }

        void ReportLoad(double scriptMs)
        {
            if (_puppets.Count == 0) return;
            float now = Time.unscaledTime;
            _load.AddFrame(now, Time.unscaledDeltaTime, scriptMs);
            if (!_load.IsDue(now)) return;
            string? line = _load.TakeReport(now, _puppets.Values.Select(p => p.Load));
            if (line != null) MelonLogger.Msg("[Multiplayer] [Desempenho] " + line);
        }

        void Ensure(RemotePlayer player)
        {
            if (_puppets.TryGetValue(player.Id, out RemotePuppet? puppet))
            {
                if (!puppet.Lost) return;
                puppet.Dispose();
            }
            double createStart = _frame.Elapsed.TotalMilliseconds;
            string vehicleId = player.Vehicle.VehicleId;
            VisualEntry[] entries = _p2pNoLod
                ? new[] { _library.ForP2p(player.Id, vehicleId), _library.For(vehicleId, 1), _library.For(vehicleId, 2) }
                : new[] { _library.For(vehicleId, 0), _library.For(vehicleId, 1), _library.For(vehicleId, 2) };
            SkinEntry skin = _skins.For(vehicleId, player.Vehicle.Skin);
            SignEntry sign = _signs.For(player.Sign);
            var created = new RemotePuppet(player, entries, skin, sign, _audio, _anchor, _work);
            _puppets[player.Id] = created;
            if (LayoutOf(player) is { } layout) created.ApplyLayout(layout);
            NoteIfSlow("criar fantoche", createStart);
        }

        void OnSignChanged(RemotePlayer player)
        {
            if (!_puppets.TryGetValue(player.Id, out RemotePuppet? puppet)) return;
            SignEntry sign = _signs.For(player.Sign);
            puppet.SetSign(sign);
            if (puppet.DesiredDisplay != DisplayLod.Hidden) _signs.Request(sign);
        }

        void OnVehicleChanged(RemotePlayer player)
        {
            if (!_puppets.Remove(player.Id, out RemotePuppet? puppet)) return;
            VehicleChoice previous = puppet.Vehicle;
            puppet.Dispose();
            // Em P2P, se só o SectionCount atualizou no mesmo ônibus e pintura, preserva os assets já recebidos.
            if (_p2pNoLod
                && (!string.Equals(previous.VehicleId, player.Vehicle.VehicleId, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(previous.Skin, player.Vehicle.Skin, StringComparison.OrdinalIgnoreCase)))
            {
                _library.ReleaseP2pKey(VisualLibrary.P2pKey(player.Id, previous.VehicleId));
            }
        }

        void Remove(RemotePlayer player)
        {
            _layouts.Remove(player.Id);
            _freeSeats.Remove(player.Id);
            if (!_puppets.Remove(player.Id, out RemotePuppet? puppet)) return;
            VehicleChoice previous = puppet.Vehicle;
            puppet.Dispose();
            if (_p2pNoLod) _library.ReleaseP2pKey(VisualLibrary.P2pKey(player.Id, previous.VehicleId));
        }

        public void Dispose()
        {
            _roster.PlayerRemoved -= Remove;
            _roster.PlayerVehicleChanged -= OnVehicleChanged;
            _roster.PlayerSignChanged -= OnSignChanged;
            _work.SlowStep -= OnSlowStep;
            foreach (RemotePuppet puppet in _puppets.Values) puppet.Dispose();
            _puppets.Clear();
            _nameplates.Dispose();
            PuppetMapMarker.ResetCache();
            _audio.Dispose();
            _signs.Dispose();
            _skins.Dispose();
            _library.Dispose();
        }
    }
}
