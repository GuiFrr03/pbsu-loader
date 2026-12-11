using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonMultiplayer.Protocol.Messages;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>
    /// Baixa do HTTP de conteúdo de um servidor: o catálogo sempre do próprio servidor (conferido pelo hash anunciado na
    /// rede) e os manifestos e blocos da <c>url_base</c> do catálogo, se houver. Tudo é conferido pelo hash antes de ser
    /// usado, e nenhuma resposta é lida além do tamanho esperado.
    /// </summary>
    public sealed class ContentClient : IDisposable
    {
        public const int MaxParallelDownloads = 4;
        public const int MaxAttempts = 3;

        // Prazo de um pedido inteiro, corpo incluído: um bloco de ~1 MB passa a 9 KB/s. O de conexão vale por endereço, para
        // um IPv6 mudo não impedir o IPv4 seguinte.
        static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromMinutes(2);
        static readonly TimeSpan AddressConnectTimeout = TimeSpan.FromSeconds(5);

        readonly HttpClient _http;
        readonly Uri _server;
        readonly Func<int, TimeSpan> _backoff;
        readonly TimeSpan _requestTimeout;
        Uri _content;

        /// <param name="serverHttpBase">O HTTP do servidor, <c>http://endereço:porta/</c>.</param>
        /// <param name="serverAddress">O endereço do servidor, que decide se a rede local pode ser alcançada.</param>
        public ContentClient(Uri serverHttpBase, IPAddress serverAddress)
            : this(serverHttpBase, CreateHandler(serverAddress), attempt => TimeSpan.FromSeconds(1 << (attempt - 1)))
        {
        }

        internal ContentClient(Uri serverHttpBase, HttpMessageHandler handler, Func<int, TimeSpan> backoff, TimeSpan? requestTimeout = null)
        {
            _requestTimeout = requestTimeout ?? DefaultRequestTimeout;
            _server = WithSlash(serverHttpBase);
            _content = _server;
            _backoff = backoff;
            _http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        }

        /// <summary>
        /// Sem redirecionamento, sem proxy e com cada conexão conferida pela <see cref="ContentAddressPolicy"/> depois do DNS.
        /// </summary>
        public static SocketsHttpHandler CreateHandler(IPAddress serverAddress) => new()
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            UseProxy = false,
            AutomaticDecompression = DecompressionMethods.None,
            MaxConnectionsPerServer = MaxParallelDownloads,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            ConnectCallback = (context, token) => ConnectAllowedAsync(context.DnsEndPoint, serverAddress, token),
        };

        /// <summary>
        /// Conecta ao primeiro endereço permitido que responder. Lança <see cref="ContentRejectedException"/> se nenhum
        /// endereço do nome for permitido e <see cref="HttpRequestException"/> se nenhum permitido responder.
        /// </summary>
        internal static async ValueTask<Stream> ConnectAllowedAsync(DnsEndPoint endPoint, IPAddress serverAddress, CancellationToken token)
        {
            IPAddress[] addresses = IPAddress.TryParse(endPoint.Host, out IPAddress? literal)
                ? new[] { literal }
                : await Dns.GetHostAddressesAsync(endPoint.Host, token).ConfigureAwait(false);
            IPAddress[] allowed = addresses.Where(a => ContentAddressPolicy.IsAllowed(a, serverAddress)).ToArray();
            if (allowed.Length == 0) throw new ContentRejectedException("address not allowed for " + endPoint.Host);
            foreach (IPAddress address in allowed)
            {
                var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(token);
                attempt.CancelAfter(AddressConnectTimeout);
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(address, endPoint.Port), attempt.Token).ConfigureAwait(false);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch (Exception e)
                {
                    socket.Dispose();
                    if (token.IsCancellationRequested || e is not (SocketException or OperationCanceledException)) throw;
                }
            }
            throw new HttpRequestException("no allowed address answered for " + endPoint.Host);
        }

        /// <summary>
        /// Lê o catálogo e confere com o hash anunciado pelo servidor na rede; lança <see cref="ContentIntegrityException"/>
        /// se não bater. Os manifestos e blocos passam a vir da <c>url_base</c> do catálogo, se houver.
        /// </summary>
        public async Task<ContentCatalog> GetCatalogAsync(byte[] announcedDigest, CancellationToken token)
        {
            byte[] bytes = await WithRetriesAsync(() => GetBytesAsync(new Uri(_server, CatalogJson.FileName), CatalogJson.MaxBytes, token), token)
                .ConfigureAwait(false);
            if (!CatalogDigest.Matches(announcedDigest, bytes)) throw new ContentIntegrityException("catalog does not match the server's digest");
            ContentCatalog catalog = CatalogJson.Read(bytes);
            _content = catalog.ContentBaseUrl != null ? WithSlash(new Uri(catalog.ContentBaseUrl)) : _server;
            return catalog;
        }

        /// <summary>Lê o manifesto e confere o hash; lança <see cref="ContentIntegrityException"/> se não bater.</summary>
        public async Task<ContentManifest> GetManifestAsync(string manifestSha256, CancellationToken token)
        {
            if (!ContentHash.IsWellFormed(manifestSha256)) throw new ContentRejectedException("malformed manifest hash");
            var uri = new Uri(_content, "manifestos/" + manifestSha256 + ".json");
            byte[] bytes = await WithRetriesAsync(async () =>
            {
                byte[] data = await GetBytesAsync(uri, ManifestJson.MaxBytes, token).ConfigureAwait(false);
                if (ContentHash.Of(data) != manifestSha256) throw new ContentIntegrityException("manifest does not match its hash");
                return data;
            }, token).ConfigureAwait(false);
            return ManifestJson.Read(bytes);
        }

        /// <summary>
        /// Baixa para o preparo os blocos que ainda não estão lá, até <see cref="MaxParallelDownloads"/> de uma vez. Cada bloco
        /// é lido até o <see cref="ManifestChunk.StoredSize"/> e conferido antes de ser guardado. <paramref name="progress"/>
        /// recebe os bytes de cada bloco guardado.
        /// </summary>
        public Task DownloadChunksAsync(IEnumerable<ManifestChunk> chunks, ChunkStaging staging, IProgress<long>? progress, CancellationToken token)
        {
            List<ManifestChunk> pending = chunks.GroupBy(c => c.Sha256).Select(g => g.First()).Where(c => !staging.Has(c)).ToList();
            var options = new ParallelOptions { MaxDegreeOfParallelism = MaxParallelDownloads, CancellationToken = token };
            return Parallel.ForEachAsync(pending, options, async (chunk, chunkToken) =>
            {
                var uri = new Uri(_content, "blocos/" + chunk.Sha256.Substring(0, 2) + "/" + chunk.Sha256);
                await WithRetriesAsync(async () =>
                {
                    byte[] stored = await GetBytesAsync(uri, chunk.StoredSize, chunkToken).ConfigureAwait(false);
                    staging.Store(chunk, stored);
                    return true;
                }, chunkToken).ConfigureAwait(false);
                progress?.Report(chunk.StoredSize);
            });
        }

        async Task<byte[]> GetBytesAsync(Uri uri, int maxBytes, CancellationToken token)
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token);
            request.CancelAfter(_requestTimeout);
            try
            {
                return await ReadResponseAsync(uri, maxBytes, request.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException("request timed out: " + uri.AbsolutePath);
            }
            catch (HttpRequestException e) when (e.InnerException is ContentRejectedException rejected)
            {
                throw new ContentRejectedException(rejected.Message);
            }
        }

        async Task<byte[]> ReadResponseAsync(Uri uri, int maxBytes, CancellationToken token)
        {
            using HttpResponseMessage response = await _http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            int status = (int)response.StatusCode;
            if (status == 429 || status >= 500) throw new HttpRequestException($"server busy ({status})");
            if (status != 200) throw new ContentRejectedException($"server answered {status} for {uri.AbsolutePath}");
            if (response.Content.Headers.ContentLength > maxBytes) throw new ContentRejectedException("response larger than expected");
            using Stream stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new MemoryStream();
            byte[] block = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(block, token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > maxBytes) throw new ContentRejectedException("response larger than expected");
                buffer.Write(block, 0, read);
            }
            return buffer.ToArray();
        }

        async Task<T> WithRetriesAsync<T>(Func<Task<T>> action, CancellationToken token)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return await action().ConfigureAwait(false);
                }
                catch (Exception e) when (attempt < MaxAttempts && IsTransient(e, token))
                {
                    await Task.Delay(_backoff(attempt), token).ConfigureAwait(false);
                }
            }
        }

        static bool IsTransient(Exception e, CancellationToken token) =>
            e is HttpRequestException or IOException or TimeoutException or ContentIntegrityException
            || (e is OperationCanceledException && !token.IsCancellationRequested);

        static Uri WithSlash(Uri uri) => uri.AbsoluteUri.EndsWith("/", StringComparison.Ordinal) ? uri : new Uri(uri.AbsoluteUri + "/");

        public void Dispose() => _http.Dispose();
    }
}
