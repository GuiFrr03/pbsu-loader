using System;
using System.Diagnostics;
using System.IO;
using MelonLoader;
using PBSLoaderCommonInterface;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Joining;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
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
        readonly Action _reopenVehicles;
        ContentSession? _session;
        ServerConnection? _connection;
        SessionClient? _game;
        Action<bool>? _respond;
        bool _reopenOnMenu;
        bool _recoveryChecked;

        internal JoinFlow(Func<string> playerName, Func<string?> password, Action reopenVehicles)
        {
            _playerName = playerName;
            _password = password;
            _reopenVehicles = reopenVehicles;
            Sdk.FaseMudou += OnPhaseChanged;
        }

        internal bool Joined => _connection is { Lost: false } c && c.Handshake.State == JoinState.Joined;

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
            LastMessage = null;
            GameRedirect.Apply(selection);
            Selecao.FluxoDaLinha(PBSLoaderCommonMultiplayerMod.ModName, "Entrar no servidor", Enter, BackToVehicles, ServerScreen.Steps, 3);
            SceneManager.LoadScene(LineScene);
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
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            UnityEngine.Resources.UnloadUnusedAssets();
            Il2Cpp.ProtonConstantes.CarregaMapaAgora();
            Notify("Trocando ônibus", $"Carregando {vehicleRow.Name} sem sair do servidor…");
            return null;
        }

        /// <summary>O "Entrar no servidor" da tela de linha; <paramref name="respond"/> recebe se o jogo segue para o mapa.</summary>
        internal void Enter(Action<bool> respond)
        {
            ContentSession? session = _session;
            GameSelection? selection = GameRedirect.Selection;
            if (session == null || selection == null)
            {
                Refuse(respond, "A sessão foi encerrada; volte e escolha o ônibus de novo.");
                return;
            }
            try
            {
                var handshake = new JoinHandshake(_playerName(), session.CatalogDigest.ToArray(), _password(), selection.Vehicle,
                    Clock.ElapsedMilliseconds, session.ServerPublicKey.ToArray());
                _game?.Dispose();
                _game = null;
                _connection?.Dispose();
                _connection = null;
                _connection = new ServerConnection(session.EndPoint, handshake);
                _respond = respond;
                MelonLogger.Msg($"[Multiplayer] entrando em {session.Server.Address}");
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException)
            {
                Refuse(respond, e is ArgumentException ? "Nome de jogador inválido. Volte e confira o nome na tela de servidores." : "Não deu para abrir a rede.");
            }
        }

        void Refuse(Action<bool> respond, string message)
        {
            LastMessage = message;
            Notify("Entrada recusada", message);
            respond(false);
        }

        internal void Tick()
        {
            RecoverOnce();
            GameRedirect.Reapply();
            ServerConnection? connection = _connection;
            if (connection == null) return;
            connection.Poll(Clock.ElapsedMilliseconds);
            JoinHandshake handshake = connection.Handshake;
            if (_respond != null && handshake.Finished) Answer(connection, handshake);
            else if (connection.Lost) LoseConnection(connection);
            else _game?.Tick(Clock.ElapsedMilliseconds);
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
                MelonLogger.Msg($"[Multiplayer] entrou em {_session?.Server.Address} como {handshake.Welcome!.PlayerId}, com {handshake.Welcome.Players.Count} outro(s)");
                Notify("Conectado", $"Você entrou no servidor. Outros jogadores: {handshake.Welcome.Players.Count}.");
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
            if (selection == null || session == null) return "A sessão foi encerrada; volte e escolha o ônibus de novo.";
            try
            {
                session.ClearPreviews();
                _game = new SessionClient(connection, handshake.Welcome!, selection.Vehicle, () => Clock.ElapsedMilliseconds, session);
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
            Leave(message);
            SceneManager.LoadScene(MenuSceneIndex);
        }

        void BackToVehicles()
        {
            Leave(null);
            _reopenOnMenu = true;
            SceneManager.LoadScene(MenuSceneIndex);
        }

        void OnPhaseChanged(Fase phase)
        {
            if (phase != Fase.Menu) return;
            if (GameRedirect.Active || _connection != null) Leave(null);
            if (!_reopenOnMenu) return;
            _reopenOnMenu = false;
            _reopenVehicles();
        }

        /// <summary>Fecha a conexão e devolve escolhas e pastas ao jogador.</summary>
        internal void Leave(string? message)
        {
            if (_connection != null) MelonLogger.Msg("[Multiplayer] saindo do servidor");
            _game?.Dispose();
            _game = null;
            _connection?.Dispose();
            _connection = null;
            _respond?.Invoke(false);
            _respond = null;
            if (GameRedirect.Active) GameRedirect.Restore();
            Selecao.EncerrarFluxoDaLinha(PBSLoaderCommonMultiplayerMod.ModName);
            if (message != null) LastMessage = message;
        }

        static void Notify(string title, string text) =>
            PBSLoaderCommonUtils.Interface.Avisos.Notificar(PBSLoaderCommonMultiplayerMod.ModName, "entrada", PBSLoaderCommonUtils.Interface.Gravidade.Aviso, title, text);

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
