using System;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Tasks;
using MelonLoader;
using PBSLoaderCommonInterface;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using PBSLoaderCommonUtils;

namespace PBSLoaderCommonMultiplayer.Client
{
    internal sealed class ServerScreen : IDisposable
    {
        internal static readonly string[] Steps = { "Servidor", "Conteúdo", "Veículo", "Linha" };
        const string FavoritesKey = "favoritos";
        const string NameKey = "nome";
        const string DefaultName = "Jogador";

        static readonly Stopwatch Clock = Stopwatch.StartNew();

        readonly Gaveta _saved;
        readonly ServerTrustStore _trust;
        readonly ServerQueryTransport _transport;
        readonly Action<ServerEntry> _openContent;
        string _newAddress = "";
        string _playerName;
        string? _transportError;

        internal ServerScreen(ServerTrustStore trust, Action<ServerEntry> openContent)
        {
            _trust = trust;
            _openContent = openContent;
            _saved = Salvos.Global(PBSLoaderCommonMultiplayerMod.ModName);
            Servers = new ServerList(() => Clock.ElapsedMilliseconds, () => BitConverter.ToUInt32(RandomNumberGenerator.GetBytes(4)));
            Servers.LoadFavorites(_saved.Ler<string[]>(FavoritesKey, Array.Empty<string>()));
            _playerName = _saved.Ler<string>(NameKey, DefaultName) ?? DefaultName;
            _transport = new ServerQueryTransport((from, packet) => Servers.Receive(from, packet));
            Screen = Build();
        }

        internal ServerList Servers { get; }

        internal TelaCheia Screen { get; }

        internal ServerEntry? Selected
        {
            get => _selected;
            set
            {
                if (value == _selected) return;
                _selected = value;
                Password = "";
            }
        }

        ServerEntry? _selected;

        internal string NewAddress { get => _newAddress; set => _newAddress = value ?? ""; }

        /// <summary>Nome mostrado aos outros jogadores; só fica salvo se passar em <see cref="TextRules.NormalizePlayerName"/>.</summary>
        internal string PlayerName
        {
            get => _playerName;
            set
            {
                _playerName = value ?? "";
                if (TextRules.NormalizePlayerName(_playerName) != null) _saved.Gravar(NameKey, _playerName);
            }
        }

        /// <summary>Senha do servidor escolhido; some ao trocar de servidor. Só na memória: nunca vai para o disco.</summary>
        internal string Password { get; set; } = "";

        internal void Open()
        {
            _transportError = _transport.Start() ? null : "Não deu para abrir a rede para consultar servidores.";
            Refresh();
            Screen.Abrir();
        }

        internal void Refresh()
        {
            Servers.Refresh();
            if (_transportError == null) _transport.Broadcast(Servers.TakeBroadcast(), ServerAddress.DefaultPort);
        }

        /// <summary>Chamado a cada quadro: entrega respostas, vence prazos, resolve nomes e envia as consultas em dia.</summary>
        internal void Tick()
        {
            if (!Screen.Aberta || _transportError != null) return;
            _transport.Poll();
            Servers.Tick();
            foreach (ServerEntry entry in Servers.TakeResolves()) Resolve(entry);
            foreach ((IPEndPoint target, byte[] packet) in Servers.TakeDueQueries()) _transport.Send(target, packet);
        }

        /// <summary>Adiciona o endereço digitado; devolve o erro para mostrar junto ao campo, ou null.</summary>
        internal string? AddTypedAddress()
        {
            if (!Servers.AddFavorite(_newAddress, out ServerEntry? entry, out string? error)) return error;
            _newAddress = "";
            Selected = entry;
            SaveFavorites();
            return null;
        }

        internal void RemoveSelected()
        {
            if (Selected == null) return;
            Servers.Remove(Selected);
            Selected = null;
            SaveFavorites();
        }

        void SaveFavorites() => _saved.Gravar(FavoritesKey, Servers.FavoriteTexts.ToArray());

