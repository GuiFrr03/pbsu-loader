using System;
using System.Diagnostics;
using System.IO;
using MelonLoader;
using PBSLoaderCommonInterface;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Joining;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using PBSLoaderCommonUtils;
using UnityEngine.SceneManagement;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Do ônibus instalado até a sessão: aponta o jogo para o conteúdo do servidor, abre a tela de linha do jogo com
    /// "Entrar no servidor", conecta e, ao sair (menu, queda ou Voltar), devolve tudo ao jogador.
    /// </summary>
    internal sealed class JoinFlow : IDisposable
    {
        internal const string LineScene = "LOAD4_cenaEscolhaLinha";
        const int MenuSceneIndex = 0;

        static readonly Stopwatch Clock = Stopwatch.StartNew();

        /// <summary>Relógio da sessão, em ms: o mesmo que marca a chegada dos snapshots.</summary>
        internal static long NowMs => Clock.ElapsedMilliseconds;

        readonly Func<string> _playerName;
        readonly Func<string?> _password;
        readonly Action<bool> _reopenVehicles;
        readonly string _modRoot;
        readonly Func<string> _contentRoot;
        ContentSession? _session;
        PrivateRoomTarget? _privateTarget;
        LocalMapInfo? _privateMap;
        PrivateRoomHost? _activeHost;
        ServerConnection? _connection;
        SessionClient? _game;
        Action<bool>? _respond;
        bool _reopenOnMenu;
        bool _reopenPrivateOnMenu;
        bool _recoveryChecked;

        internal JoinFlow(Func<string> playerName, Func<string?> password, Action<bool> reopenVehicles, string modRoot, Func<string> contentRoot)
        {
            _playerName = playerName;
            _password = password;
            _reopenVehicles = reopenVehicles;
            _modRoot = modRoot;
            _contentRoot = contentRoot;
            Sdk.FaseMudou += OnPhaseChanged;
        }

        internal bool Joined => _connection is { Lost: false } c && c.Handshake.State == JoinState.Joined;

        internal bool IsPrivateRoom => _privateTarget != null;

        internal LocalMapInfo? PrivateMap => _privateMap;

        internal PrivateRoomHost? ActiveHost => _activeHost;

        internal string SessionDisplayName =>
            _activeHost?.Config.RoomName
            ?? _privateTarget?.DisplayName
            ?? _session?.Catalog?.ServerName
            ?? _session?.Server.Address.ToString()
            ?? "Multiplayer";

        internal string? MapDisplayName =>
            _privateMap?.Name
            ?? _session?.Catalog?.Map.Name;

        /// <summary>O servidor dedicado da sessão atual; null numa sala privada.</summary>
        internal ServerEntry? ServerEntry => _session?.Server;

        internal ServerConnection? Connection => _connection;

        /// <summary>A partida, do "Entrar no servidor" aceito até a saída.</summary>
        internal SessionClient? Game => _game;

        /// <summary>Último motivo de recusa ou queda, em português.</summary>
        internal string? LastMessage { get; private set; }

        /// <summary>Leva o ônibus e a pintura instalados à tela de linha do jogo; devolve o motivo se não der.</summary>
        internal string? OpenLineScreen(ContentSession session, ContentRow vehicleRow, string? skinName = null)
        {
            if (session.Catalog == null || vehicleRow.Vehicle == null) return "O conteúdo do servidor ainda não foi lido.";
            CatalogMap map = session.Catalog.Map;
            string mapRoot = session.ItemRoot(ContentKind.Map, map.Name);
            string busRoot = session.ItemRoot(ContentKind.Bus, vehicleRow.ItemName);
            GameSelection selection;
            try
            {
                selection = GameSelection.Create(map, vehicleRow.Vehicle, skinName, mapRoot, busRoot);
            }
            catch (ContentRejectedException e)
            {
                MelonLogger.Warning($"[Multiplayer] escolha recusada: {e.Message}");
                return "O catálogo do servidor tem um nome de mapa, ônibus ou pintura que o jogo não aceita.";
            }
            if (!File.Exists(Path.Combine(mapRoot, map.MapFile)) || !File.Exists(Path.Combine(busRoot, vehicleRow.Vehicle.Id)))
                return "O mapa ou o ônibus sumiu da pasta do multiplayer. Volte ao conteúdo e baixe de novo.";

            Leave(null);
            _session = session;
            _privateTarget = null;
            _privateMap = null;
            LastMessage = null;
            GameRedirect.Apply(selection);
            Selecao.FluxoDaLinha(PBSLoaderCommonMultiplayerMod.ModName, "Entrar no servidor", Enter, BackToVehicles, ServerScreen.Steps, 3);
            SceneManager.LoadScene(LineScene);
            return null;
        }

        /// <summary>
        /// Abre a tela de linha do jogo para uma sala privada P2P (host ou convidado) usando mapa e ônibus locais do
        /// próprio jogador, sem catálogo estático nem download HTTP.
        /// </summary>
        internal string? OpenPrivateLineScreen(PrivateRoomTarget target, LocalMapInfo map, LocalBusInfo bus, string? skinName = null)
        {
            if (!target.IsHost && target.GuestEndPoint == null)
                return "Endereço da sala privada não foi resolvido.";
            GameSelection selection;
            try
            {
                selection = GameSelection.CreateLocal(map, bus, skinName);
            }
            catch (ContentRejectedException e)
            {
                MelonLogger.Warning($"[Multiplayer] escolha P2P recusada: {e.Message}");
                return "O mapa, ônibus ou pintura escolhido tem um nome que o jogo não aceita.";
            }
            if (!File.Exists(Path.Combine(map.MapsFolder, map.MapFile)) || !File.Exists(Path.Combine(bus.BusesFolder, bus.Id)))
                return "O mapa ou o ônibus não foi encontrado nas suas pastas de mods.";

            Leave(null);
            _session = null;
            _privateTarget = target;
            _privateMap = map;
            LastMessage = null;
            GameRedirect.Apply(selection);
            string button = target.IsHost ? "Criar sala e entrar" : "Entrar na sala";
            Selecao.FluxoDaLinha(PBSLoaderCommonMultiplayerMod.ModName, button, Enter, BackToVehicles, ServerScreen.Steps, 3);
            SceneManager.LoadScene(LineScene);
            return null;
        }

        /// <summary>Troca de ônibus/pintura local dentro de uma sala privada P2P sem fechar a sala nem desconectar.</summary>
        internal string? SwitchLocalVehicle(LocalMapInfo map, LocalBusInfo bus, string? skinName = null)
        {
            if (_game == null || !Joined || _privateTarget == null) return "Você não está em uma sala privada ativa.";
            GameSelection selection;
            try
            {
                selection = GameSelection.CreateLocal(map, bus, skinName);
            }
            catch (ContentRejectedException e)
            {
                MelonLogger.Warning($"[Multiplayer] troca P2P recusada: {e.Message}");
                return "O ônibus ou pintura escolhido tem um nome que o jogo não aceita.";
            }
            if (!File.Exists(Path.Combine(bus.BusesFolder, bus.Id)))
                return "O ônibus escolhido não foi encontrado na sua pasta de mods.";

            LastMessage = null;
            GameRedirect.SwitchVehicle(selection);
            _game.PrepareForVehicleSwitch(selection.Vehicle);
            Il2Cpp.ProtonConstantes.CarregaMapaAgora();
            Notify("Trocando ônibus", $"Carregando {bus.DisplayName} sem sair da sala…", PBSLoaderCommonUtils.Interface.Gravidade.Info);
            return null;
        }

        /// <summary>
        /// Troca de ônibus ou pintura sem sair do servidor: atualiza as preferências da sessão preservando a linha atual,
        /// limpa fantoches, pré-visualizações e recursos ociosos da cena anterior e recarrega o mapa mantendo o UDP vivo.
        /// </summary>
        internal string? SwitchVehicle(ContentSession session, ContentRow vehicleRow, string? skinName = null)
        {
            if (_game == null || !Joined) return "Você não está conectado a um servidor.";
            if (session.Catalog == null || vehicleRow.Vehicle == null) return "O conteúdo do servidor ainda não foi lido.";
            CatalogMap map = session.Catalog.Map;
            string mapRoot = session.ItemRoot(ContentKind.Map, map.Name);
            string busRoot = session.ItemRoot(ContentKind.Bus, vehicleRow.ItemName);
            GameSelection selection;
            try
            {
                selection = GameSelection.Create(map, vehicleRow.Vehicle, skinName, mapRoot, busRoot);
            }
            catch (ContentRejectedException e)
            {
                MelonLogger.Warning($"[Multiplayer] troca de veículo recusada: {e.Message}");
                return "O catálogo do servidor tem um nome de mapa, ônibus ou pintura que o jogo não aceita.";
            }
            if (!File.Exists(Path.Combine(mapRoot, map.MapFile)) || !File.Exists(Path.Combine(busRoot, vehicleRow.Vehicle.Id)))
                return "O mapa ou o ônibus sumiu da pasta do multiplayer. Baixe o item novamente.";

            _session = session;
            LastMessage = null;
            GameRedirect.SwitchVehicle(selection);
            _game.PrepareForVehicleSwitch(selection.Vehicle);
            session.ClearPreviews();
            Il2Cpp.ProtonConstantes.CarregaMapaAgora();
            Notify("Trocando ônibus", $"Carregando {vehicleRow.Name} sem sair do servidor…", PBSLoaderCommonUtils.Interface.Gravidade.Info);
            return null;
        }

        /// <summary>O "Entrar no servidor" da tela de linha; <paramref name="respond"/> recebe se o jogo segue para o mapa.</summary>
        internal void Enter(Action<bool> respond)
        {
            ContentSession? session = _session;
            PrivateRoomTarget? privateTarget = _privateTarget;
            GameSelection? selection = GameRedirect.Selection;
            if ((session == null && privateTarget == null) || selection == null)
            {
                Refuse(respond, "A sessão foi encerrada; volte e escolha o ônibus de novo.");
                return;
            }
            try
            {
                _game?.Dispose();
                _game = null;
                _connection?.Dispose();
                _connection = null;
                _activeHost?.Dispose();
                _activeHost = null;

                System.Net.IPEndPoint endPoint;
                byte[] digest;
                byte[]? expectedKey;
                string? password;
                string logTarget;

                if (privateTarget != null)
                {
                    digest = CatalogDigest.CreatePrivateRoomDigest();
                    if (privateTarget.IsHost)
                    {
                        _activeHost = PrivateRoomHost.Start(privateTarget.HostConfig!, privateTarget.HostPort, _modRoot, Clock.ElapsedMilliseconds);
                        endPoint = _activeHost.LoopbackEndPoint;
                        expectedKey = _activeHost.PublicKey;
                        password = privateTarget.Password;
                        logTarget = $"sala privada (host :{privateTarget.HostPort})";
                    }
                    else
                    {
                        endPoint = privateTarget.GuestEndPoint!;
                        expectedKey = privateTarget.ExpectedPublicKey;
                        password = privateTarget.Password ?? _password();
                        logTarget = $"sala privada ({endPoint})";
                    }
                }
                else
                {
                    endPoint = session!.EndPoint;
                    digest = session.CatalogDigest.ToArray();
                    expectedKey = session.ServerPublicKey.ToArray();
                    password = _password();
                    logTarget = session.Server.Address.ToString();
                }

                var handshake = new JoinHandshake(_playerName(), digest, password, selection.Vehicle, Clock.ElapsedMilliseconds, expectedKey);
                _connection = new ServerConnection(endPoint, handshake);
                _respond = respond;
                MelonLogger.Msg($"[Multiplayer] entrando em {logTarget}");
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                _activeHost?.Dispose();
                _activeHost = null;
                string msg = e is ArgumentException
                    ? "Nome de jogador inválido. Volte e confira o nome na tela de servidores."
                    : (string.IsNullOrWhiteSpace(e.Message) ? "Não deu para abrir a rede." : e.Message);
                Refuse(respond, msg);
            }
        }

        void Refuse(Action<bool> respond, string message)
        {
            LastMessage = message;
            Notify("Entrada recusada", message);
            ErrorModal.Show("Entrada recusada", message);
            respond(false);
        }

        internal void Tick()
        {
            RecoverOnce();
            GameRedirect.Reapply();
            long nowMs = Clock.ElapsedMilliseconds;
            _activeHost?.Tick(nowMs);
            ServerConnection? connection = _connection;
            if (connection == null) return;
            connection.Poll(nowMs);
            JoinHandshake handshake = connection.Handshake;
            if (_respond != null && handshake.Finished) Answer(connection, handshake);
            else if (connection.Lost) LoseConnection(connection);
            else _game?.Tick(nowMs);
        }

        // As MepPrefs só podem ser lidas e gravadas depois que o jogo as inicializa.
        void RecoverOnce()
        {
            if (_recoveryChecked || !Il2Cpp.MepPrefs.hasInitialized) return;
            _recoveryChecked = true;
            if (!GameRedirect.Active) GameRedirect.RecoverInterruptedSession();
        }

        void Answer(ServerConnection connection, JoinHandshake handshake)
        {
            Action<bool> respond = _respond!;
            _respond = null;
            string? gameError = handshake.State == JoinState.Joined ? StartGame(connection, handshake) : null;
            if (handshake.State == JoinState.Joined && gameError == null)
            {
                LastMessage = null;
                GameRedirect.EnsureSessionPrefs();
                string where = _privateTarget != null ? _privateTarget.DisplayName : (_session?.Server.Address.ToString() ?? "servidor");
                MelonLogger.Msg($"[Multiplayer] entrou em {where} como {handshake.Welcome!.PlayerId}, com {handshake.Welcome.Players.Count} outro(s)");
                string title = _activeHost != null ? "Sala privada aberta" : "Conectado";
                string body = _activeHost != null
                    ? $"Sala \"{_activeHost.Config.RoomName}\" ativa na porta {_activeHost.Port}. Aperte {PlayersPanel.Shortcut} para copiar o endereço."
                    : $"Você entrou em {where}. Outros jogadores: {handshake.Welcome.Players.Count}.";
                Notify(title, body, PBSLoaderCommonUtils.Interface.Gravidade.Info);
                respond(true);
                return;
            }
            string message = gameError ?? Describe(handshake);
            MelonLogger.Msg($"[Multiplayer] entrada recusada ({handshake.State}{(handshake.Reason is RejectReason r ? ", " + r : "")})");
            connection.Dispose();
            _connection = null;
            Refuse(respond, message);
        }

        /// <summary>Abre a partida; devolve o motivo, em português, quando não dá.</summary>
        string? StartGame(ServerConnection connection, JoinHandshake handshake)
        {
            GameSelection? selection = GameRedirect.Selection;
            ContentSession? session = _session;
            if (selection == null || (session == null && _privateTarget == null)) return "A sessão foi encerrada; volte e escolha o ônibus de novo.";
            try
            {
                session?.ClearPreviews();
                _game = new SessionClient(connection, handshake.Welcome!, selection.Vehicle, () => Clock.ElapsedMilliseconds, session, _contentRoot());
                return null;
            }
            catch (InvalidOperationException e)
            {
                MelonLogger.Warning($"[Multiplayer] sessão recusada: {e.Message}");
                return "O servidor mandou uma resposta de entrada inválida.";
            }
        }

        void LoseConnection(ServerConnection connection)
        {
            string message = connection.LostReason is RejectReason reason ? Describe(reason) : "A conexão com o servidor caiu.";
            MelonLogger.Msg($"[Multiplayer] saiu ({connection.LostReason?.ToString() ?? "queda"})");
            Notify("Fora do servidor", message);
            ErrorModal.Show("Fora do servidor", message);
            Leave(message);
            SceneManager.LoadScene(MenuSceneIndex);
        }

        void BackToVehicles()
        {
            _reopenPrivateOnMenu = _privateTarget != null;
            Leave(null);
            _reopenOnMenu = true;
            SceneManager.LoadScene(MenuSceneIndex);
        }

        void OnPhaseChanged(Fase phase)
        {
            if (phase != Fase.Menu) return;
            if (GameRedirect.Active || _connection != null || _activeHost != null) Leave(null);
            if (!_reopenOnMenu) return;
            _reopenOnMenu = false;
            bool wasPrivate = _reopenPrivateOnMenu;
            _reopenPrivateOnMenu = false;
            _reopenVehicles(wasPrivate);
        }

        /// <summary>Desconecta da sessão (ou encerra a sala se for Host) e volta ao menu principal.</summary>
        internal void LeaveToMenu()
        {
            Leave(null);
            SceneManager.LoadScene(MenuSceneIndex);
        }

        /// <summary>Fecha a conexão e devolve escolhas e pastas ao jogador.</summary>
        internal void Leave(string? message)
        {
            if (_connection != null || _activeHost != null) MelonLogger.Msg("[Multiplayer] saindo da sessão");
            _game?.Dispose();
            _game = null;
            _connection?.Dispose();
            _connection = null;
            _activeHost?.Dispose();
            _activeHost = null;
            _privateTarget = null;
            _privateMap = null;
            _respond?.Invoke(false);
            _respond = null;
            if (GameRedirect.Active) GameRedirect.Restore();
            Selecao.EncerrarFluxoDaLinha(PBSLoaderCommonMultiplayerMod.ModName);
            if (message != null) LastMessage = message;
        }

        static void Notify(string title, string text, PBSLoaderCommonUtils.Interface.Gravidade severity = PBSLoaderCommonUtils.Interface.Gravidade.Aviso) =>
            PBSLoaderCommonUtils.Interface.Avisos.Notificar(PBSLoaderCommonMultiplayerMod.ModName, "entrada", severity, title, text);

        internal static string Describe(JoinHandshake handshake) => handshake.State switch
        {
            JoinState.ContentChanged => "O conteúdo do servidor mudou desde o download. Volte e confira o conteúdo de novo.",
            JoinState.IdentityMismatch => "A identidade do servidor não conferiu durante a entrada. A conexão foi bloqueada por segurança.",
            JoinState.PasswordRequired => "Este servidor pede senha. Volte e digite a senha na tela de servidores.",
            JoinState.Rejected when handshake.Reason is RejectReason reason => Describe(reason),
            JoinState.TimedOut => "O servidor não respondeu.",
            _ => "A conexão com o servidor falhou.",
        };

        internal static string Describe(RejectReason reason) => reason switch
        {
            RejectReason.ProtocolMismatch => "O servidor usa outra versão do multiplayer.",
            RejectReason.ServerFull => "O servidor está cheio.",
            RejectReason.WrongPassword => "Senha errada.",
            RejectReason.InvalidName => "O servidor recusou o seu nome.",
            RejectReason.InvalidVehicle => "O servidor recusou o ônibus escolhido.",
            RejectReason.TooManyFromAddress => "Conexões demais a partir do seu endereço.",
            RejectReason.Flooding => "O servidor desconectou por excesso de pacotes.",
            RejectReason.AuthTimeout => "A entrada demorou demais.",
            RejectReason.Kicked => "Você foi expulso do servidor.",
            RejectReason.ServerShutdown => "O servidor foi desligado.",
            RejectReason.MalformedHello => "O servidor não entendeu o pedido de entrada.",
            _ => $"Recusado pelo servidor (código {(byte)reason}).",
        };

        public void Dispose()
        {
            Sdk.FaseMudou -= OnPhaseChanged;
            Leave(null);
        }
    }
}
