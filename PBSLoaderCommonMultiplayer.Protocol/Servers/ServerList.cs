using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Servers
{
    /// <summary>De onde a entrada veio. Um favorito achado também na rede local ou no diretório continua favorito.</summary>
    public enum ServerOrigin
    {
        /// <summary>Adicionada pelo jogador e guardada.</summary>
        Favorite,

        /// <summary>Respondeu ao broadcast; some ao fechar a lista.</summary>
        Lan,

        /// <summary>Anunciada no diretório público de servidores.</summary>
        Public,
    }

    /// <summary>Situação de uma entrada da lista.</summary>
    public enum ServerState
    {
        /// <summary>Esperando o nome virar IP.</summary>
        Resolving,

        /// <summary>Consulta enviada, sem resposta ainda.</summary>
        Querying,

        /// <summary>Respondeu com a mesma versão de protocolo.</summary>
        Online,

        /// <summary>Não respondeu dentro de <see cref="ServerList.QueryTimeoutMs"/>.</summary>
        NoResponse,

        /// <summary>Respondeu com outra versão de protocolo; não dá para entrar.</summary>
        Incompatible,

        /// <summary>O nome não resolveu para nenhum IP.</summary>
        NotFound,
    }

    /// <summary>Um servidor da lista. Só a <see cref="ServerList"/> muda os campos.</summary>
    public sealed class ServerEntry
    {
        internal ServerEntry(ServerAddress address, ServerOrigin origin)
        {
            Address = address;
            Origin = origin;
        }

        /// <summary>Endereço como foi digitado ou como respondeu na rede local.</summary>
        public ServerAddress Address { get; }

        /// <summary>De onde veio.</summary>
        public ServerOrigin Origin { get; internal set; }

        /// <summary>IP e porta para onde a consulta vai; null até resolver.</summary>
        public IPEndPoint? EndPoint { get; internal set; }

        /// <summary>Situação atual.</summary>
        public ServerState State { get; internal set; } = ServerState.Resolving;

        /// <summary>Última resposta; fica visível durante uma nova consulta.</summary>
        public InfoResponse? Info { get; internal set; }

        /// <summary>Metadados anunciados pelo diretório público (usados enquanto a consulta UDP direta ainda não respondeu).</summary>
        public DirectoryServer? DirectoryInfo { get; internal set; }

        /// <summary>Tempo de ida e volta da última resposta, em milissegundos.</summary>
        public int? PingMs { get; internal set; }

        internal bool ResolveStarted;
        internal bool Pending;
        internal uint Token;
        internal long SentAtMs = long.MinValue;
        internal long NextQueryAtMs = long.MaxValue;
    }

    /// <summary>
    /// Lista de servidores sem rede nem threads: quem chama envia as consultas que ela devolve, resolve os nomes e entrega as
    /// respostas, tudo na mesma thread. O relógio vem de fora para os testes.
    /// </summary>
    public sealed class ServerList
    {
        /// <summary>Prazo de resposta de uma consulta.</summary>
        public const int QueryTimeoutMs = 2000;

        /// <summary>
        /// Intervalo mínimo entre duas consultas ao mesmo servidor. O servidor responde no máximo 5 seguidas por endereço e
        /// recupera 1 por segundo; com 2 s a lista nunca esgota esse limite sozinha.
        /// </summary>
        public const int MinRequeryMs = 2000;

        /// <summary>Máximo de favoritos guardados.</summary>
        public const int MaxFavorites = 64;

        /// <summary>Máximo de entradas vindas da rede local, contra uma rede que responda com endereços sem fim.</summary>
        public const int MaxLanEntries = 64;

        /// <summary>Máximo de entradas vindas do diretório público.</summary>
        public const int MaxPublicEntries = DirectoryProtocol.MaxServers;

        readonly Func<long> _nowMs;
        readonly Func<uint> _nextToken;
        readonly List<ServerEntry> _entries = new();
        uint _broadcastToken;
        long _broadcastSentAtMs;

        /// <param name="nowMs">Relógio monotônico em milissegundos.</param>
        /// <param name="nextToken">Gerador de tokens das consultas; zero não é usado.</param>
        public ServerList(Func<long> nowMs, Func<uint> nextToken)
        {
            _nowMs = nowMs ?? throw new ArgumentNullException(nameof(nowMs));
            _nextToken = nextToken ?? throw new ArgumentNullException(nameof(nextToken));
        }

        /// <summary>As entradas, favoritos primeiro, na ordem em que entraram.</summary>
        public IReadOnlyList<ServerEntry> Entries => _entries;

        /// <summary>Textos dos favoritos, para guardar.</summary>
        public IReadOnlyList<string> FavoriteTexts =>
            _entries.Where(e => e.Origin == ServerOrigin.Favorite).Select(e => e.Address.ToString()).ToList();

        /// <summary>Carrega favoritos guardados; textos inválidos, repetidos ou além de <see cref="MaxFavorites"/> são ignorados.</summary>
        public void LoadFavorites(IEnumerable<string>? texts)
        {
            foreach (string text in texts ?? Enumerable.Empty<string>()) AddFavorite(text, out _, out _);
        }

        /// <summary>
        /// Adiciona um favorito. Um servidor já achado na rede local vira favorito. Falha com o motivo em
        /// <paramref name="error"/> se o texto for inválido, se já for favorito ou se a lista estiver cheia.
        /// </summary>
        public bool AddFavorite(string? text, out ServerEntry? entry, out string? error)
        {
            entry = null;
            if (!ServerAddress.TryParse(text, out ServerAddress? address, out error)) return false;
            ServerEntry? existing = _entries.FirstOrDefault(e => e.Address == address);
            if (existing?.Origin == ServerOrigin.Favorite)
            {
                error = "Esse servidor já está na lista.";
                return false;
            }
            if (_entries.Count(e => e.Origin == ServerOrigin.Favorite) >= MaxFavorites)
            {
                error = $"A lista já tem {MaxFavorites} servidores; tire algum antes.";
                return false;
            }
            if (existing != null)
            {
                _entries.Remove(existing);
                existing.Origin = ServerOrigin.Favorite;
                entry = existing;
            }
            else
            {
                entry = new ServerEntry(address!, ServerOrigin.Favorite);
                if (IPAddress.TryParse(address!.Host, out IPAddress? ip)) Resolved(entry, ip);
            }
            _entries.Insert(_entries.Count(e => e.Origin == ServerOrigin.Favorite), entry);
            return true;
        }

        /// <summary>Tira a entrada da lista.</summary>
        public void Remove(ServerEntry entry) => _entries.Remove(entry);

        /// <summary>
        /// Incorpora a lista recebida do diretório público: atualiza metadados, remove entradas públicas que saíram do ar
        /// e agenda consulta UDP direta nos novos servidores sem duplicar favoritos nem entradas da rede local.
        /// </summary>
        public void ApplyDirectory(IReadOnlyList<DirectoryServer> servers)
        {
            if (servers == null) throw new ArgumentNullException(nameof(servers));
            long now = _nowMs();

            var incomingAddresses = new HashSet<ServerAddress>(servers.Select(s => s.Address));
            var incomingFingerprints = new HashSet<string>(servers.Select(s => s.Fingerprint), StringComparer.OrdinalIgnoreCase);

            _entries.RemoveAll(e => e.Origin == ServerOrigin.Public
                && !incomingAddresses.Contains(e.Address)
                && (e.DirectoryInfo == null || !incomingFingerprints.Contains(e.DirectoryInfo.Fingerprint)));

            foreach (DirectoryServer item in servers)
            {
                ServerEntry? existing = _entries.FirstOrDefault(e => e.Address == item.Address)
                    ?? FindByIdentity(item.PublicKey, item.Address.Port);
                if (existing != null)
                {
                    existing.DirectoryInfo = item;
                    if (existing.Origin == ServerOrigin.Public && existing.State == ServerState.NoResponse && existing.EndPoint != null && !existing.Pending)
                        existing.NextQueryAtMs = existing.SentAtMs == long.MinValue ? now : Math.Max(now, existing.SentAtMs + MinRequeryMs);
                    continue;
                }

                if (_entries.Count(e => e.Origin == ServerOrigin.Public) >= MaxPublicEntries) break;
                var entry = new ServerEntry(item.Address, ServerOrigin.Public) { DirectoryInfo = item };
                if (IPAddress.TryParse(item.Address.Host, out IPAddress? ip)) Resolved(entry, ip);
                _entries.Add(entry);
            }
        }

        /// <summary>Entradas cujo nome precisa virar IP. Cada uma aparece uma vez; a resposta volta por <see cref="Resolved"/>.</summary>
        public IReadOnlyList<ServerEntry> TakeResolves()
        {
            var due = _entries.Where(e => e.State == ServerState.Resolving && !e.ResolveStarted).ToList();
            foreach (ServerEntry e in due) e.ResolveStarted = true;
            return due;
        }

        /// <summary>Resultado da resolução; null quando o nome não existe.</summary>
        public void Resolved(ServerEntry entry, IPAddress? address)
        {
            entry.ResolveStarted = false;
            if (address == null)
            {
                entry.State = ServerState.NotFound;
                return;
            }
            entry.EndPoint = new IPEndPoint(Normalize(address), entry.Address.Port);
            entry.State = ServerState.Querying;
            entry.NextQueryAtMs = _nowMs();
        }

        /// <summary>Consultas a enviar agora, uma por servidor em dia; cada uma marca a entrada como pendente.</summary>
        public IReadOnlyList<(IPEndPoint Target, byte[] Packet)> TakeDueQueries()
        {
            long now = _nowMs();
            var queries = new List<(IPEndPoint, byte[])>();
            foreach (ServerEntry e in _entries)
            {
                if (e.EndPoint == null || e.Pending || now < e.NextQueryAtMs) continue;
                e.Pending = true;
                e.Token = NewToken();
                e.SentAtMs = now;
                e.NextQueryAtMs = long.MaxValue;
                if (e.Info == null || e.State == ServerState.NoResponse) e.State = ServerState.Querying;
                queries.Add((e.EndPoint, new InfoRequest(e.Token).Encode()));
            }
            return queries;
        }

        /// <summary>Consulta para o broadcast na rede local. As respostas dentro do prazo entram como <see cref="ServerOrigin.Lan"/>.</summary>
        public byte[] TakeBroadcast()
        {
            _broadcastToken = NewToken();
            _broadcastSentAtMs = _nowMs();
            return new InfoRequest(_broadcastToken).Encode();
        }

        /// <summary>
        /// Entrega um pacote recebido de <paramref name="from"/>. Só vale se o token casar com uma consulta pendente desse
        /// endereço ou com o broadcast em curso; devolve se o pacote foi aceito.
        /// </summary>
        public bool Receive(IPEndPoint from, ReadOnlySpan<byte> packet)
        {
            InfoResponse response;
            try
            {
                response = InfoResponse.Decode(packet);
            }
            catch (MalformedPacketException)
            {
                return false;
            }
            if (response.ProtocolVersion == ProtocolLimits.Version
                && !ServerIdentity.VerifyInfo(response.ServerPublicKey, response.Token, response.ProtocolVersion, response.CatalogSha256, response.Signature))
            {
                return false;
            }
            var source = new IPEndPoint(Normalize(from.Address), from.Port);
            long now = _nowMs();
            ServerEntry? asked = _entries.FirstOrDefault(e => e.Pending && e.Token == response.Token && source.Equals(e.EndPoint));
            if (asked != null)
            {
                Apply(asked, response, now - asked.SentAtMs);
                if (asked.Origin == ServerOrigin.Favorite) RemoveNonFavoriteDuplicates(asked);
                return true;
            }
            if (_broadcastToken == 0 || response.Token != _broadcastToken || now - _broadcastSentAtMs > QueryTimeoutMs) return false;
            ServerEntry? known = _entries.FirstOrDefault(e => source.Equals(e.EndPoint));
            if (known == null)
            {
                // Um servidor local responde por várias interfaces (loopback, LAN, virtual) com a mesma chave e porta.
                if (HasEntryWithSameIdentity(response, source.Port)) return false;
                if (_entries.Count(e => e.Origin == ServerOrigin.Lan) >= MaxLanEntries) return false;
                known = new ServerEntry(new ServerAddress(source.Address.ToString(), source.Port), ServerOrigin.Lan) { EndPoint = source };
                _entries.Add(known);
            }
            known.Pending = false;
            Apply(known, response, now - _broadcastSentAtMs);
            return true;
        }

        ServerEntry? FindByIdentity(byte[] publicKey, int port) =>
            _entries.FirstOrDefault(e => e.Address.Port == port
                && ((e.Info is { ProtocolVersion: ProtocolLimits.Version } info && info.ServerPublicKey.AsSpan().SequenceEqual(publicKey))
                    || (e.DirectoryInfo != null && e.DirectoryInfo.PublicKey.AsSpan().SequenceEqual(publicKey))));

        bool HasEntryWithSameIdentity(InfoResponse response, int port)
        {
            if (response.ProtocolVersion != ProtocolLimits.Version) return false;
            return FindByIdentity(response.ServerPublicKey, port) != null;
        }

        void RemoveNonFavoriteDuplicates(ServerEntry favorite)
        {
            if (favorite.Info is not { ProtocolVersion: ProtocolLimits.Version } info) return;
            _entries.RemoveAll(e => e.Origin != ServerOrigin.Favorite
                && e.Address.Port == favorite.Address.Port
                && ((e.Info is { ProtocolVersion: ProtocolLimits.Version } other && other.ServerPublicKey.AsSpan().SequenceEqual(info.ServerPublicKey))
                    || (e.DirectoryInfo != null && e.DirectoryInfo.PublicKey.AsSpan().SequenceEqual(info.ServerPublicKey))));
        }

        /// <summary>Marca como sem resposta as consultas vencidas. Chamar a cada quadro.</summary>
        public void Tick()
        {
            long now = _nowMs();
            foreach (ServerEntry e in _entries)
            {
                if (!e.Pending || now - e.SentAtMs <= QueryTimeoutMs) continue;
                e.Pending = false;
                e.State = ServerState.NoResponse;
                e.PingMs = null;
            }
        }

        /// <summary>
        /// Pede nova consulta de todas as entradas, respeitando <see cref="MinRequeryMs"/> desde a última, e nova resolução
        /// dos nomes que não foram achados.
        /// </summary>
        public void Refresh()
        {
            long now = _nowMs();
            foreach (ServerEntry e in _entries)
            {
                // Um nome sem resposta pode ter mudado de IP (DNS dinâmico): resolve de novo.
                if (e.State == ServerState.NotFound || (e.State == ServerState.NoResponse && !IPAddress.TryParse(e.Address.Host, out _)))
                {
                    e.State = ServerState.Resolving;
                    continue;
                }
                if (e.EndPoint == null || e.Pending) continue;
                e.NextQueryAtMs = e.SentAtMs == long.MinValue ? now : Math.Max(now, e.SentAtMs + MinRequeryMs);
            }
        }

        void Apply(ServerEntry entry, InfoResponse response, long rtt)
        {
            entry.Pending = false;
            entry.Info = response;
            entry.PingMs = (int)Math.Min(int.MaxValue, Math.Max(0, rtt));
            entry.State = response.ProtocolVersion == ProtocolLimits.Version ? ServerState.Online : ServerState.Incompatible;
        }

        uint NewToken()
        {
            uint token;
            do token = _nextToken();
            while (token == 0);
            return token;
        }

        static IPAddress Normalize(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
    }
}
