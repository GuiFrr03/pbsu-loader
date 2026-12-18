using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using MelonLoader;
using PBSLoaderCommonInterface;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using PBSLoaderCommonUtils;
using PBSLoaderCommonUtils.Partida;

namespace PBSLoaderCommonMultiplayer.Client
{
    internal sealed class ServerScreen : IDisposable
    {
        internal static readonly string[] Steps = { "Servidor", "Ônibus", "Pintura", "Linha" };
        const string FavoritesKey = "favoritos";
        const string NameKey = "nome";
        const string DefaultName = "Jogador";

        enum ServerFilter
        {
            All = 0,
            Public = 1,
            Favorite = 2,
            Lan = 3,
        }

        static readonly Stopwatch Clock = Stopwatch.StartNew();

        readonly Gaveta _saved;
        readonly ServerTrustStore _trust;
        readonly ServerQueryTransport _transport;
        readonly Action<ServerEntry> _openContent;
        readonly Action _openCreatePrivateRoom;
        readonly Func<string> _directoryUrl;
        readonly HttpClient _http;
        readonly Dictionary<string, bool> _localMapCheckCache = new(StringComparer.OrdinalIgnoreCase);
        CancellationTokenSource? _directoryCts;
        ServerFilter _filter = ServerFilter.All;
        bool _directoryLoading;
        string? _directoryError;
        string _newAddress = "";
        string _playerName;
        string? _transportError;

