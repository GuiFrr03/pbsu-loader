using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Server.Content;

namespace PBSLoaderCommonMultiplayer.Server.Transport
{
    /// <summary>Limites do HTTP de conteúdo, por endereço (IPv6 por /64) e no total.</summary>
    internal sealed record HttpLimits(int RequestsPerSecondPerAddress, int BurstPerAddress, int ConcurrentPerAddress, int MaxConnections,
        int ConnectionsPerAddress)
    {
        public static readonly HttpLimits Default = new(200, 400, 8, 256, 16);
    }

    internal sealed class HttpStats
    {
        public long Requests;
        public long BytesSent;
        public long NotFound;
        public long Throttled;
        public long RefusedConnections;

        public override string ToString() =>
            FormattableString.Invariant($"http {Interlocked.Read(ref Requests)} pedidos, {Interlocked.Read(ref BytesSent) / 1048576.0:0.0} MB, 404 {Interlocked.Read(ref NotFound)}, 429 {Interlocked.Read(ref Throttled)}, conexões recusadas {Interlocked.Read(ref RefusedConnections)}");
    }

    /// <summary>
    /// Conta as conexões TCP abertas por endereço (IPv6 por /64). O limitador de pedidos só vê pedido em andamento, e uma
    /// conexão ociosa em keep-alive ocuparia vaga do total sem contar para ninguém.
    /// </summary>
    internal sealed class ConnectionsPerAddressGate
    {
        readonly ConcurrentDictionary<string, int> _open = new(StringComparer.Ordinal);
        readonly int _limit;
        readonly HttpStats _stats;

        public ConnectionsPerAddressGate(int limit, HttpStats stats)
        {
            _limit = limit;
            _stats = stats;
        }

        public ConnectionDelegate Wrap(ConnectionDelegate next) => async connection =>
        {
            string key = connection.RemoteEndPoint is IPEndPoint remote ? Session.AddressGrouping.KeyOf(remote.Address).ToString() : "?";
            if (_open.AddOrUpdate(key, 1, (_, count) => count + 1) > _limit)
            {
                Release(key);
                Interlocked.Increment(ref _stats.RefusedConnections);
                connection.Abort();
                return;
            }
            try
            {
                await next(connection).ConfigureAwait(false);
            }
            finally
            {
                Release(key);
            }
        };

        void Release(string key)
        {
            if (_open.AddOrUpdate(key, 0, (_, count) => count - 1) <= 0) _open.TryRemove(new KeyValuePair<string, int>(key, 0));
        }
    }

    /// <summary>
    /// Deixa os sinais com o processo: o tempo de vida padrão do ASP.NET Core tomaria o SIGTERM e o Ctrl+C só para parar o
    /// Kestrel, e o relé UDP seguiria rodando.
    /// </summary>
    internal sealed class NoSignalLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    /// <summary>
    /// HTTP só de leitura sobre a pasta preparada. Só três formas de caminho existem, e nada do pedido vira caminho no disco
    /// além de um hash já validado: <c>servidor.toml</c>, logs e o resto da máquina ficam inalcançáveis.
    /// </summary>
    internal sealed class ContentHttpHost : IAsyncDisposable
    {
        const string ImmutableCache = "public, max-age=31536000, immutable";

        readonly WebApplication _app;
        readonly string _folder;
        readonly CatalogSnapshot _catalog;

        ContentHttpHost(WebApplication app, string folder, CatalogSnapshot catalog, HttpStats stats)
        {
            _app = app;
            _folder = folder;
            _catalog = catalog;
            Stats = stats;
        }

        public HttpStats Stats { get; }

        public int Port => new Uri(_app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Port;

        public static async Task<ContentHttpHost> StartAsync(string preparedFolder, CatalogSnapshot catalog, int port, HttpLimits limits)
        {
            var stats = new HttpStats();
            var gate = new ConnectionsPerAddressGate(limits.ConnectionsPerAddress, stats);
            WebApplicationBuilder builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.Services.AddSingleton<IHostLifetime, NoSignalLifetime>();
            builder.WebHost.ConfigureKestrel(kestrel =>
            {
                kestrel.AddServerHeader = false;
                kestrel.Limits.MaxConcurrentConnections = limits.MaxConnections;
                kestrel.Limits.KeepAliveTimeout = TimeSpan.FromSeconds(15);
                kestrel.Limits.MaxRequestBodySize = 0;
                kestrel.Limits.MaxRequestHeadersTotalSize = 8 * 1024;
                kestrel.Limits.MaxRequestLineSize = 1024;
                kestrel.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(10);
                kestrel.ListenAnyIP(port, listen => listen.Use(gate.Wrap));
            });
            builder.Services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                options.OnRejected = (_, _) =>
                {
                    Interlocked.Increment(ref stats.Throttled);
                    return ValueTask.CompletedTask;
                };
                options.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                    PartitionedRateLimiter.Create<HttpContext, string>(context => RateLimitPartition.GetTokenBucketLimiter(AddressOf(context),
                        _ => new TokenBucketRateLimiterOptions
                        {
                            TokenLimit = limits.BurstPerAddress,
                            TokensPerPeriod = limits.RequestsPerSecondPerAddress,
                            ReplenishmentPeriod = TimeSpan.FromSeconds(1),
                            QueueLimit = 0,
                        })),
                    PartitionedRateLimiter.Create<HttpContext, string>(context => RateLimitPartition.GetConcurrencyLimiter(AddressOf(context),
                        _ => new ConcurrencyLimiterOptions { PermitLimit = limits.ConcurrentPerAddress, QueueLimit = 0 })));
            });

