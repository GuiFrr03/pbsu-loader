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
        internal static readonly string[] Steps = { "Servidor", "Veículo", "Pintura", "Linha" };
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

        internal void SaveSelectedAsFavorite()
        {
            if (Selected == null || Selected.Origin == ServerOrigin.Favorite) return;
            if (!Servers.AddFavorite(Selected.Address.ToString(), out ServerEntry? entry, out string? error))
            {
                if (error != null) NotifyAddressRejected(error);
                return;
            }
            Selected = entry;
            SaveFavorites();
        }

        internal void RemoveSelected()
        {
            if (Selected == null) return;
            Servers.Remove(Selected);
            Selected = null;
            SaveFavorites();
        }

        internal void OpenAddServerModal()
        {
            Telas.PedirTexto(
                "Adicionar servidor",
                "Digite o endereço do servidor para salvar nos favoritos.\nSem porta, usa a porta padrão 7777.",
                "ex.: jogar.exemplo.com ou 192.168.0.10:7777",
                "",
                "Adicionar",
                ValidateNewAddress,
                text =>
                {
                    if (!Servers.AddFavorite(text, out ServerEntry? entry, out string? error))
                    {
                        if (error != null) NotifyAddressRejected(error);
                        return;
                    }
                    Selected = entry;
                    SaveFavorites();
                },
                icone: Icones.Globo);
        }

        string? ValidateNewAddress(string? text)
        {
            if (!ServerAddress.TryParse(text, out ServerAddress? address, out string? error)) return error;
            if (Servers.Entries.Any(e => e.Origin == ServerOrigin.Favorite && e.Address == address))
                return "Esse servidor já está nos favoritos.";
            if (Servers.Entries.Count(e => e.Origin == ServerOrigin.Favorite) >= ServerList.MaxFavorites)
                return $"A lista já tem {ServerList.MaxFavorites} favoritos; remova algum antes.";
            return null;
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
                    Summary, "Nenhum servidor na lista. Clique em Adicionar ou abra um servidor na rede local.", busca: true)
                .Situacao(() => null, () => _transportError)
                .AcaoDaLista("Adicionar", OpenAddServerModal, Icones.Adicionar, destaque: true)
                .AcaoDaLista("Atualizar", Refresh, Icones.Atualizar)
                .Previa(() => null, () => "Escolha um servidor na lista ou clique em Adicionar")
                .Resumo(BuildServerHero, "Servidor")
                .Voltar(() => screen.Fechar())
                .Avancar(() => "Escolher ônibus", () => Blocker() == null, OpenSelectedContent)
                .Status(() => Blocker() ?? $"{Selected!.Info!.ServerName}: {Selected.Info.Players}/{Selected.Info.MaxPlayers} jogadores");
            BuildDetails(screen.Detalhes);
            return screen;
        }

        ResumoCentral? BuildServerHero()
        {
            ServerEntry? entry = Selected;
            if (entry == null) return null;

            string origin = entry.Origin == ServerOrigin.Favorite ? "Favorito" : "Rede local";
            string title = entry.Info?.ServerName ?? entry.Address.ToString();
            string subtitle = entry.Info != null
                ? $"Mapa: {entry.Info.MapName}  ·  {entry.Address}"
                : entry.Address.ToString();

            (string, string)[] metrics =
            {
                ("Situação", StateText(entry)),
                ("Jogadores", entry.Info == null ? "—" : $"{entry.Info.Players}/{entry.Info.MaxPlayers}"),
                ("Ping", entry.PingMs is int ms ? $"{ms} ms" : "—"),
                ("Acesso", entry.Info == null ? "—" : entry.Info.PasswordRequired ? "Com senha" : "Aberto"),
            };

            string? highlight;
            bool alert = false;
            if (HasKeyMismatch(entry))
            {
                alert = true;
                highlight = $"Identidade alterada! {IdentityText(entry)}. Confira com o dono antes de aceitar nos detalhes.";
            }
            else if (entry.State == ServerState.Online && entry.Info != null)
            {
                string content = entry.Info.CatalogSha256 != null ? "disponível para baixar" : "indisponível";
                highlight = $"Identidade: {IdentityText(entry)}  ·  Conteúdo: {content}";
            }
            else if (entry.State is ServerState.NoResponse or ServerState.Incompatible or ServerState.NotFound)
            {
                alert = true;
                highlight = Blocker();
            }
            else
            {
                highlight = "Consultando informações do servidor…";
            }

            return new ResumoCentral(origin, title, subtitle, metrics, highlight, alert);
        }

        void BuildDetails(Painel details)
        {
            details.Secao("Seu perfil")
                .Campo("Seu nome", () => _playerName, v => PlayerName = v,
                    $"até {Protocol.ProtocolLimits.MaxNameChars} letras",
                    v => TextRules.NormalizePlayerName(v) == null ? "Nome vazio, longo demais ou com caractere inválido." : null)
                .Se(() => Selected?.Info?.PasswordRequired == true)
                .Secao("Acesso")
                .Campo("Senha", () => Password, v => Password = v ?? "", "pedida por este servidor; não fica salva")
                .FimSe()
                .Se(() => HasKeyMismatch(Selected))
                .Secao("Segurança")
                .Texto(() => "A chave de identidade mudou desde a última conexão.")
                .Botoes(("Aceitar nova chave", ConfirmNewIdentity))
                .FimSe()
                .Se(() => Selected != null)
                .Secao("Servidor selecionado")
                .Valor("Endereço", () => Selected!.Address.ToString())
                .Valor("Origem", () => Selected!.Origin == ServerOrigin.Favorite ? "Favorito" : "Rede local")
                .Valor("Identidade", () => IdentityShortText(Selected!))
                .FimSe()
                .Se(() => Selected?.Origin == ServerOrigin.Lan)
                .Botoes(("Salvar favorito", SaveSelectedAsFavorite))
                .FimSe()
                .Se(() => Selected?.Origin == ServerOrigin.Favorite)
                .Botoes(("Remover dos favoritos", RemoveSelected))
                .FimSe();
        }

        string IdentityShortText(ServerEntry entry)
        {
            if (entry.Info == null) return "—";
            TrustCheck check = _trust.Check(entry.Address.ToString(), entry.Info.ServerPublicKey);
            return check.Outcome switch
            {
                TrustOutcome.Trusted => "Confirmada",
                TrustOutcome.Mismatch => "Alterada!",
                _ => "Primeiro acesso",
            };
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