        internal ServerScreen(ServerTrustStore trust, Action<ServerEntry> openContent, Func<string>? directoryUrl = null, Action? openCreatePrivateRoom = null)
        {
            _trust = trust;
            _openContent = openContent;
            _openCreatePrivateRoom = openCreatePrivateRoom ?? (() => { });
            _directoryUrl = directoryUrl ?? (() => DirectoryProtocol.DefaultDirectoryUrl);
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("PBSLoaderCommonMultiplayer/0.5.0");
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

        /// <summary>Abre a tela com o servidor do convite do Discord selecionado; devolve o motivo se não der.</summary>
        internal string? OpenForAddress(ServerAddress address)
        {
            ServerEntry? entry = Servers.Entries.FirstOrDefault(e => e.Address == address);
            if (entry == null && !Servers.AddFavorite(address.ToString(), out entry, out string? error)) return error;
            Selected = entry;
            Open();
            return null;
        }

        internal void Refresh()
        {
            _localMapCheckCache.Clear();
            Servers.Refresh();
            if (_transportError == null) _transport.Broadcast(Servers.TakeBroadcast(), ServerAddress.DefaultPort);
            FetchDirectory();
        }

        void FetchDirectory()
        {
            _directoryCts?.Cancel();
            _directoryCts?.Dispose();
            _directoryCts = null;

            string url = (_directoryUrl() ?? "").Trim();
            if (url.Length == 0)
            {
                _directoryLoading = false;
                _directoryError = null;
                Servers.ApplyDirectory(Array.Empty<DirectoryServer>());
                return;
            }
            if (!DirectoryProtocol.IsValidDirectoryUrl(url))
            {
                _directoryLoading = false;
                _directoryError = "URL do diretório público inválida nas preferências.";
                return;
            }

            var cts = new CancellationTokenSource();
            _directoryCts = cts;
            _directoryLoading = true;
            _directoryError = null;
            CancellationToken token = cts.Token;

            Task.Run(async () =>
            {
                try
                {
                    IReadOnlyList<DirectoryServer> list = await DirectoryClient.FetchAsync(_http, url, token).ConfigureAwait(false);
                    Telas.NaThreadPrincipal(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        _directoryLoading = false;
                        _directoryError = null;
                        Servers.ApplyDirectory(list);
                    });
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    MelonLogger.Warning($"[Multiplayer] Diretório ({url}): {e.GetType().Name}: {e.Message}");
                    Telas.NaThreadPrincipal(() =>
                    {
                        if (token.IsCancellationRequested) return;
                        _directoryLoading = false;
                        _directoryError = "Lista pública indisponível no momento.";
                    });
                }
            });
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

        internal void OpenProfileModal(Action? onConfirmed = null)
        {
            Telas.PedirTexto(
                "Seu nome no multiplayer",
                $"Este nome aparece acima do seu ônibus e na lista de jogadores (até {Protocol.ProtocolLimits.MaxNameChars} caracteres).",
                "ex.: MotoristaSP",
                _playerName,
                "Salvar nome",
                ValidatePlayerName,
                text =>
                {
                    PlayerName = (text ?? "").Trim();
                    onConfirmed?.Invoke();
                },
                icone: Icones.Contato);
        }

        static string? ValidatePlayerName(string? text) =>
            TextRules.NormalizePlayerName(text ?? "") == null
                ? $"Digite de 1 a {Protocol.ProtocolLimits.MaxNameChars} caracteres válidos (sem caracteres de controle)."
                : null;

        internal bool IsNameValid() => TextRules.NormalizePlayerName(_playerName) != null;

        internal bool IsDefaultName() => string.Equals(_playerName.Trim(), DefaultName, StringComparison.OrdinalIgnoreCase);

        string PlayerNameDisplay() => IsNameValid() ? _playerName.Trim() : "(nome inválido)";

        void TryOpenCreatePrivateRoom()
        {
            if (!IsNameValid())
            {
                OpenProfileModal(_openCreatePrivateRoom);
                return;
            }
            _openCreatePrivateRoom();
        }

        void ConfirmRemoveSelected()
        {
            ServerEntry? entry = Selected;
            if (entry == null || entry.Origin != ServerOrigin.Favorite) return;
            string name = entry.Info?.ServerName ?? entry.DirectoryInfo?.Name ?? entry.Address.ToString();
            Telas.Confirmar(
                "Remover dos favoritos",
                $"Deseja remover \"{name}\" ({entry.Address}) da sua lista de favoritos?",
                "Remover",
                RemoveSelected);
        }

        internal void OpenAddServerModal()
        {
            Telas.PedirTexto(
                "Adicionar servidor ou sala por IP",
                "Digite o endereço de um servidor dedicado ou o IP que um amigo enviou da sala privada.\nSem porta, usa a porta padrão 7777.",
                "ex.: jogar.exemplo.com ou 26.10.20.30:7777",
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

        IReadOnlyList<ServerEntry> FilteredEntries() => _filter switch
        {
            ServerFilter.Public => Servers.Entries.Where(e => e.Origin == ServerOrigin.Public).ToList(),
            ServerFilter.Favorite => Servers.Entries.Where(e => e.Origin == ServerOrigin.Favorite).ToList(),
            ServerFilter.Lan => Servers.Entries.Where(e => e.Origin == ServerOrigin.Lan).ToList(),
            _ => Servers.Entries,
        };

        int CountOrigin(ServerOrigin origin) => Servers.Entries.Count(e => e.Origin == origin);

        string EmptyListMessage() => _filter switch
        {
            ServerFilter.Public => _directoryError != null
                ? "Lista pública indisponível no momento. Tente Atualizar ou use Favoritos / LAN."
                : "Nenhum servidor público listado agora. Clique em Atualizar ou crie uma sala privada.",
            ServerFilter.Favorite => "Nenhum servidor favorito salvo. Clique em Adicionar IP ou salve um servidor da lista.",
            ServerFilter.Lan => "Nenhuma sala ou servidor encontrado na rede local (LAN, Radmin VPN ou Hamachi).",
            _ => "Nenhum servidor encontrado. Clique em Criar sala, Adicionar IP ou Atualizar.",
        };

        TelaCheia Build()
        {
            TelaCheia screen = Telas.Criar(PBSLoaderCommonMultiplayerMod.ModName, "servidores", "Servidores");
            screen.Trilha = "Multiplayer";
            screen.Etapas = Steps;
            screen.Etapa = 0;
            screen.Lista(FilteredEntries, e => e.Info?.ServerName ?? e.DirectoryInfo?.Name ?? e.Address.ToString(), e => Selected = e, e => e == Selected,
                    Summary, "Nenhum servidor na lista.", busca: true)
                .Filtros(() => (int)_filter, i => _filter = (ServerFilter)Math.Clamp(i, 0, 3),
                    () => $"Todos ({Servers.Entries.Count})",
                    () => $"Públicos ({CountOrigin(ServerOrigin.Public)})",
                    () => $"Favoritos ({CountOrigin(ServerOrigin.Favorite)})",
                    () => $"LAN ({CountOrigin(ServerOrigin.Lan)})")
                .TextoVazio(EmptyListMessage)
                .Situacao(() => null, () => _transportError)
                .AcaoDaLista("Criar sala", TryOpenCreatePrivateRoom, Icones.Pessoas, destaque: true)
                .AcaoDaLista("Adicionar IP", OpenAddServerModal, Icones.Adicionar)
                .AcaoDaLista("Atualizar", Refresh, Icones.Atualizar)
                .Previa(() => null, () => _directoryLoading
                    ? "Carregando lista pública de servidores…"
                    : "Escolha um servidor na lista ou crie uma sala privada")
                .Resumo(BuildServerHero, "Multiplayer")
                .Voltar(() => screen.Fechar())
                .Avancar(() => Selected != null && IsPrivateRoom(Selected) ? "Escolher meu ônibus" : "Escolher ônibus",
                    () => Blocker() == null, OpenSelectedContent)
                .Status(() => Blocker() ?? $"{Selected!.Info!.ServerName} · {Selected.Info.Players}/{Selected.Info.MaxPlayers} jogadores");
            BuildDetails(screen.Detalhes);
            return screen;
        }

        ResumoCentral? BuildServerHero()
        {
            ServerEntry? entry = Selected;
            if (entry == null)
            {
                int online = Servers.Entries.Count(e => e.State == ServerState.Online);
                (string, string)[] hubMetrics =
                {
                    ("Motorista", PlayerNameDisplay()),
                    ("Servidores no ar", $"{online}/{Servers.Entries.Count}"),
                    ("Dedicados", "Mods automáticos"),
                    ("Sala privada", "Ônibus livres"),
                };
                string hubHighlight;
                bool hubAlert = false;
                if (!IsNameValid())
                {
                    hubAlert = true;
                    hubHighlight = "Seu nome de motorista está inválido. Clique em Alterar nome à direita antes de entrar ou criar uma sala.";
                }
                else if (_directoryError != null)
                {
                    hubAlert = true;
                    hubHighlight = _directoryError + " Favoritos, rede local (LAN / Radmin) e Adicionar IP continuam funcionando.";
                }
                else if (_directoryLoading)
                {
                    hubHighlight = "Consultando lista pública de servidores e rede local…";
                }
                else if (IsDefaultName())
                {
                    hubHighlight = "Dica: clique em Alterar nome à direita para trocar \"Jogador\" pelo seu apelido antes de dirigir com amigos.";
                }
                else
                {
                    hubHighlight = "Selecione um servidor à esquerda para ver detalhes, clique em Adicionar IP para colar o endereço de um amigo ou crie uma Sala Privada P2P.";
                }
                return new ResumoCentral(
                    "Multiplayer",
                    "Servidores e Salas Privadas",
                    "Dirija em servidores dedicados da comunidade ou abra uma sala privada direto com amigos via LAN, Radmin VPN ou Hamachi.",
                    hubMetrics,
                    hubHighlight,
                    hubAlert);
            }

            string origin = IsPrivateRoom(entry) ? "Sala privada (P2P)" : OriginText(entry.Origin);
            string title = entry.Info?.ServerName ?? entry.DirectoryInfo?.Name ?? entry.Address.ToString();
            string? mapName = entry.Info?.MapName ?? entry.DirectoryInfo?.Map;
            string subtitle = !string.IsNullOrEmpty(mapName)
                ? $"Mapa: {mapName}  ·  {entry.Address}"
                : entry.Address.ToString();

            string playersText = entry.Info != null
                ? $"{entry.Info.Players}/{entry.Info.MaxPlayers}"
                : entry.DirectoryInfo != null
                    ? $"{entry.DirectoryInfo.Players}/{entry.DirectoryInfo.MaxPlayers}"
                    : "—";
            string accessText = entry.Info != null
                ? (entry.Info.PasswordRequired ? "Com senha" : "Aberto")
                : entry.DirectoryInfo != null
                    ? (entry.DirectoryInfo.PasswordRequired ? "Com senha" : "Aberto")
                    : "—";

            (string, string)[] metrics =
            {
                ("Situação", StateText(entry)),
                ("Jogadores", playersText),
                ("Ping", entry.PingMs is int ms ? $"{ms} ms" : "—"),
                ("Acesso", accessText),
            };

            string? highlight;
            bool alert = false;
            if (HasKeyMismatch(entry))
            {
                alert = true;
                highlight = $"Identidade alterada! {IdentityText(entry)}. Confira com o dono antes de aceitar à direita.";
            }
            else if (entry.State == ServerState.Online && entry.Info != null)
            {
                if (IsPrivateRoom(entry))
                {
                    bool hasMap = HasLocalMap(entry.Info.MapName);
                    bool missingPassword = entry.Info.PasswordRequired && string.IsNullOrEmpty(Password);
                    alert = !hasMap || missingPassword;
                    highlight = !hasMap
                        ? $"Mapa \"{entry.Info.MapName}\" não encontrado na sua pasta de mapas. Instale esse mapa para entrar nesta sala."
                        : missingPassword
                            ? "Esta sala exige senha. Digite a senha na coluna à direita para continuar."
                            : "Sala privada P2P pronta · Mapa instalado localmente — escolha qualquer ônibus seu.";
                }
                else if (entry.Info.PasswordRequired && string.IsNullOrEmpty(Password))
                {
                    alert = true;
                    highlight = "Este servidor exige senha. Digite a senha na coluna à direita para continuar.";
                }
                else
                {
                    string content = entry.Info.CatalogSha256 != null ? "download automático" : "indisponível";
                    highlight = $"Identidade: {IdentityText(entry)}  ·  Conteúdo: {content}";
                }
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
            details
                .Alerta(
                    () => _directoryLoading ? "Atualizando lista pública de servidores…" : _directoryError,
                    () => _directoryError != null ? NivelAlerta.Aviso : NivelAlerta.Info,
                    () => _directoryError != null ? "Lista pública indisponível" : null)
                .Alerta(
                    () => !IsNameValid()
                        ? "Defina um nome válido antes de entrar em servidores ou criar salas."
                        : IsDefaultName()
                            ? "Você ainda está usando o nome padrão \"Jogador\". Personalize para seus amigos te reconhecerem."
                            : null,
                    () => !IsNameValid() ? NivelAlerta.Perigo : NivelAlerta.Aviso,
                    () => !IsNameValid() ? "Nome inválido" : "Seu apelido")
                .Secao("Seu perfil")
                .Valor("Motorista", PlayerNameDisplay)
                .BotaoAcao("Alterar nome", () => OpenProfileModal(), icone: Icones.Contato)
                .Se(() => Selected?.Info?.PasswordRequired == true)
                .Secao("Acesso protegido")
                .Alerta(() => string.IsNullOrEmpty(Password) ? "Digite a senha pedida por este servidor para liberar a entrada." : null, NivelAlerta.Aviso)
                .Campo("Senha", () => Password, v => Password = v ?? "", "não fica salva no disco")
                .FimSe()
                .Se(() => HasKeyMismatch(Selected))
                .Secao("Segurança")
                .Alerta(() => "A chave de identidade mudou desde a última conexão. Confirme com o dono antes de aceitar.", NivelAlerta.Perigo, "Identidade alterada")
                .BotaoAcao("Revisar e aceitar nova chave", ConfirmNewIdentity, perigo: true, icone: Icones.Alerta)
                .FimSe()
                .Se(() => Selected != null)
                .Secao("Ações do servidor")
                .Valor("Identidade", () => IdentityShortText(Selected!))
                .FimSe()
                .Se(() => Selected != null && Selected.Origin != ServerOrigin.Favorite)
                .BotaoAcao("Salvar nos favoritos", SaveSelectedAsFavorite, icone: Icones.Estrela)
                .FimSe()
                .Se(() => Selected?.Origin == ServerOrigin.Favorite)
                .BotaoAcao("Remover dos favoritos", ConfirmRemoveSelected, perigo: true, icone: Icones.Excluir)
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
            if (!IsNameValid()) return "Defina um nome de motorista válido antes de entrar em um servidor.";
            if (Selected == null) return "Escolha um servidor na lista ou clique em Criar sala.";
            return Selected.State switch
            {
                ServerState.Online when Selected.Info!.CatalogSha256 == null => "Este servidor não oferece mapa e ônibus para baixar.",
                ServerState.Online when IsPrivateRoom(Selected) && !HasLocalMap(Selected.Info!.MapName) =>
                    $"Mapa \"{Selected.Info.MapName}\" não encontrado na sua pasta de mapas. Instale esse mapa para entrar nesta sala.",
                ServerState.Online when HasKeyMismatch(Selected) => "A chave deste servidor mudou desde a última vez. Confira com o dono ou aceite a nova chave à direita.",
                ServerState.Online when Selected.Info!.PasswordRequired && string.IsNullOrEmpty(Password) =>
                    "Este servidor exige senha. Digite a senha na coluna à direita.",
                ServerState.Online => null,
                ServerState.Incompatible => "O servidor usa outra versão do multiplayer. Atualize o mod ou peça ao dono do servidor.",
                ServerState.NoResponse => "O servidor não respondeu. Confira o endereço e a porta, ou tente Atualizar.",
                ServerState.NotFound => "Esse nome não foi encontrado. Confira o endereço.",
                _ => "Consultando o servidor…",
            };
        }

        static bool IsPrivateRoom(ServerEntry? entry) =>
            entry?.Info?.CatalogSha256 is byte[] d && CatalogDigest.IsPrivateRoom(d);

        bool HasLocalMap(string? mapName)
        {
            if (string.IsNullOrWhiteSpace(mapName)) return false;
            if (_localMapCheckCache.TryGetValue(mapName, out bool found)) return found;
            found = LocalModCatalog.FindMap(Caminhos.ModsDeMapas, mapName) != null;
            _localMapCheckCache[mapName] = found;
            return found;
        }

        static string OriginText(ServerOrigin origin) => origin switch
        {
            ServerOrigin.Favorite => "Favorito",
            ServerOrigin.Public => "Público",
            _ => "Rede local",
        };

        static string Summary(ServerEntry e)
        {
            string tag = e.Origin switch
            {
                ServerOrigin.Lan => " · rede local",
                ServerOrigin.Public => " · público",
                _ => "",
            };
            if (e.State == ServerState.Online && e.Info != null)
                return $"{e.Info.MapName} · {e.Info.Players}/{e.Info.MaxPlayers} · {e.PingMs} ms{tag}";
            if (e.DirectoryInfo != null)
                return $"{e.DirectoryInfo.Map} · {e.DirectoryInfo.Players}/{e.DirectoryInfo.MaxPlayers} · {StateText(e)}{tag}";
            return StateText(e) + tag;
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

        public void Dispose()
        {
            _directoryCts?.Cancel();
            _directoryCts?.Dispose();
            _directoryCts = null;
            _http.Dispose();
            _transport.Dispose();
        }
    }
}
