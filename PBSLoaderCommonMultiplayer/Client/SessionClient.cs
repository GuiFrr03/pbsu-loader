using System;
using System.Collections.Generic;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Wire;
using PBSLoaderCommonUtils;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// A partida depois da entrada: aplica os pacotes do servidor no <see cref="RemoteRoster"/>, anuncia o ônibus com o
    /// número real de seções e manda os snapshots dele na cadência do servidor.
    /// </summary>
    internal sealed class SessionClient : IDisposable
    {
        readonly ServerConnection _connection;
        VehicleChoice _vehicle;
        readonly SnapshotPacer _pacer;
        readonly LocalVehicleCapture _capture;
        readonly TrafficLightSync _trafficLights;
        readonly TrafficPuppetManager _traffic;
        readonly RemoteWalkerManager _walkers;
        readonly LocalVisualProvider? _p2pVisuals;
        readonly SignTransfer? _p2pSigns;
        // Só na sala P2P: no servidor dedicado as imagens não circulam e os outros só enxergam o letreiro pelo nome da linha.
        readonly LocalCustomSign? _customSign;
        readonly VehicleLayoutPublisher _layoutPublisher;
        readonly SpawnProtectionState _localProtection = new();
        readonly Func<long> _clockMs;
        readonly Dictionary<ushort, (string VehicleId, string Skin)> _knownVehicles = new();
        double _serverClockOffsetSeconds;
        bool _hasServerClock;
        int _announcedGeneration = -1;
        VehicleChoice? _announcedVehicle;
        int _protectedGeneration = -1;
        System.Numerics.Vector3? _lastLocalMapPos;
        float _lastLocalPosTime;
        string _announcedSign = "";
        float _nextSignCheck;
        bool _awaitingSceneReload;
        int _switchingFromGeneration = -1;
        float _switchRequestedAt;

        internal SessionClient(ServerConnection connection, Welcome welcome, VehicleChoice vehicle, Func<long> clockMs, ContentSession? content, string contentRoot)
        {
            _connection = connection;
            _clockMs = clockMs;
            _vehicle = vehicle;
            if (!Roster.Start(welcome)) throw new InvalidOperationException("server welcome has an invalid snapshot rate");
            _pacer = new SnapshotPacer(Roster.SnapshotRateHz);
            _capture = new LocalVehicleCapture(Anchor);
            _trafficLights = new TrafficLightSync(Anchor, CurrentTrafficClockSeconds);
            _traffic = new TrafficPuppetManager(Anchor);
            _walkers = new RemoteWalkerManager(connection, Roster, Anchor);
            _layoutPublisher = new VehicleLayoutPublisher(connection);
            var rides = new RideRoster();
            Puppets = new PuppetDirector(Roster, rides, Anchor, content, contentRoot);
            Seats = new SeatLocator(Roster, Puppets, _layoutPublisher, () => _capture.SectionTransforms);
            Rides = new RideController(connection, Roster, rides, Puppets, Anchor, Seats, () => Features);
            if (content == null)
            {
                _p2pVisuals = new LocalVisualProvider(connection, Roster, Puppets, vehicle, contentRoot);
                _p2pSigns = new SignTransfer(connection, Puppets.Signs);
                _customSign = new LocalCustomSign();
            }
            foreach (RemotePlayer p in Roster.Players)
                _knownVehicles[p.Id] = (p.Vehicle.VehicleId, p.Vehicle.Skin);
            Roster.PlayerAdded += OnPlayerAdded;
            Roster.PlayerRemoved += OnPlayerRemoved;
            Roster.PlayerSignChanged += OnPlayerSignChanged;
            Roster.PlayerVehicleChanged += OnPlayerVehicleChanged;
            SpawnProtectionHooks.LocalRepositionRequested += OnLocalReposition;
            Sdk.QuadroTardio += OnLateFrame;
            connection.SessionPacket = Receive;
        }

        internal event Action<ChatMessage>? ChatReceived;

        internal event Action<string, FeedEventKind>? FeedEvent;

        internal void SendChat(string text)
        {
            string? clean = Protocol.Validation.TextRules.NormalizeChatMessage(text);
            if (clean == null) return;
            _connection.Send(new ChatSend(clean).Encode(), reliable: true);
        }

        internal bool IsPrivateRoom => _p2pVisuals != null;

        internal VehicleChoice LocalVehicle => _vehicle;

        internal bool IsLocalWalking => _walkers.IsLocalWalking;

        internal RemoteWalkerManager Walkers => _walkers;

        internal bool IsPlayerWalking(ushort playerId) => _walkers.IsWalking(playerId);

        internal string? LocalVisualStatus => _p2pVisuals?.LocalStatusText;

        internal RemoteRoster Roster { get; } = new();

        /// <summary>O que o servidor ou o host aceita além do protocolo base; nada até chegar o <see cref="SessionFeatures"/>.</summary>
        internal SessionFeatures Features { get; private set; } = new(SessionFeatureFlags.None);

        internal VehicleLayoutPublisher LayoutPublisher => _layoutPublisher;

        internal IReadOnlyList<UnityEngine.Transform> LocalSections => _capture.SectionTransforms;

        internal MapAnchor Anchor { get; } = new();

        internal PuppetDirector Puppets { get; }

        internal RideController Rides { get; }

        internal SeatLocator Seats { get; }

        /// <summary>Seções anunciadas ao servidor no último <see cref="ChangeVehicle"/>, ou 0 antes dele.</summary>
        internal int AnnouncedSections { get; private set; }

        internal long SnapshotsSent { get; private set; }

        internal LocalVehicleState? LastSent { get; private set; }

        /// <summary>Verdadeiro durante a janela de proteção anti-colisão do ônibus local (spawn, câmera livre ou teleporte).</summary>
        internal bool IsLocalProtected => _localProtection.IsInGracePeriod(UnityEngine.Time.unscaledTime);

        internal void TriggerLocalProtection(string reason)
        {
            float now = UnityEngine.Time.unscaledTime;
            bool already = _localProtection.IsInGracePeriod(now);
            _localProtection.Trigger(now, SpawnProtection.LocalGraceSeconds);
            Puppets.DisableAllColliders(now, SpawnProtection.LocalGraceSeconds);
            _traffic.DisableAllColliders(now, SpawnProtection.LocalGraceSeconds);
            if (!already) MelonLogger.Msg($"[Multiplayer] proteção anti-colisão ativada ({reason}, {SpawnProtection.LocalGraceSeconds:0} s)");
        }

        /// <summary>
        /// Prepara a sessão para trocar de ônibus/pintura sem desconectar: anuncia a troca ao servidor e limpa objetos
        /// de cena e assets ociosos antes do recarregamento do mapa.
        /// </summary>
        internal void PrepareForVehicleSwitch(VehicleChoice newVehicle)
        {
            _vehicle = newVehicle;
            _announcedGeneration = -1;
            _announcedVehicle = null;
            _protectedGeneration = -1;
            _lastLocalMapPos = null;
            AnnouncedSections = 0;
            _announcedSign = "";
            LastSent = null;
            _connection.Send(new ChangeVehicle(newVehicle).Encode(), reliable: true);
            _p2pVisuals?.OnVehicleSwitched(newVehicle);
            Rides.ResetScene();
            Puppets.ResetScene();
            _traffic.ResetScene();
            _walkers.ResetScene();
            _trafficLights.Reset();
            _capture.Reset();
            Anchor.Release();
            _awaitingSceneReload = true;
            _switchingFromGeneration = PBSLoaderCommonUtils.Veiculos.Veiculo.Geracao;
            _switchRequestedAt = UnityEngine.Time.unscaledTime;
            _localProtection.Trigger(UnityEngine.Time.unscaledTime, SpawnProtection.LocalGraceSeconds);
            MelonLogger.Msg($"[Multiplayer] trocando veículo na sessão para {newVehicle.VehicleId} ({newVehicle.Skin})");
        }

        void OnLocalReposition(string source)
        {
            if (Sdk.Fase != Fase.Dirigindo) return;
            TriggerLocalProtection(source);
        }

        void OnPlayerAdded(RemotePlayer p)
        {
            _knownVehicles[p.Id] = (p.Vehicle.VehicleId, p.Vehicle.Skin);
            MelonLogger.Msg($"[Multiplayer] {p.Name} ({p.Id}) entrou com {p.Vehicle.VehicleId}");
            FeedEvent?.Invoke($"{p.Name} entrou com {ShortVehicleName(p.Vehicle.VehicleId)}", FeedEventKind.Join);
        }

        void OnPlayerRemoved(RemotePlayer p)
        {
            _knownVehicles.Remove(p.Id);
            _p2pSigns?.OnRemotePlayerRemoved(p.Id);
            MelonLogger.Msg($"[Multiplayer] {p.Name} ({p.Id}) saiu");
            FeedEvent?.Invoke($"{p.Name} saiu da sessão", FeedEventKind.Leave);
        }

        void OnPlayerSignChanged(RemotePlayer p) => _p2pSigns?.OnRemoteSignChanged(p.Id, p.Sign);

        void OnPlayerVehicleChanged(RemotePlayer p)
        {
            (string VehicleId, string Skin) next = (p.Vehicle.VehicleId, p.Vehicle.Skin);
            bool changed = !_knownVehicles.TryGetValue(p.Id, out (string VehicleId, string Skin) prev)
                || !string.Equals(prev.VehicleId, next.VehicleId, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(prev.Skin, next.Skin, StringComparison.OrdinalIgnoreCase);
            _knownVehicles[p.Id] = next;
            if (!changed) return;
            FeedEvent?.Invoke($"{p.Name} trocou para {ShortVehicleName(p.Vehicle.VehicleId)}", FeedEventKind.Vehicle);
        }

        static string ShortVehicleName(string vehicleId)
        {
            string clean = vehicleId.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)
                ? vehicleId.Substring(0, vehicleId.Length - 4)
                : vehicleId;
            return clean.Length > 34 ? clean.Substring(0, 33) + "…" : clean;
        }

        void Receive(ReadOnlySpan<byte> packet)
        {
            long nowMs = _clockMs();
            MessageType? type = MessageCodec.PeekType(packet);
            if (type == MessageType.ChatMessage)
            {
                try
                {
                    ChatMessage chat = ChatMessage.Decode(packet);
                    ChatReceived?.Invoke(chat);
                    if (chat.Kind == ChatKind.System)
                        FeedEvent?.Invoke(chat.Text, FeedEventKind.System);
                }
                catch (MalformedPacketException)
                {
                }
                return;
            }
            if (type == MessageType.ServerClock)
            {
                try
                {
                    UpdateServerClock(ServerClock.Decode(packet).ServerTimeMs, nowMs);
                }
                catch (MalformedPacketException)
                {
                }
                return;
            }
            if (type == MessageType.TrafficBatch)
            {
                try
                {
                    TrafficBatch batch = TrafficBatch.Decode(packet);
                    UpdateServerClock(batch.ServerTimeMs, nowMs);
                    if (!_awaitingSceneReload && Sdk.Fase == Fase.Dirigindo)
                        _traffic.ApplyBatch(batch, UnityEngine.Time.unscaledTime);
                }
                catch (MalformedPacketException)
                {
                }
                return;
            }
            if (type == MessageType.WalkerState)
            {
                try { _walkers.Apply(PlayerWalkerState.Decode(packet), UnityEngine.Time.unscaledTime); } catch (MalformedPacketException) { }
                return;
            }
            if (type == MessageType.VisualOffer && _p2pVisuals != null)
            {
                try { _p2pVisuals.HandleOffer(VisualOffer.Decode(packet)); } catch (MalformedPacketException) { }
                return;
            }
            if (type == MessageType.SessionFeatures)
            {
                try
                {
                    Features = SessionFeatures.Decode(packet);
                    _layoutPublisher.Supported = Features.HasVehicleLayouts;
                }
                catch (MalformedPacketException)
                {
                }
                return;
            }
            if (type == MessageType.VehicleLayout)
            {
                try { Puppets.ApplyLayout(VehicleLayout.Decode(packet)); } catch (MalformedPacketException) { }
                return;
            }
            if (ReceiveRide(type, packet)) return;
            if (type == MessageType.MapRandomSeed)
            {
                try { MapRandomSync.Apply(MapRandomSeed.Decode(packet).Seed); } catch (MalformedPacketException) { }
                return;
            }
            if (type == MessageType.SignOffer && _p2pSigns != null)
            {
                try { _p2pSigns.HandleOffer(SignOffer.Decode(packet)); } catch (MalformedPacketException) { }
                return;
            }
            if (type == MessageType.VisualRequest && _p2pVisuals != null)
            {
                try { DeliverVisualRequest(VisualRequest.Decode(packet)); } catch (MalformedPacketException) { }
                return;
            }
            if (type == MessageType.VisualChunk && _p2pVisuals != null)
            {
                try { DeliverVisualChunk(VisualChunk.Decode(packet)); } catch (MalformedPacketException) { }
                return;
            }
            Roster.Apply(packet, nowMs);
        }

        bool ReceiveRide(MessageType? type, ReadOnlySpan<byte> packet)
        {
            try
            {
                switch (type)
                {
                    case MessageType.RideState:
                        Rides.Handle(RideState.Decode(packet));
                        return true;
                    case MessageType.RideRefused:
                        Rides.Handle(RideRefused.Decode(packet));
                        return true;
                    case MessageType.RideOptions:
                        Rides.Handle(RideOptions.Decode(packet));
                        return true;
                    default:
                        return false;
                }
            }
            catch (MalformedPacketException)
            {
                return true;
            }
        }

        void OnLateFrame() => Rides.LateTick(UnityEngine.Time.unscaledDeltaTime);

        // Visual do ônibus e pacote do letreiro dividem as mensagens de transferência; cada um ignora hash que não é seu.
        void DeliverVisualRequest(VisualRequest request)
        {
            _p2pVisuals?.HandleRequest(request);
            _p2pSigns?.HandleRequest(request);
        }

        void DeliverVisualChunk(VisualChunk chunk)
        {
            _p2pVisuals?.HandleChunk(chunk);
            _p2pSigns?.HandleChunk(chunk);
        }

        void UpdateServerClock(uint serverTimeMs, long localNowMs)
        {
            double sampleOffset = (serverTimeMs / 1000.0) - (localNowMs / 1000.0);
            _serverClockOffsetSeconds = !_hasServerClock
                ? sampleOffset
                : _serverClockOffsetSeconds + (sampleOffset - _serverClockOffsetSeconds) * 0.25;
            _hasServerClock = true;
        }

        double CurrentTrafficClockSeconds() =>
            _hasServerClock
                ? (_clockMs() / 1000.0) + _serverClockOffsetSeconds
                : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;

        /// <summary>Um quadro: a âncora existe desde a troca de cena e os fantoches andam; com o ônibus na pista, anuncia e manda snapshot.</summary>
        internal void Tick(long nowMs)
        {
            float time = UnityEngine.Time.unscaledTime;
            if (_awaitingSceneReload)
            {
                // Aguarda CarregaMapaAgora() sair da cena antiga (ou concluir a troca de geração do veículo) antes de
                // recriar âncora, fantoches e tráfego — evita instanciar tudo na cena que está sendo destruída.
                bool leftOldScene = Sdk.Fase != Fase.Dirigindo
                    || PBSLoaderCommonUtils.Veiculos.Veiculo.Geracao != _switchingFromGeneration
                    || (time - _switchRequestedAt) > 15f;
                if (!leftOldScene) return;
                _awaitingSceneReload = false;
            }
            Anchor.Ensure();
            bool localProtected = _localProtection.IsInGracePeriod(time);
            int sections = 0;
            if (Sdk.Fase == Fase.Dirigindo)
            {
                sections = _capture.Sections(nowMs);
                if (sections > 0)
                {
                    if (_capture.Generation != _protectedGeneration)
                    {
                        _protectedGeneration = _capture.Generation;
                        _lastLocalMapPos = _capture.CurrentMapPosition();
                        _lastLocalPosTime = time;
                        TriggerLocalProtection("spawn");
                        localProtected = true;
                    }
                    else if (_capture.CurrentMapPosition() is { } currentPos)
                    {
                        if (_lastLocalMapPos is { } prevPos && SpawnProtection.IsTeleportJump(prevPos, currentPos, time - _lastLocalPosTime))
                        {
                            TriggerLocalProtection("teleporte");
                            localProtected = true;
                        }
                        _lastLocalMapPos = currentPos;
                        _lastLocalPosTime = time;
                    }
                }
            }

            _walkers.Tick(time, UnityEngine.Time.unscaledDeltaTime);
            Puppets.Tick(nowMs, localProtected, _walkers);
            Rides.Tick(time);
            _p2pSigns?.Tick();
            if (Sdk.Fase != Fase.Dirigindo)
            {
                _p2pVisuals?.Tick(0, false, time);
                return;
            }
            // Aguarda GerenciaModMapa1.CarregaTile concluir o tile antes de tocar semáforos ou suprimir o tráfego nativo,
            // evitando interferir na ocultação de triggers/waypoints e no carregamento de prefabs AI do mapa.
            if (!PBSLoaderCommonUtils.Mapas.Mapa.CarregandoTiles)
            {
                _trafficLights.Tick(time);
                _traffic.Tick(time, UnityEngine.Time.unscaledDeltaTime, localProtected);
            }
            SyncSign(time);
            if (sections > 0 && _capture.Generation != _announcedGeneration) Announce(sections);
            // Captura e anúncio do visual P2P rodam só depois de Announce(sections) para nunca preceder ChangeVehicle na rede.
            _p2pVisuals?.Tick(_capture.Generation, sections > 0 && _capture.Generation == _announcedGeneration, time);
            _layoutPublisher.Tick(time, _capture.Generation, sections > 0 && _capture.Generation == _announcedGeneration, _capture.SectionTransforms);
            if (sections == 0) return;
            if (!_pacer.IsDue(nowMs)) return;
            LocalVehicleState? state = _capture.Read(nowMs);
            if (state == null || state.Sections.Count != AnnouncedSections) return;
            _connection.Send(_pacer.Build(state, nowMs).Encode(), reliable: false);
            LastSent = state;
            SnapshotsSent++;
        }

        void SyncSign(float timeSeconds)
        {
            if (timeSeconds < _nextSignCheck) return;
            _nextSignCheck = timeSeconds + 1f;
            _customSign?.Refresh();
            (string Name, byte[] Package)? custom = _customSign?.Current;
            string current = custom?.Name ?? LocalSignReader.Read();
            if (string.Equals(current, _announcedSign, StringComparison.Ordinal)) return;
            _announcedSign = current;
            _connection.Send(new SetSign(current).Encode(), reliable: true);
            _p2pSigns?.OnLocalSignChanged(current, custom?.Package);
            if (current.Length > 0) MelonLogger.Msg($"[Multiplayer] letreiro anunciado: \"{current}\"");
        }

        // O servidor descarta snapshot com número de seções diferente do anunciado; a entrada vai com 1 porque as seções só
        // são conhecidas depois da carga do ônibus.
        void Announce(int sections)
        {
            VehicleChoice choice = _vehicle with { SectionCount = (byte)sections };
            _announcedGeneration = _capture.Generation;
            // Telas internas do jogo (ex.: Opções) podem incrementar Veiculo.Geracao mantendo o mesmo ônibus e seções.
            if (_announcedVehicle == choice) return;
            _announcedVehicle = choice;
            AnnouncedSections = sections;
            _connection.Send(new ChangeVehicle(choice).Encode(), reliable: true);
            MelonLogger.Msg($"[Multiplayer] ônibus anunciado com {sections} seção(ões)");
        }

        public void Dispose()
        {
            SpawnProtectionHooks.LocalRepositionRequested -= OnLocalReposition;
            Sdk.QuadroTardio -= OnLateFrame;
            _connection.SessionPacket = null;
            Rides.Dispose();
            _p2pVisuals?.Dispose();
            _p2pSigns?.Dispose();
            _customSign?.Dispose();
            MapRandomSync.Clear();
            Puppets.Dispose();
            Roster.PlayerAdded -= OnPlayerAdded;
            Roster.PlayerRemoved -= OnPlayerRemoved;
            Roster.PlayerSignChanged -= OnPlayerSignChanged;
            Roster.PlayerVehicleChanged -= OnPlayerVehicleChanged;
            Roster.Clear();
            _walkers.Dispose();
            _traffic.Dispose();
            _trafficLights.Reset();
            Anchor.Release();
        }
    }
}