        void Resolve(ServerEntry entry)
        {
            string host = entry.Address.Host;
            Task.Run(async () =>
            {
                IPAddress? address = null;
                try
                {
                    IPAddress[] all = await Dns.GetHostAddressesAsync(host).ConfigureAwait(false);
                    address = all.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork) ?? all.FirstOrDefault();
                }
                catch (SocketException e)
                {
                    MelonLogger.Msg($"[Multiplayer] {host}: {e.SocketErrorCode}");
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    MelonLogger.Warning($"[Multiplayer] {host}: {e.GetType().Name}: {e.Message}");
                }
                Telas.NaThreadPrincipal(() => Servers.Resolved(entry, address));
            });
        }

        TelaCheia Build()
        {
            TelaCheia screen = Telas.Criar(PBSLoaderCommonMultiplayerMod.ModName, "servidores", "Servidores");
            screen.Trilha = "Multiplayer";
            screen.Etapas = Steps;
            screen.Etapa = 0;
            screen.Lista(() => Servers.Entries, e => e.Info?.ServerName ?? e.Address.ToString(), e => Selected = e, e => e == Selected,
                    Summary, "Nenhum servidor. Adicione um pelo endereço ou abra um servidor na rede local.", busca: true)
                .Situacao(() => null, () => _transportError)
                .AcaoDaLista("Atualizar", Refresh)
                .Previa(() => null, () => Selected == null ? "Escolha um servidor" : Selected.Info?.MapName ?? Selected.Address.ToString())
                .Voltar(() => screen.Fechar())
                .Avancar(() => "Ver conteúdo", () => Blocker() == null, OpenSelectedContent)
                .Status(() => Blocker() ?? $"{Selected!.Info!.ServerName}: {Selected.Info.Players}/{Selected.Info.MaxPlayers} jogadores");
            BuildDetails(screen.Detalhes);
            return screen;
        }

        void BuildDetails(Painel details)
        {
            details.Se(() => Selected != null)
                .Secao("Servidor")
                .Valor("Endereço", () => Selected!.Address.ToString())
                .Valor("Situação", () => StateText(Selected!))
                .Valor("Mapa", () => Selected!.Info?.MapName ?? "—")
                .Valor("Jogadores", () => Selected!.Info == null ? "—" : $"{Selected.Info.Players}/{Selected.Info.MaxPlayers}")
                .Valor("Ping", () => Selected!.PingMs is int ms ? $"{ms} ms" : "—")
                .Valor("Senha", () => Selected!.Info == null ? "—" : Selected.Info.PasswordRequired ? "sim" : "não")
                .Valor("Conteúdo para baixar", () => Selected!.Info == null ? "—" : Selected.Info.CatalogSha256 == null ? "não" : "sim")
                .Valor("Identidade", () => IdentityText(Selected!))
                .Botao("Lista", RemoveSelected, "Tirar da lista")
                .FimSe()
                .Se(() => HasKeyMismatch(Selected))
                .Botao("Chave alterada", ConfirmNewIdentity, "Aceitar nova chave")
                .FimSe()
                .Se(() => Selected?.Info?.PasswordRequired == true)
                .Campo("Senha", () => Password, v => Password = v ?? "", "pedida por este servidor; não fica salva")
                .FimSe()
                .Secao("Você")
                .Campo("Seu nome", () => _playerName, v => PlayerName = v, $"como os outros jogadores veem você (até {Protocol.ProtocolLimits.MaxNameChars} letras)",
                    v => TextRules.NormalizePlayerName(v) == null ? "Nome vazio, longo demais ou com caractere inválido." : null)
                .Secao("Adicionar por endereço")
                .Campo("Endereço", () => _newAddress, v => NewAddress = v, "nome:porta, IP:porta ou [IPv6]:porta; sem porta usa 7777",
                    v => string.IsNullOrWhiteSpace(v) || ServerAddress.TryParse(v, out _, out _) ? null : Error(v))
                .Botao("Servidor", () => { string? e = AddTypedAddress(); if (e != null) NotifyAddressRejected(e); }, "Adicionar");
        }

        static string? Error(string text)
        {
            ServerAddress.TryParse(text, out _, out string? error);
            return error;
        }

