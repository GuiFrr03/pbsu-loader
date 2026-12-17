using System;
using System.Collections.Generic;
using System.Linq;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonUtils;
using PBSLoaderCommonUtils.Entrada;
using PBSLoaderCommonUtils.Interface;
using PBSLoaderCommonUtils.Partida;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Carona no ônibus de outro jogador (ADR-MP10), do lado do cliente: oferece "pedir carona" a pé perto de um ônibus com
    /// a porta aberta, pede o banco livre mais perto, senta (<see cref="RiderView"/>) quando o servidor confirma e desce
    /// quando ele anuncia o fim. Do lado do motorista, anuncia se aceita caronas e tira passageiros.
    /// </summary>
    internal sealed class RideController : IDisposable
    {
        const string NoticeOwner = PBSLoaderCommonMultiplayerMod.ModName;
        /// <summary>Distância no chão até a carroceria para oferecer a carona; o servidor aceita bem mais (<see cref="RideBook.MaxBoardingDistance"/>).</summary>
        const float OfferDistanceMetres = 3f;
        const float OfferCheckSeconds = 0.25f;
        const float RequestTimeoutSeconds = 4f;
        const float LeaveTimeoutSeconds = 3f;
        const float AimReachMetres = 12f;
        const float AimRadiusMetres = 0.45f;
        /// <summary>O marcador do banco fica no quadril; a mira vai no meio do encosto.</summary>
        const float AimHeightAboveMarker = 0.35f;

        readonly ServerConnection _connection;
        readonly RemoteRoster _roster;
        readonly PuppetDirector _puppets;
        readonly MapAnchor _anchor;
        readonly SeatLocator _seats;
        readonly Func<SessionFeatures> _features;
        readonly Atalho _key;
        readonly Atalho _seatKey;
        bool? _announcedAccept;
        float _nextOfferCheck;
        ushort _pendingDriver;
        float _pendingSince;
        float _leaveSentAt = -1f;
        bool _warnedLegacyWalk;

        internal RideController(ServerConnection connection, RemoteRoster roster, RideRoster rides, PuppetDirector puppets,
            MapAnchor anchor, SeatLocator seats, Func<SessionFeatures> features)
        {
            _connection = connection;
            _roster = roster;
            Rides = rides;
            _puppets = puppets;
            _anchor = anchor;
            _seats = seats;
            _features = features;
            Avatars = new RideAvatars(rides, roster, puppets, seats);
            _key = Atalhos.Registrar(PBSLoaderCommonMultiplayerMod.ModName, "Carona", "Pedir carona / descer", "F",
                descricao: "A pé, perto de um ônibus de outro jogador com a porta aberta, pede carona; sentado, desce.",
                soComPainel: true);
            _seatKey = Atalhos.Registrar(PBSLoaderCommonMultiplayerMod.ModName, "TrocarBanco", "Trocar de banco na carona", "E",
                descricao: "Sentado de carona, olhando para um banco livre, muda para ele.", soComPainel: true);
            _roster.PlayerRemoved += OnPlayerRemoved;
        }

        internal RideRoster Rides { get; }

        internal RiderView View { get; } = new();

        internal RideAvatars Avatars { get; }

        internal bool AcceptRides { get; set; } = true;

        internal RideState? LocalRide => _roster.OwnId is ushort own ? Rides.RideOf(own) : null;

        /// <summary>Motorista a quem a carona está sendo oferecida agora (0 nenhum).</summary>
        internal ushort OfferedDriver { get; private set; }

        internal RideRefusal? LastRefusal { get; private set; }

        internal RideChange? LastEnd { get; private set; }

        /// <summary>Banco livre na mira de quem está de carona (-1 nenhum).</summary>
        internal int AimedSeat { get; private set; } = -1;

        string KeyName => _key.Combinacao.ToString();

        internal void Handle(RideState state)
        {
            ushort former = Rides.Apply(state);
            ushort? own = _roster.OwnId;
            if (state.PassengerId == own)
            {
                OnLocalRideChanged(state);
                return;
            }
            if (state.IsRiding && state.DriverId == own && former != own)
                Notify("passageiro", Gravidade.Info, $"{NameOf(state.PassengerId)} subiu no seu ônibus", "Para tirar, abra a Sessão Multiplayer e clique no nome.");
            else if (!state.IsRiding && former != 0 && former == own)
                Notify("passageiro", Gravidade.Info, $"{NameOf(state.PassengerId)} desceu do seu ônibus");
        }

        internal void Handle(RideRefused refused)
        {
            if (refused.DriverId != _pendingDriver) return;
            _pendingDriver = 0;
            LastRefusal = refused.Reason;
            Notify("recusa", Gravidade.Aviso, "Carona recusada", RefusalText(refused.Reason));
        }

        internal void Handle(RideOptions options) => Rides.Apply(options);

        /// <summary>Pede carona ao motorista, no banco livre mais perto dos pés; falso se não há banco livre.</summary>
        internal bool Request(ushort driverId, float timeSeconds)
        {
            if (_roster.OwnId is not ushort own) return false;
            List<System.Numerics.Vector3> seats = _seats.SeatPositions(driverId).Select(LocalVehicleCapture.ToNumerics).ToList();
            int seat = Rides.NearestFreeSeat(driverId, seats, LocalVehicleCapture.ToNumerics(AndarAPe.PosicaoPe), own);
            if (seat < 0)
            {
                Notify("recusa", Gravidade.Aviso, "Ônibus lotado", "Todos os bancos estão ocupados.");
                return false;
            }
            _connection.Send(new RideRequest(driverId, (byte)seat).Encode(), reliable: true);
            _pendingDriver = driverId;
            _pendingSince = timeSeconds;
            LastRefusal = null;
            return true;
        }

        /// <summary>Muda para outro banco do mesmo ônibus; o servidor não confere a distância numa troca.</summary>
        internal bool ChangeSeat(int seat)
        {
            if (LocalRide is not { } ride || seat < 0 || seat > byte.MaxValue || seat == ride.SeatIndex) return false;
            _connection.Send(new RideRequest(ride.DriverId, (byte)seat).Encode(), reliable: true);
            _pendingDriver = ride.DriverId;
            _pendingSince = Time.unscaledTime;
            return true;
        }

        internal void Leave(float timeSeconds)
        {
            if (LocalRide == null) return;
            _connection.Send(new RideLeave().Encode(), reliable: true);
            _leaveSentAt = timeSeconds;
        }

        internal void Eject(ushort passengerId) => _connection.Send(new RideEject(passengerId).Encode(), reliable: true);

        internal void Tick(float timeSeconds)
        {
            if (!_features().HasRides)
            {
                ShowOffer(0);
                return;
            }
            SyncOptions();
            if (_pendingDriver != 0 && timeSeconds - _pendingSince > RequestTimeoutSeconds)
            {
                _pendingDriver = 0;
                Notify("recusa", Gravidade.Aviso, "Carona sem resposta", "O servidor não respondeu ao pedido.");
            }
            if (View.Active) TickRiding(timeSeconds);
            else
            {
                if (LocalRide != null) RetryLeave(timeSeconds);
                TickOffer(timeSeconds);
            }
        }

        // A vista já devolveu o jogador ao próprio ônibus, mas o servidor ainda o tem sentado: sem isso o banco ficaria
        // preso e nenhuma oferta apareceria até trocar de ônibus.
        void RetryLeave(float timeSeconds)
        {
            if (_leaveSentAt < 0f || timeSeconds - _leaveSentAt > LeaveTimeoutSeconds) Leave(timeSeconds);
        }

        /// <summary>No LateUpdate: câmera no banco e bonecos sentados, depois que os ônibus andaram.</summary>
        internal void LateTick(float deltaSeconds)
        {
            if (View.Active && LocalRide is { } ride && _seats.TryGetSeat(ride.DriverId, ride.SeatIndex, out Vector3 position, out Quaternion rotation))
                View.Place(position, rotation, deltaSeconds);
            Avatars.LateTick();
        }

        void SyncOptions()
        {
            if (_announcedAccept == AcceptRides) return;
            _announcedAccept = AcceptRides;
            _connection.Send(new RideOptions(0, AcceptRides).Encode(), reliable: true);
        }

        void OnLocalRideChanged(RideState state)
        {
            _pendingDriver = 0;
            if (state.IsRiding)
            {
                if (!View.Active) BeginRide(state);
                return;
            }
            _leaveSentAt = -1f;
            LastEnd = state.Change;
            View.End(returnToDriverSeat: !AndarAPe.Andando);
            ShowAimedSeat(-1);
            Notify("carona", state.Change == RideChange.Left ? Gravidade.Info : Gravidade.Aviso, EndText(state.Change));
        }

        void BeginRide(RideState state)
        {
            ShowOffer(0);
            // O modo a pé devolve a câmera ao banco do motorista do próprio ônibus; a carona assume dali.
            AndarAPe.Subir(forcar: true);
            View.Begin();
            MelonLogger.Msg($"[Multiplayer] de carona com {NameOf(state.DriverId)} no banco {state.SeatIndex}");
            Notify("carona", Gravidade.Info, $"De carona com {NameOf(state.DriverId)}", $"{KeyName}: descer. Para trocar de lugar, olhe para um banco livre e aperte {_seatKey.Combinacao}.");
        }

        void TickRiding(float timeSeconds)
        {
            View.Tick();
            if (LocalRide == null || Sdk.Fase != Fase.Dirigindo)
            {
                View.End(returnToDriverSeat: Sdk.Fase == Fase.Dirigindo);
                ShowAimedSeat(-1);
                return;
            }
            if (AndarAPe.Andando)
            {
                Leave(timeSeconds);
                View.End(returnToDriverSeat: false);
                ShowAimedSeat(-1);
                return;
            }
            if (_leaveSentAt < 0f && _key.Apertou) Leave(timeSeconds);
            if (timeSeconds >= _nextOfferCheck)
            {
                _nextOfferCheck = timeSeconds + OfferCheckSeconds;
                ShowAimedSeat(FindAimedSeat());
            }
            if (AimedSeat >= 0 && _pendingDriver == 0 && _seatKey.Apertou) ChangeSeat(AimedSeat);
            if (_leaveSentAt >= 0f && timeSeconds - _leaveSentAt > LeaveTimeoutSeconds) View.End(returnToDriverSeat: true);
        }

        void TickOffer(float timeSeconds)
        {
            if (timeSeconds >= _nextOfferCheck)
            {
                _nextOfferCheck = timeSeconds + OfferCheckSeconds;
                ShowOffer(FindOffer());
            }
            if (OfferedDriver != 0 && _pendingDriver == 0 && _key.Apertou) Request(OfferedDriver, timeSeconds);
        }

        int FindAimedSeat()
        {
            if (LocalRide is not { } ride || _roster.OwnId is not ushort own) return -1;
            Transform? eye = Il2Cpp.MouseOrbitCSHARP.instance?.transform;
            if (eye == null) return -1;
            List<System.Numerics.Vector3> seats = _seats.SeatPositions(ride.DriverId)
                .Select(p => LocalVehicleCapture.ToNumerics(p + Vector3.up * AimHeightAboveMarker)).ToList();
            return Rides.AimedFreeSeat(ride.DriverId, seats, LocalVehicleCapture.ToNumerics(eye.position),
                LocalVehicleCapture.ToNumerics(eye.forward), own, AimReachMetres, AimRadiusMetres);
        }

        void ShowAimedSeat(int seat)
        {
            AimedSeat = seat;
            string key = _seatKey.Combinacao.ToString();
            bool show = seat >= 0 && key.Length > 0;
            Avisos.Definir(NoticeOwner, "trocar-banco", show, Gravidade.Info, show ? $"{key}: sentar neste banco" : "");
        }

        ushort FindOffer()
        {
            if (AndarAPe.DesativadoPorLegado)
            {
                WarnLegacyWalkOnce();
                return 0;
            }
            if (!AndarAPe.Andando || _roster.OwnId is not ushort own || Rides.HasPassengers(own) || Rides.IsRiding(own)) return 0;
            Vector3 feet = AndarAPe.PosicaoPe;
            System.Numerics.Vector3 feetOnMap = LocalVehicleCapture.ToNumerics(_anchor.ToMap(feet));
            ushort best = 0;
            float bestDistance = OfferDistanceMetres;
            foreach (RemotePuppet puppet in _puppets.Puppets)
            {
                if (!CanBoard(puppet, feetOnMap)) continue;
                float distance = puppet.HorizontalDistanceTo(feet);
                if (distance > bestDistance) continue;
                best = puppet.Player.Id;
                bestDistance = distance;
            }
            return best;
        }

        bool CanBoard(RemotePuppet puppet, System.Numerics.Vector3 feetOnMap)
        {
            ushort driver = puppet.Player.Id;
            if (!puppet.DoorsOpen || !Rides.AcceptsRides(driver) || Rides.IsRiding(driver) || !_seats.HasSeats(driver)) return false;
            IEnumerable<System.Numerics.Vector3> sections = puppet.SectionTransforms
                .Where(t => t != null && !t.WasCollected)
                .Select(t => LocalVehicleCapture.ToNumerics(_anchor.ToMap(t.position)));
            return RideBook.IsWithinBoardingReach(feetOnMap, sections);
        }

        // O FreeWalk avulso não deixa outro mod encerrar o modo a pé dele, e a carona precisa disso ao sentar.
        void WarnLegacyWalkOnce()
        {
            if (_warnedLegacyWalk || !_features().HasRides) return;
            _warnedLegacyWalk = true;
            Notify("freewalk", Gravidade.Aviso, "Carona indisponível com o FreeWalk avulso",
                "Remova FreeWalk.dll da pasta Mods: o andar a pé do PBSLoader faz o mesmo e permite pegar carona.");
        }

        void ShowOffer(ushort driverId)
        {
            OfferedDriver = driverId;
            bool show = driverId != 0 && KeyName.Length > 0;
            Avisos.Definir(NoticeOwner, "pedir-carona", show, Gravidade.Info, show ? $"{KeyName}: pedir carona a {NameOf(driverId)}" : "");
        }

        void OnPlayerRemoved(RemotePlayer player) => Rides.RemovePlayer(player.Id);

        string NameOf(ushort playerId) => _roster.TryGet(playerId, out RemotePlayer player) ? player.Name : "outro jogador";

        static void Notify(string id, Gravidade severity, string title, string? detail = null) =>
            Avisos.Notificar(NoticeOwner, id, severity, title, detail, 5f);

        internal static string RefusalText(RideRefusal reason) => reason switch
        {
            RideRefusal.Unavailable => "Carona está desligada nesta sessão.",
            RideRefusal.DriverNotFound => "Esse motorista saiu da sessão.",
            RideRefusal.NotAccepting => "O motorista não está aceitando caronas.",
            RideRefusal.SeatInvalid => "Esse banco não existe mais.",
            RideRefusal.SeatTaken => "Alguém sentou nesse banco antes.",
            RideRefusal.DoorsClosed => "As portas do ônibus fecharam.",
            RideRefusal.TooFar => "Chegue mais perto do ônibus.",
            RideRefusal.NotWalking => "Desça do seu ônibus para pedir carona.",
            RideRefusal.OwnBus => "Esse ônibus é o seu.",
            RideRefusal.DriverIsRiding => "O motorista está de carona em outro ônibus.",
            RideRefusal.HasPassengers => "Há passageiros no seu ônibus.",
            RideRefusal.AlreadyRiding => "Você já está de carona.",
            RideRefusal.Ejected => "O motorista tirou você deste ônibus.",
            _ => "Pedido recusado.",
        };

        internal static string EndText(RideChange change) => change switch
        {
            RideChange.Left => "Você desceu da carona",
            RideChange.Ejected => "O motorista tirou você do ônibus",
            RideChange.DriverGone => "O motorista saiu ou trocou de ônibus",
            RideChange.SeatRemoved => "Seu banco deixou de existir",
            _ => "A carona acabou",
        };

        /// <summary>Troca de cena ou de ônibus: devolve a câmera e some com os bonecos; o servidor encerra a carona.</summary>
        internal void ResetScene()
        {
            View.End(returnToDriverSeat: false);
            Avatars.Clear();
            ShowOffer(0);
            ShowAimedSeat(-1);
            _pendingDriver = 0;
        }

        public void Dispose()
        {
            _roster.PlayerRemoved -= OnPlayerRemoved;
            ResetScene();
            Rides.Clear();
        }
    }
}
