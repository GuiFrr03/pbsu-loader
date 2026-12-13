using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using PBSLoaderCommonMultiplayer.Server.Config;

namespace PBSLoaderCommonMultiplayer.Server.Listing
{
    /// <summary>
    /// Envia heartbeats assinados (ECDSA P-256) ao diretório público enquanto o servidor está no ar e envia remoção
    /// assinada ao encerrar. Falhas de rede com o diretório nunca derrubam o servidor.
    /// </summary>
    internal sealed class DirectoryAnnouncer : IDisposable
    {
        static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(8);
        static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(3);
        static readonly TimeSpan ErrorLogCooldown = TimeSpan.FromMinutes(5);

        readonly ServerConfig _config;
        readonly int _port;
        readonly ServerIdentity _identity;
        readonly Func<int> _playersCount;
        readonly Func<byte[]?> _catalogDigest;
        readonly Action<string> _writeInfo;
        readonly Action<string> _writeError;
        readonly Func<DateTimeOffset> _utcNow;
        readonly TimeSpan _interval;
        readonly HttpClient _http;
        readonly CancellationTokenSource _cts = new();

        Timer? _timer;
        int _busy;
        bool _announcedOnce;
        bool _lastFailed;
        DateTimeOffset _lastErrorLogUtc = DateTimeOffset.MinValue;
        bool _disposed;

        internal DirectoryAnnouncer(
            ServerConfig config,
            int port,
            ServerIdentity identity,
            Func<int> playersCount,
            Func<byte[]?> catalogDigest,
            Action<string> writeInfo,
            Action<string> writeError,
            HttpMessageHandler? handler = null,
            Func<DateTimeOffset>? utcNow = null,
            int heartbeatSeconds = DirectoryProtocol.DefaultHeartbeatSeconds)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _port = port;
            _identity = identity ?? throw new ArgumentNullException(nameof(identity));
            _playersCount = playersCount ?? throw new ArgumentNullException(nameof(playersCount));
            _catalogDigest = catalogDigest ?? throw new ArgumentNullException(nameof(catalogDigest));
            _writeInfo = writeInfo ?? (_ => { });
            _writeError = writeError ?? (_ => { });
            _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
            _interval = TimeSpan.FromSeconds(Math.Clamp(heartbeatSeconds, 10, 300));
            _http = handler != null ? new HttpClient(handler, disposeHandler: true) : new HttpClient();
            _http.Timeout = RequestTimeout;
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("mp-servidor/0.6.0");
        }

        internal void Start()
        {
            if (_disposed || _timer != null) return;
            _timer = new Timer(_ => _ = TickAsync(), null, TimeSpan.FromSeconds(2), _interval);
        }

        internal async Task<bool> AnnounceOnceAsync(CancellationToken cancellationToken = default)
        {
            byte[]? digest = _catalogDigest();
            string digestHex = digest is { Length: ProtocolLimits.CatalogDigestBytes }
                ? Convert.ToHexString(digest).ToLowerInvariant()
                : "";

            int players = Math.Clamp(_playersCount(), 0, _config.MaxPlayers);
            var payload = new DirectoryAnnounce(
                _utcNow().ToUnixTimeSeconds(),
                _port,
                _config.Directory.PublicHost,
                _config.ServerName,
                _config.MapName,
                players,
                _config.MaxPlayers,
                _config.PasswordRequired,
                ProtocolLimits.Version,
                digestHex);

            byte[] jsonBytes = DirectoryProtocol.WriteSignedAnnounceJson(_identity, payload);
            string endpoint = _config.Directory.Url.TrimEnd('/') + "/v1/announce";

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
                {
                    Content = new ByteArrayContent(jsonBytes),
                };
                request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json")
                {
                    CharSet = Encoding.UTF8.WebName,
                };
                using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    if (!_announcedOnce || _lastFailed)
                    {
                        _writeInfo($"Servidor anunciado na lista pública ({_config.Directory.Url}).");
                    }
                    _announcedOnce = true;
                    _lastFailed = false;
                    return true;
                }

                string detail = await ReadShortBodyAsync(response, cancellationToken).ConfigureAwait(false);
                LogErrorThrottled($"Diretório público recusou anúncio (HTTP {(int)response.StatusCode}): {detail}");
                return false;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                LogErrorThrottled($"Não deu para anunciar no diretório público ({_config.Directory.Url}): {e.Message}");
                return false;
            }
        }

        internal async Task<bool> RemoveOnceAsync(CancellationToken cancellationToken = default)
        {
            var payload = new DirectoryRemove(_utcNow().ToUnixTimeSeconds(), _port);
            byte[] jsonBytes = DirectoryProtocol.WriteSignedRemoveJson(_identity, payload);
            string endpoint = _config.Directory.Url.TrimEnd('/') + "/v1/announce";

            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Delete, endpoint)
                {
                    Content = new ByteArrayContent(jsonBytes),
                };
                request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json")
                {
                    CharSet = Encoding.UTF8.WebName,
                };
                using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
                return response.IsSuccessStatusCode;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                return false;
            }
        }

        async Task TickAsync()
        {
            if (_disposed || Interlocked.Exchange(ref _busy, 1) != 0) return;
            try
            {
                await AnnounceOnceAsync(_cts.Token).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Exchange(ref _busy, 0);
            }
        }

        void LogErrorThrottled(string message)
        {
            DateTimeOffset now = _utcNow();
            bool shouldLog = !_lastFailed || (now - _lastErrorLogUtc) >= ErrorLogCooldown;
            _lastFailed = true;
            if (!shouldLog) return;
            _lastErrorLogUtc = now;
            _writeError(message);
        }

        static async Task<string> ReadShortBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            try
            {
                string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return text.Length > 200 ? text.Substring(0, 200) : text;
            }
            catch
            {
                return response.ReasonPhrase ?? "";
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _timer?.Dispose();
            _timer = null;
            _cts.Cancel();

            if (_announcedOnce)
            {
                using var shutdownCts = new CancellationTokenSource(ShutdownTimeout);
                try
                {
                    RemoveOnceAsync(shutdownCts.Token).GetAwaiter().GetResult();
                }
                catch
                {
                    // Melhor esforço ao sair; o TTL do diretório expira a entrada automaticamente se falhar.
                }
            }

            _cts.Dispose();
            _http.Dispose();
        }
    }
}