        static void NotifyAddressRejected(string text) =>
            PBSLoaderCommonUtils.Interface.Avisos.Notificar(PBSLoaderCommonMultiplayerMod.ModName, "endereco", PBSLoaderCommonUtils.Interface.Gravidade.Aviso,
                "Endereço não adicionado", text);

        void OpenSelectedContent()
        {
            if (Selected?.Info == null || HasKeyMismatch(Selected)) return;
            _trust.Trust(Selected.Address.ToString(), Selected.Info.ServerPublicKey);
            _openContent(Selected);
        }

        bool HasKeyMismatch(ServerEntry? entry) =>
            entry is { State: ServerState.Online, Info: not null }
            && _trust.Check(entry.Address.ToString(), entry.Info.ServerPublicKey).Outcome == TrustOutcome.Mismatch;

        string IdentityText(ServerEntry entry)
        {
            if (entry.Info == null) return "—";
            TrustCheck check = _trust.Check(entry.Address.ToString(), entry.Info.ServerPublicKey);
            string shown = ServerIdentity.ShortFingerprintOf(check.PresentedFingerprint);
            return check.Outcome switch
            {
                TrustOutcome.Trusted => $"{shown} (confirmada)",
                TrustOutcome.Mismatch => $"ALTERADA! Nova: {shown} · Antes: {ServerIdentity.ShortFingerprintOf(check.SavedFingerprint!)}",
                _ => $"{shown} (primeiro acesso)",
            };
        }

        void ConfirmNewIdentity()
        {
            ServerEntry? entry = Selected;
            if (entry?.Info == null) return;
            TrustCheck check = _trust.Check(entry.Address.ToString(), entry.Info.ServerPublicKey);
            if (check.Outcome != TrustOutcome.Mismatch) return;
            Telas.Confirmar(
                "A chave do servidor mudou",
                $"O servidor {entry.Address} apresentou outra chave.\n" +
                $"Anterior: {ServerIdentity.ShortFingerprintOf(check.SavedFingerprint!)}\n" +
                $"Nova: {ServerIdentity.ShortFingerprintOf(check.PresentedFingerprint)}\n\n" +
                "Aceite só se você souber que o dono reinstalou ou trocou a chave do servidor.",
                "Aceitar nova chave",
                () => _trust.Trust(entry.Address.ToString(), entry.Info.ServerPublicKey));
        }

        /// <summary>Por que não dá para avançar, ou null.</summary>
        internal string? Blocker()
        {
            if (_transportError != null) return _transportError;
            if (Selected == null) return "Escolha um servidor na lista.";
            return Selected.State switch
            {
                ServerState.Online when Selected.Info!.CatalogSha256 == null => "Este servidor não oferece mapa e ônibus para baixar.",
                ServerState.Online when HasKeyMismatch(Selected) => "A chave deste servidor mudou desde a última vez. Confira com o dono ou aceite a nova chave nos detalhes.",
                ServerState.Online => null,
                ServerState.Incompatible => "O servidor usa outra versão do multiplayer. Atualize o mod ou peça ao dono do servidor.",
                ServerState.NoResponse => "O servidor não respondeu. Confira o endereço e a porta, ou tente Atualizar.",
                ServerState.NotFound => "Esse nome não foi encontrado. Confira o endereço.",
                _ => "Consultando o servidor…",
            };
        }

        static string Summary(ServerEntry e)
        {
            string lan = e.Origin == ServerOrigin.Lan ? " · rede local" : "";
            if (e.State == ServerState.Online && e.Info != null)
                return $"{e.Info.MapName} · {e.Info.Players}/{e.Info.MaxPlayers} · {e.PingMs} ms{lan}";
            return StateText(e) + lan;
        }

        static string StateText(ServerEntry e) => e.State switch
        {
            ServerState.Resolving => "Procurando o endereço…",
            ServerState.Querying => "Consultando…",
            ServerState.Online => "No ar",
            ServerState.NoResponse => "Sem resposta",
            ServerState.Incompatible => "Versão diferente",
            _ => "Nome não encontrado",
        };

        public void Dispose() => _transport.Dispose();
    }
}
