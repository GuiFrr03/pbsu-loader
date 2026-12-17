using System;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Autoteste da sincronia e do LOD progressivo (<c>--pbsloadercommonmultiplayer-teste-sincronia=host:porta</c>): faz a
    /// entrada do <see cref="EntrySelfTest"/>, põe um <see cref="GhostClient"/> no servidor, confere snapshots nos dois
    /// sentidos, percorre holograma → LOD2 (250 m) → LOD1 (100 m) → LOD0 com passageiros (15 m) → oculto (460 m) → 15 m, e
    /// testa um deslocamento forçado da origem flutuante. Grava <c>teste_sincronia.txt</c>.
    /// </summary>
    internal sealed class SyncSelfTest : EntrySelfTest
    {
        const float SameSpotMetres = 2f;
        const float StillMetresPerSecond = 0.5f;
        const double MaxFrameMs = 33;
        const byte TestPassengers = 12;
        const int MenuSubstep = 21;
        const float RideGhostOffsetMetres = 5f;
        const float RideFarOffsetMetres = 200f;
        const float SeatToleranceMetres = 0.3f;
        const string TestSign = "mp-teste-letreiro";
        static readonly System.Numerics.Vector3 WalkerOffset = new(0f, 0f, 6f);
        static readonly Vector3 ForcedShift = new(-300f, 0f, -300f);

        GhostClient? _ghost;
        GameObject? _observer;
        System.Numerics.Vector3 _mapBeforeShift;
        Vector3 _anchorBeforeShift;
        Vector3 _worldBeforeShift;
        Vector3 _ownBusBeforeRide;
        int _wantedSeat = -1;

        internal SyncSelfTest(MultiplayerFlow flow, string address) : base(flow, address, "teste_sincronia.txt", "mp_sinc_")
        {
        }

        SessionClient? Game => Flow.Join.Game;

        protected override void RunStep(int step)
        {
            _ghost?.Tick(JoinFlow.NowMs, Game?.LastSent);
            if (step < DrivingDoneStep)
            {
                base.RunStep(step);
                return;
            }
            int substep = step - DrivingDoneStep;
            if (substep > 0 && substep < MenuSubstep && Game?.LastSent == null)
            {
                Check(false, "partida aberta durante o teste: " + (Flow.Join.LastMessage ?? "sem motivo"));
                Finish();
                return;
            }
            switch (substep)
            {
                case 0: WaitFor(() => Game is { AnnouncedSections: > 0, SnapshotsSent: > 10 }, 30, "ônibus anunciado e snapshots saindo", StartGhost, null); break;
                case 1: WaitFor(() => _ghost!.Joined, 15, "fantasma entrou no servidor", Next, null); break;
                case 2: WaitFor(() => BothSidesSeeEachOther() && HostIsStill(), 20, "snapshots circulam nos dois sentidos", CheckGhostPosition, "mp_sinc_fantasma"); break;
                case 3:
                    Observe();
                    WaitFor(() => GhostPuppet() is { Stage: PuppetStage.Placeholder } p && p.Visual.State != VisualState.Idle
                        && p.Visual.State != VisualState.Queued && p.Visual.State != VisualState.Fetching && StepSeconds > 2,
                        40, "holograma do fantasma na tela", ReleaseToLod2, "mp_sinc_holograma");
                    break;
                case 4:
                    Observe();
                    WaitFor(() => GhostPuppet() is { DistanceToCamera: > 180f } && LodShownOrUnavailable(DisplayLod.Lod2) && StepSeconds > 1.5,
                        45, "fantasma em LOD2 a 250 m", CheckLod2AndApproachLod1, "mp_sinc_lod2");
                    break;
                case 5:
                    Observe();
                    WaitFor(() => GhostPuppet() is { DistanceToCamera: > 55f and < 150f } && LodShownOrUnavailable(DisplayLod.Lod1) && StepSeconds > 1.5,
                        60, "fantasma sobe para LOD1 a 100 m", CheckLod1AndApproachLod0, null);
                    break;
                case 6:
                    Observe();
                    WaitFor(() => GhostPuppet() is { DistanceToCamera: < 40f } && LodShownOrUnavailable(DisplayLod.Lod0) && StepSeconds > 1.5,
                        90, "fantasma sobe para LOD0 a 15 m", CheckLod0AndSendSign, "mp_sinc_fantoche");
                    break;
                case 7:
                    Observe();
                    WaitFor(() => GhostPuppet() is { HasAppliedSign: true, UsesVehicleColliders: true } && StepSeconds > 1, 20,
                        "letreiro recebido e colisores do veículo no fantasma", CheckSignAndMoveFar, "mp_sinc_letreiro");
                    break;
                case 8:
                    WaitFor(() => GhostPuppet() is { ActiveDisplay: DisplayLod.Hidden } && StepSeconds > 1, 20, "fantasma oculto além de 440 m", ReturnNear, null);
                    break;
                case 9:
                    WaitFor(() => GhostNearHost() && StepSeconds > 1, 20, "fantasma volta a 15 m antes do deslocamento", StartGhostWalking, null);
                    break;
                case 10:
                    ObserveWalker();
                    WaitFor(() => GhostWalkerRoot() != null && StepSeconds > 2, 20, "fantasma a pé aparece", CheckWalkerBody, "mp_sinc_pedestre");
                    break;
                case 11:
                    WaitFor(() => Game!.IsLocalWalking && GhostPuppet() is { DoorsOpen: true } && StepSeconds > 1.5, 20,
                        "a pé perto do fantasma com a porta aberta", RequestRide, null);
                    break;
                case 12: WaitFor(() => Game!.Rides.View.Active && StepSeconds > 1, 10, "carona aceita: sentado no ônibus do fantasma", CheckSeated, "mp_sinc_carona"); break;
                case 13: WaitFor(() => Game!.Rides.LocalRide?.SeatIndex == _wantedSeat && StepSeconds > 1, 10, "trocou de banco", CheckSeatChangedAndGoFar, "mp_sinc_troca_banco"); break;
                case 14: WaitFor(() => CameraToSeatError() < SeatToleranceMetres && OwnBusDistance() > 150f && StepSeconds > 3, 15, "câmera vai junto com o ônibus do fantasma", CheckRideFollows, null); break;
                case 15: WaitFor(() => !Game!.Rides.View.Active && Game.Rides.LocalRide == null, 10, "desceu da carona", CheckLeft, null); break;
                case 16:
                    WaitFor(() => GhostWalkerRoot() != null && PBSLoaderCommonUtils.Veiculos.Veiculo.Portas.AlgumaAberta && StepSeconds > 1.5, 20,
                        "fantasma a pé perto do ônibus local com a porta aberta", GhostRequestsRide, null);
                    break;
                case 17:
                    ObserveSeatedGhost();
                    WaitFor(() => Game!.Rides.Avatars.Visible == 1 && StepSeconds > 1, 10, "fantasma sentado no ônibus local", CheckDriverSide, "mp_sinc_passageiro"); break;
                case 18: WaitFor(() => Game!.Rides.Avatars.Visible == 0 && _ghost!.Rides.RideOf(GhostSeenHere()!.Id) == null, 10, "motorista tirou o passageiro", GhostRetries, null); break;
                case 19: WaitFor(() => _ghost!.LastRefusal != null, 10, "resposta ao novo pedido do passageiro tirado", FinishRides, null); break;
                case 20: WaitFor(() => StepSeconds > 2, 10, "jogo seguiu depois do deslocamento", CheckShift, null); break;
                case MenuSubstep: WaitForMenu(); break;
            }
        }

        protected override void LeaveDriving() => Next();

        void StartGhost()
        {
            ContentSession session = Flow.Session!;
            VehicleChoice hostVehicle = GameRedirect.Selection!.Vehicle;
            CatalogVehicle? catalogVehicle = session.Catalog?.Vehicles.FirstOrDefault(v => v.Id == hostVehicle.VehicleId);
            string ghostSkin = catalogVehicle?.Skins.FirstOrDefault(s => !string.Equals(s, hostVehicle.Skin, StringComparison.OrdinalIgnoreCase))
                ?? hostVehicle.Skin;
            VehicleChoice vehicle = hostVehicle with { Skin = ghostSkin, SectionCount = (byte)Game!.AnnouncedSections };
            Note($"seções anunciadas: {Game.AnnouncedSections}; snapshots enviados: {Game.SnapshotsSent}; skin do fantasma: {ghostSkin}");
            _ghost = new GhostClient(session.EndPoint, session.CatalogDigest.ToArray(), session.ServerPublicKey.ToArray(), vehicle, JoinFlow.NowMs);
            Game.Puppets.HoldPlaceholders = true;
            Next();
        }

        RemotePuppet? GhostPuppet() => GhostSeenHere() is { } ghost && Game!.Puppets.TryGet(ghost.Id, out RemotePuppet puppet) ? puppet : null;

        bool LodShownOrUnavailable(DisplayLod wanted)
        {
            if (GhostPuppet() is not { } p) return false;
            if (p.ActiveDisplay == wanted) return true;
            VisualState state = p.Entry((int)wanted).State;
            return state is VisualState.Unavailable or VisualState.Failed;
        }

        bool GhostNearHost()
        {
            Transform? ghost = GhostPuppet()?.Root;
            if (ghost == null) return false;
            Vector3 apart = ghost.position - PBSLoaderCommonUtils.Veiculos.Veiculo.Raiz.position;
            return (apart - new Vector3(GhostClient.DefaultOffsetMetres, 0, 0)).magnitude < SameSpotMetres;
        }

        // A câmera do jogo pode estar na cabine: uma câmera por cima de todas, na diagonal de trás do fantasma, para a captura.
        void Observe()
        {
            if (GhostPuppet() is not { DistanceToCamera: not null } puppet) return;
            if (puppet.Root is not { } target) return;
            if (_observer == null)
            {
                _observer = new GameObject("PBSLoaderCommonMultiplayer.TesteCamera");
                Camera camera = _observer.AddComponent<Camera>();
                camera.depth = 100;
                camera.nearClipPlane = 0.3f;
                camera.farClipPlane = 2000f;
            }
            Vector3 focus = target.position + Vector3.up * 1.5f;
            _observer.transform.position = focus + target.rotation * new Vector3(-9f, 5f, -14f);
            _observer.transform.LookAt(focus);
        }

        void ObserveSeatedGhost()
        {
            if (GhostSeenHere() is not { } ghost || !Game!.Rides.Avatars.TryGetFigure(ghost.Id, out GameObject? figure)) return;
            if (_observer == null)
            {
                _observer = new GameObject("PBSLoaderCommonMultiplayer.TesteCamera");
                Camera camera = _observer.AddComponent<Camera>();
                camera.depth = 100;
                camera.nearClipPlane = 0.05f;
            }
            Vector3 focus = figure!.transform.position + Vector3.up * 0.5f;
            _observer.transform.position = focus + figure.transform.rotation * new Vector3(0.4f, 0.4f, 1.3f);
            _observer.transform.LookAt(focus);
        }

        void ObserveWalker()
        {
            if (GhostWalkerRoot() is not { } walker) return;
            if (_observer == null)
            {
                _observer = new GameObject("PBSLoaderCommonMultiplayer.TesteCamera");
                Camera camera = _observer.AddComponent<Camera>();
                camera.depth = 100;
                camera.nearClipPlane = 0.1f;
            }
            Vector3 focus = walker.transform.position + Vector3.up * 1f;
            _observer.transform.position = focus + walker.transform.rotation * new Vector3(1.5f, 0.6f, 3f);
            _observer.transform.LookAt(focus);
        }

        void ReleaseToLod2()
        {
            RemotePuppet puppet = GhostPuppet()!;
            Note($"LOD2 do fantasma: {puppet.Visual.State}, caixas {string.Join(" | ", puppet.Visual.Bounds?.Select(b => $"{b.Min} a {b.Max}") ?? new[] { "padrão" })}");
            _ghost!.OffsetMetres = 250f;
            Game!.Puppets.HoldPlaceholders = false;
            Next();
        }

        void CheckLod2AndApproachLod1()
        {
            RemotePuppet puppet = GhostPuppet()!;
            Check(puppet.ActiveDisplay == DisplayLod.Lod2, $"fantasma exibido em LOD2 (atual: {puppet.ActiveDisplay})");
            _ghost!.OffsetMetres = 100f;
            Next();
        }

        void CheckLod1AndApproachLod0()
        {
            RemotePuppet puppet = GhostPuppet()!;
            Check(puppet.ActiveDisplay == DisplayLod.Lod1, $"fantasma exibido em LOD1 (atual: {puppet.ActiveDisplay})");
            _ghost!.OffsetMetres = GhostClient.DefaultOffsetMetres;
            _ghost.Passengers = TestPassengers;
            Next();
        }

        void CheckLod0AndSendSign()
        {
            RemotePuppet puppet = GhostPuppet()!;
            Check(puppet.ActiveDisplay == DisplayLod.Lod0, $"fantasma exibido em LOD0 (atual: {puppet.ActiveDisplay})");
            Check(puppet.VisiblePassengers == TestPassengers, $"passageiros genéricos no LOD0 ({puppet.VisiblePassengers}/{TestPassengers})");
            if (puppet.Skin is { State: not SkinState.Unavailable })
                Check(puppet.HasAppliedSkin, $"pintura do fantasma aplicada ({puppet.Skin.SkinName}, estado {puppet.Skin.State})");
            int trafficEngines = Game!.Puppets.Audio.TrafficEngineCount;
            Note("áudio dos ônibus do tráfego: " + PuppetAudioLibrary.DescribeTrafficBusAudio());
            if (Il2Cpp.MEPAI_BusesSlots.instance == null) Note("mapa sem ônibus de tráfego: motor procedural para ônibus sem arquivo local");
            else Check(trafficEngines > 0, $"sons de motor dos ônibus do tráfego disponíveis ({trafficEngines})");
            double worst = Game.Puppets.WorstFrameMs;
            Check(worst < MaxFrameMs, $"pior quadro do multiplayer com troca de LOD: {worst:0.0} ms ({Game.Puppets.WorstFrameDetail}; fila máx: {Game.Puppets.WorstQueueRunMs:0.0} ms)");
            Check(MapRandomSync.ActiveSeed != null && MapRandomSync.StepsSeeded > 0,
                $"sorteios do mapa com a semente do servidor ({MapRandomSync.StepsSeeded} passos de carga de tile)");
            SendTestSign();
            SendLocalLayout();
            Next();
        }

        // O fantasma usa o mesmo ônibus do host: anuncia os bancos e colisores lidos do ônibus local.
        void SendLocalLayout()
        {
            VehicleLayoutPublisher publisher = Game!.LayoutPublisher;
            Check(Game.Features.HasVehicleLayouts && Game.Features.HasRides, "servidor anuncia carona e colisores do veículo");
            VehicleLayoutReader.Summary summary = publisher.LastSummary;
            Note($"ônibus local: {summary.Seats} banco(s), {summary.BoxColliders} BoxCollider, {summary.MeshColliders} MeshCollider, {summary.Skipped} colisor(es) ignorado(s)");
            Check(publisher.Current is { Colliders.Count: > 0 }, $"colisores do ônibus local lidos e enviados ({publisher.Current?.Colliders.Count ?? 0} caixa(s), {publisher.Sent} envio(s))");
            Note("fontes dos bancos: " + VehicleLayoutReader.DescribeSeatSources(Game.LocalSections));
            Check(publisher.Current is { Seats.Count: > 0 }, $"bancos do ônibus local lidos ({publisher.Current?.Seats.Count ?? 0})");
            Check(publisher.Sent <= 2, $"lista reenviada só quando muda ({publisher.Sent} envio(s))");
            if (publisher.Current is { } layout)
            {
                foreach (ColliderBox box in layout.Colliders.Take(4))
                    Note($"caixa da seção {box.Section}: centro {box.Center}, tamanho {box.Size}");
                foreach (SeatPlace seat in layout.Seats.Take(3))
                    Note($"banco da seção {seat.Section}: {seat.Local}, virado para {seat.YawDegrees:0}°");
                _ghost!.AnnounceLayout(layout);
            }
        }

        // Faz o papel do SignTransfer da sala P2P: o letreiro não existe na pasta do mapa e chega só como imagens.
        void SendTestSign()
        {
            Check(!Game!.Puppets.Signs.HasLocalSign(TestSign), $"letreiro \"{TestSign}\" ausente na pasta do mapa");
            var texture = new Texture2D(64, 16, TextureFormat.RGBA32, false);
            var pixels = new Color32[64 * 16];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(255, 160, 0, 255);
            texture.SetPixels32(pixels);
            texture.Apply();
            byte[] png = ImageConversion.EncodeToPNG(texture).ToArray();
            UnityEngine.Object.Destroy(texture);

            var files = SignPackage.Unpack(SignPackage.Pack(new System.Collections.Generic.Dictionary<string, byte[]> { ["1.png"] = png }));
            Check(files != null, "pacote do letreiro abre do outro lado");
            _ghost!.AnnounceSign(TestSign);
            if (files != null) Game.Puppets.Signs.Provide(TestSign, files);
        }

        void CheckSignAndMoveFar()
        {
            RemotePuppet puppet = GhostPuppet()!;
            Check(puppet.Sign?.Sign == TestSign && puppet.Sign.State == SignState.Ready, $"letreiro do fantasma montado com imagens recebidas ({puppet.Sign?.Sign}, {puppet.Sign?.State})");
            int expected = Game!.LayoutPublisher.Current?.Colliders.Count ?? -1;
            Check(puppet.UsesVehicleColliders && puppet.ColliderCount == expected, $"fantasma com os colisores do veículo ({puppet.ColliderCount}/{expected})");
            DropObserver();
            _ghost!.OffsetMetres = 460f;
            Next();
        }

        void ReturnNear()
        {
            RemotePuppet puppet = GhostPuppet()!;
            Check(puppet.ActiveDisplay == DisplayLod.Hidden && puppet.VisiblePassengers == 0,
                $"fantasma oculto longe (nível {puppet.ActiveDisplay}, passageiros {puppet.VisiblePassengers})");
            _ghost!.OffsetMetres = GhostClient.DefaultOffsetMetres;
            Next();
        }

        void DropObserver()
        {
            if (_observer != null && !_observer.WasCollected) UnityEngine.Object.Destroy(_observer);
            _observer = null;
        }

        RemotePlayer? GhostSeenHere() => Game?.Roster.Players.FirstOrDefault(p => p.Name == GhostClient.PlayerName);

        RemotePlayer? HostSeenByGhost() => _ghost?.Roster.Players.FirstOrDefault(p => p.Id == Game?.Roster.OwnId);

        bool BothSidesSeeEachOther() =>
            GhostSeenHere() is { } ghost && ghost.Motion.Count > 0
            && HostSeenByGhost() is { } host && host.Vehicle.SectionCount == Game!.AnnouncedSections && _ghost!.Roster.SnapshotsApplied >= 20;

        // O fantasma é desenhado com atraso; comparar com o último envio só vale com o ônibus parado.
        bool HostIsStill() => Game?.LastSent is { } sent && sent.Sections.All(p => p.Velocity.Length() < StillMetresPerSecond);

        void CheckGhostPosition()
        {
            InterpolatedState? ghost = GhostSeenHere()!.Motion.Sample(JoinFlow.NowMs);
            LocalVehicleState? host = Game!.LastSent;
            Note($"fantasma visto aqui: {ghost?.Sections[0].Position}; ônibus local: {host?.Sections[0].Position}; " +
                 $"recebidos pelo fantasma: {_ghost!.Roster.SnapshotsApplied}, descartes aqui: {string.Join(", ", Game.Roster.Drops.Select(d => d.Key + "=" + d.Value))}");
            float distance = ghost == null || host == null ? float.MaxValue
                : System.Numerics.Vector3.Distance(ghost.Sections[0].Position, host.Sections[0].Position + new System.Numerics.Vector3(GhostClient.DefaultOffsetMetres, 0, 0));
            Check(distance < SameSpotMetres, $"fantasma aparece a {GhostClient.DefaultOffsetMetres} m do ônibus em coordenadas de mapa (erro {distance:0.00} m)");
            Next();
        }

        void StartGhostWalking()
        {
            _ghost!.WalkingAt = Game!.LastSent!.Sections[0].Position + WalkerOffset;
            Next();
        }

        GameObject? GhostWalkerRoot() =>
            GhostSeenHere() is { } ghost && Game!.Walkers.TryGetAvatarRoot(ghost.Id, out GameObject? root) ? root : null;

        void CheckWalkerBody()
        {
            GameObject walker = GhostWalkerRoot()!;
            int bodies = PedestrianFigure.CountVisibleBodies(walker);
            var near = new System.Collections.Generic.List<string>();
            foreach (Animator figure in UnityEngine.Object.FindObjectsOfType<Animator>())
            {
                float metres = (figure.transform.position - walker.transform.position).magnitude;
                if (metres < 30f) near.Add($"{figure.transform.root.name}/{figure.name} a {metres:0.0} m");
            }
            Note("figuras animadas a até 30 m do fantasma a pé: " + string.Join("; ", near));
            Note("malhas visíveis do fantasma a pé: " + PedestrianFigure.DescribeVisibleMeshes(walker));
            var loose = new System.Collections.Generic.List<string>();
            foreach (SkinnedMeshRenderer skin in UnityEngine.Object.FindObjectsOfType<SkinnedMeshRenderer>())
            {
                if (skin == null || !skin.enabled || skin.transform.IsChildOf(walker.transform)) continue;
                float metres = (skin.bounds.center - walker.transform.position).magnitude;
                if (metres < 3f) loose.Add($"{skin.transform.root.name}/{skin.name} a {metres:0.0} m");
            }
            Check(loose.Count == 0, $"nenhum outro corpo a até 3 m do fantasma a pé ({string.Join("; ", loose)})");
            Check(Game!.Walkers.AvatarsSpawned == 1, $"avatar a pé criado uma vez só (criações: {Game.Walkers.AvatarsSpawned})");
            Check(bodies == 1, $"fantasma a pé com um corpo só (corpos visíveis: {bodies})");
            DropObserver();
            _ghost!.WalkingAt = null;
            StartRideTest();
        }

        void StartRideTest()
        {
            _ghost!.OffsetMetres = RideGhostOffsetMetres;
            _ghost.DoorsOpen = true;
            _ownBusBeforeRide = PBSLoaderCommonUtils.Veiculos.Veiculo.Raiz.position;
            bool walking = PBSLoaderCommonUtils.Partida.AndarAPe.Descer();
            Check(walking, $"jogador desce do ônibus para pedir carona ({PBSLoaderCommonUtils.Partida.AndarAPe.Andando})");
            Next();
        }

        void RequestRide()
        {
            RemotePlayer ghost = GhostSeenHere()!;
            Note($"oferta de carona na tela: {(Game!.Rides.OfferedDriver == ghost.Id ? "sim" : "não (depende do lado em que o jogador desceu)")}");
            Check(Game.Seats.HasSeats(ghost.Id), "bancos do fantasma conhecidos aqui");
            Check(Game.Rides.Request(ghost.Id, Time.unscaledTime), "banco livre escolhido e pedido enviado");
            Next();
        }

        void CheckSeated()
        {
            RideState ride = Game!.Rides.LocalRide!;
            Note($"sentado no banco {ride.SeatIndex} do fantasma");
            Check(!PBSLoaderCommonUtils.Partida.AndarAPe.Andando, "saiu do modo a pé ao sentar");
            Check(Game.Rides.View.FrozenBodies > 0, $"próprio ônibus congelado ({Game.Rides.View.FrozenBodies} corpo(s))");
            Check(CameraToSeatError() < SeatToleranceMetres, $"câmera no banco do fantasma (erro {CameraToSeatError():0.00} m)");
            Check(_ghost!.Rides.RideOf(Game.Roster.OwnId ?? 0) is { SeatIndex: var seat } && seat == ride.SeatIndex, "fantasma vê o passageiro no banco certo");
            int seats = Game.Seats.SeatPositions(ride.DriverId).Count;
            _wantedSeat = seats - 1 == ride.SeatIndex ? 0 : seats - 1;
            Check(Game.Rides.ChangeSeat(_wantedSeat), $"pedido de troca para o banco {_wantedSeat}");
            Next();
        }

        void CheckSeatChangedAndGoFar()
        {
            Check(CameraToSeatError() < SeatToleranceMetres, $"câmera foi para o banco novo (erro {CameraToSeatError():0.00} m)");
            Check(Game!.Rides.AimedSeat != Game.Rides.LocalRide!.SeatIndex, "banco atual nunca aparece como alvo de troca");
            _ghost!.OffsetMetres = RideFarOffsetMetres;
            Next();
        }

        float OwnBusDistance() =>
            (PBSLoaderCommonUtils.Veiculos.Veiculo.Raiz.position - Il2Cpp.MouseOrbitCSHARP.instance.transform.position).magnitude;

        float CameraToSeatError()
        {
            if (Game!.Rides.LocalRide is not { } ride || !Game.Seats.TryGetSeat(ride.DriverId, ride.SeatIndex, out Vector3 seat, out Quaternion rotation))
                return float.MaxValue;
            Vector3 eye = seat + rotation * new Vector3(0f, RiderView.SeatedEyeHeight, RiderView.EyeForward);
            return (Il2Cpp.MouseOrbitCSHARP.instance.transform.position - eye).magnitude;
        }

        void CheckRideFollows()
        {
            Check(CameraToSeatError() < SeatToleranceMetres, $"câmera continua no banco a {OwnBusDistance():0} m do próprio ônibus (erro {CameraToSeatError():0.00} m)");
            float drift = (PBSLoaderCommonUtils.Veiculos.Veiculo.Raiz.position - _ownBusBeforeRide).magnitude;
            Check(drift < 0.2f, $"próprio ônibus parado onde ficou (andou {drift:0.00} m)");
            _ghost!.OffsetMetres = RideGhostOffsetMetres;
            Game!.Rides.Leave(Time.unscaledTime);
            Next();
        }

        void CheckLeft()
        {
            Check(Game!.Rides.LastEnd == RideChange.Left, $"carona encerrada por descer ({Game.Rides.LastEnd})");
            Check(!PBSLoaderCommonUtils.Partida.Vista.Assumida && Game.Rides.View.FrozenBodies == 0, "câmera e ônibus devolvidos ao jogador");
            _ghost!.DoorsOpen = false;
            _ghost.OffsetMetres = GhostClient.DefaultOffsetMetres;
            PBSLoaderCommonUtils.Veiculos.Porta? door = PBSLoaderCommonUtils.Veiculos.Veiculo.Portas.Todas.FirstOrDefault();
            if (door != null && !door.Aberta) PBSLoaderCommonUtils.Veiculos.Comandos.Porta(door);
            _ghost.WalkingAt = Game.LastSent!.Sections[0].Position + WalkerOffset;
            Next();
        }

        void GhostRequestsRide()
        {
            _ghost!.RequestRide(Game!.Roster.OwnId!.Value, 0);
            Next();
        }

        void CheckDriverSide()
        {
            ushort ghost = GhostSeenHere()!.Id;
            Check(Game!.Rides.Rides.RideOf(ghost) is { SeatIndex: 0 }, "fantasma no banco 0 do ônibus local");
            if (Game.Rides.Avatars.TryGetFigure(ghost, out GameObject? figure) && Game.Seats.TryGetSeat(Game.Roster.OwnId!.Value, 0, out Vector3 seat, out _))
                Check((figure!.transform.position - seat).magnitude < SeatToleranceMetres, $"boneco sentado no banco ({(figure.transform.position - seat).magnitude:0.00} m)");
            DropObserver();
            _ghost!.WalkingAt = null;
            Game.Rides.Eject(ghost);
            Next();
        }

        void GhostRetries()
        {
            _ghost!.WalkingAt = Game!.LastSent!.Sections[0].Position + WalkerOffset;
            _ghost.RequestRide(Game.Roster.OwnId!.Value, 0);
            Next();
        }

        void FinishRides()
        {
            Check(_ghost!.LastRefusal == RideRefusal.Ejected, $"passageiro tirado não sobe de novo ({_ghost.LastRefusal})");
            _ghost.WalkingAt = null;
            PBSLoaderCommonUtils.Veiculos.Porta? door = PBSLoaderCommonUtils.Veiculos.Veiculo.Portas.Todas.FirstOrDefault();
            if (door is { Aberta: true }) PBSLoaderCommonUtils.Veiculos.Comandos.Porta(door);
            ForceOriginShift();
        }

        void ForceOriginShift()
        {
            _mapBeforeShift = Game!.LastSent!.Sections[0].Position;
            _anchorBeforeShift = Game.Anchor.Offset;
            _worldBeforeShift = PBSLoaderCommonUtils.Veiculos.Veiculo.Raiz.position;
            Il2Cpp.FloatingOriginMove? mover = Il2Cpp.FloatingOriginMove.instance;
            if (mover == null) Note("sem FloatingOriginMove neste mapa");
            else mover.MoveSaPorra(ForcedShift);
            Next();
        }

        void CheckShift()
        {
            Vector3 anchorMoved = Game!.Anchor.Offset - _anchorBeforeShift;
            Vector3 worldMoved = PBSLoaderCommonUtils.Veiculos.Veiculo.Raiz.position - _worldBeforeShift;
            Note($"deslocamento: âncora {anchorMoved}, ônibus {worldMoved}; âncora na cena {Game.Anchor.SceneName}");
            if (anchorMoved.magnitude < 1f)
            {
                Note("o jogo não deslocou a origem neste mapa; a checagem de mapa ficou sem efeito");
            }
            else
            {
                Check((anchorMoved - worldMoved).magnitude < SameSpotMetres, "âncora e ônibus andaram juntos no deslocamento");
                float drift = System.Numerics.Vector3.Distance(Game.LastSent!.Sections[0].Position, _mapBeforeShift);
                Check(drift < SameSpotMetres, $"posição de mapa igual antes e depois do deslocamento (diferença {drift:0.00} m)");
            }
            Transform? ghost = GhostPuppet()?.Root;
            if (ghost != null)
            {
                Vector3 apart = ghost.position - PBSLoaderCommonUtils.Veiculos.Veiculo.Raiz.position;
                float error = (apart - new Vector3(GhostClient.DefaultOffsetMetres, 0, 0)).magnitude;
                Check(error < SameSpotMetres, $"fantoche continua a {GhostClient.DefaultOffsetMetres} m do ônibus no mundo depois do deslocamento (erro {error:0.00} m)");
            }
            _ghost?.Dispose();
            _ghost = null;
            SceneManager.LoadScene(0);
            Next();
        }

        protected override void BeforeQuit()
        {
            DropObserver();
            _ghost?.Dispose();
            _ghost = null;
            base.BeforeQuit();
        }
    }
}