            WebApplication app = builder.Build();
            var host = new ContentHttpHost(app, Path.GetFullPath(preparedFolder), catalog, stats);
            app.UseRateLimiter();
            app.Run(host.HandleAsync);
            await app.StartAsync().ConfigureAwait(false);
            return host;
        }

        static string AddressOf(HttpContext context)
        {
            IPAddress? address = context.Connection.RemoteIpAddress;
            return address == null ? "?" : Session.AddressGrouping.KeyOf(address).ToString();
        }

        async Task HandleAsync(HttpContext context)
        {
            Interlocked.Increment(ref Stats.Requests);
            HttpResponse response = context.Response;
            if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
            {
                response.StatusCode = StatusCodes.Status405MethodNotAllowed;
                return;
            }
            string path = context.Request.Path.Value ?? "";
            if (path == "/" + ContentPreparer.CatalogFileName)
            {
                await SendCatalogAsync(context).ConfigureAwait(false);
                return;
            }
            (string? file, string? contentType) = Resolve(path);
            await using FileStream? stream = file == null ? null : OpenShared(file);
            if (stream == null)
            {
                NotFound(response);
                return;
            }
            long length = stream.Length;
            StartResponse(response, contentType!, length, ImmutableCache);
            if (HttpMethods.IsHead(context.Request.Method)) return;
            await stream.CopyToAsync(response.Body, context.RequestAborted).ConfigureAwait(false);
            Interlocked.Add(ref Stats.BytesSent, length);
        }

        async Task SendCatalogAsync(HttpContext context)
        {
            CatalogVersion? catalog = _catalog.Latest ?? _catalog.Current;
            if (catalog == null)
            {
                NotFound(context.Response);
                return;
            }
            StartResponse(context.Response, "application/json", catalog.Bytes.Length, "no-cache");
            if (HttpMethods.IsHead(context.Request.Method)) return;
            await context.Response.Body.WriteAsync(catalog.Bytes, context.RequestAborted).ConfigureAwait(false);
            Interlocked.Add(ref Stats.BytesSent, catalog.Bytes.Length);
        }

        void NotFound(HttpResponse response)
        {
            Interlocked.Increment(ref Stats.NotFound);
            response.StatusCode = StatusCodes.Status404NotFound;
        }

        static void StartResponse(HttpResponse response, string contentType, long length, string cacheControl)
        {
            response.ContentType = contentType;
            response.ContentLength = length;
            response.Headers.CacheControl = cacheControl;
            response.Headers["X-Content-Type-Options"] = "nosniff";
        }

        static FileStream? OpenShared(string file)
        {
            try
            {
                return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 64 * 1024,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return null;
            }
        }

        (string? File, string? ContentType) Resolve(string path)
        {
            const string manifests = "/" + ContentPreparer.ManifestFolder + "/";
            if (path.StartsWith(manifests, StringComparison.Ordinal) && path.EndsWith(".json", StringComparison.Ordinal))
            {
                string sha = path.Substring(manifests.Length, path.Length - manifests.Length - ".json".Length);
                if (ContentHash.IsWellFormed(sha)) return (Path.Combine(_folder, ContentPreparer.ManifestFolder, sha + ".json"), "application/json");
            }

            const string chunks = "/" + ContentPreparer.ChunkFolder + "/";
            if (path.StartsWith(chunks, StringComparison.Ordinal) && path.Length == chunks.Length + 3 + ContentHash.HexLength)
            {
                string prefix = path.Substring(chunks.Length, 2);
                string sha = path.Substring(chunks.Length + 3);
                if (path[chunks.Length + 2] == '/' && ContentHash.IsWellFormed(sha) && sha.StartsWith(prefix, StringComparison.Ordinal))
                    return (Path.Combine(_folder, ContentPreparer.ChunkFolder, prefix, sha), "application/octet-stream");
            }
            return (null, null);
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync().ConfigureAwait(false);
            await _app.DisposeAsync().ConfigureAwait(false);
        }
    }
}
