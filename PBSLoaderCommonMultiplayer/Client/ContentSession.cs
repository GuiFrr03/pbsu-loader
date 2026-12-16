using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using MelonLoader;
using PBSLoaderCommonInterface;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Servers;

namespace PBSLoaderCommonMultiplayer.Client
{
    internal sealed class ItemState
    {
        internal ItemPlan? Plan;
        internal string? Error;
        /// <summary>Como terminou o último download que não instalou (cancelado ou com erro); some no próximo.</summary>
        internal string? Notice;
        internal bool Planning;
        internal bool Downloading;
        internal long Done;
        internal long Total;
        internal CancellationTokenSource? Cancel;

        internal bool Installed => Plan?.UpToDate == true;

        internal float Progress => Total <= 0 ? 0f : (float)Math.Min(1.0, Interlocked.Read(ref Done) / (double)Total);
    }

    /// <summary>
    /// Conteúdo de um servidor escolhido: catálogo, plano e download de cada item, e prévias. O trabalho roda fora da thread
    /// principal; todo estado lido pelas telas muda só nela, por <see cref="Telas.NaThreadPrincipal"/>.
    /// </summary>
    internal sealed class ContentSession : IDisposable
    {
        readonly ContentClient _client;
        readonly byte[] _digest;
        readonly byte[] _serverPublicKey;
        readonly IPEndPoint _endPoint;
        readonly string _contentRoot;
        readonly string _serverFolder;
        readonly LocalContentIndex _index;
        // O índice local é de uma thread só, e plano e download dividem o disco: um por vez.
        readonly SemaphoreSlim _diskWork = new(1, 1);
        readonly CancellationTokenSource _closed = new();
        readonly Dictionary<string, ItemState> _items = new();
        readonly Dictionary<string, PreviewImage> _previews = new();
        readonly Dictionary<string, PreviewImage> _skinPreviews = new(StringComparer.OrdinalIgnoreCase);
        bool _scanned;

        internal ContentSession(ServerEntry server, string contentRoot, IReadOnlyList<string> playerModFolders)
        {
            Server = server;
            IPEndPoint endPoint = server.EndPoint ?? throw new ArgumentException("server not resolved", nameof(server));
            _endPoint = endPoint;
            _digest = server.Info?.CatalogSha256 ?? throw new ArgumentException("server has no content", nameof(server));
            _serverPublicKey = (byte[])server.Info.ServerPublicKey.Clone();
            string host = endPoint.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6
                ? "[" + endPoint.Address + "]" : endPoint.Address.ToString();
            _client = new ContentClient(new Uri($"http://{host}:{endPoint.Port}/"), endPoint.Address);
            _contentRoot = contentRoot;
            _serverFolder = ContentRoots.ServerFolder(server.Address.Host, server.Address.Port);
            _index = new LocalContentIndex(playerModFolders, Path.Combine(contentRoot, "indice-local.json"));
        }

        internal ServerEntry Server { get; }

        internal ReadOnlySpan<byte> CatalogDigest => _digest;

        internal ReadOnlySpan<byte> ServerPublicKey => _serverPublicKey;

        internal IPEndPoint EndPoint => _endPoint;

        internal ContentClient Client => _client;

        internal string ContentRoot => _contentRoot;

        /// <summary>Se o servidor ainda anuncia o mesmo endereço, identidade e catálogo desta sessão.</summary>
        internal bool Matches(ServerEntry server) =>
            server == Server && Equals(server.EndPoint, _endPoint)
            && server.Info?.CatalogSha256 is byte[] digest && digest.AsSpan().SequenceEqual(_digest)
            && server.Info.ServerPublicKey.AsSpan().SequenceEqual(_serverPublicKey);

        internal ContentCatalog? Catalog { get; private set; }

        internal string? CatalogError { get; private set; }

        internal bool LoadingCatalog { get; private set; }

        internal void LoadCatalog()
        {
            if (LoadingCatalog) return;
            LoadingCatalog = true;
            CatalogError = null;
            Run(async token =>
            {
                ContentCatalog catalog = await _client.GetCatalogAsync(_digest, token).ConfigureAwait(false);
                return () =>
                {
                    Catalog = catalog;
                    LoadingCatalog = false;
                    Plan(ContentKind.Map, catalog.Map.ManifestSha256, catalog.Map.Name);
                };
            }, error =>
            {
                LoadingCatalog = false;
                CatalogError = error;
                ErrorModal.Show("Conteúdo do servidor", error);
            });
        }

        internal ItemState State(string manifestSha256)
        {
            if (!_items.TryGetValue(manifestSha256, out ItemState? state)) _items[manifestSha256] = state = new ItemState();
            return state;
        }

        /// <summary>Calcula, uma vez por item, o que falta baixar.</summary>
        internal void Plan(ContentKind kind, string manifestSha256, string itemName)
        {
            ItemState state = State(manifestSha256);
            if (state.Plan != null || state.Planning || state.Downloading) return;
            state.Planning = true;
            state.Error = null;
            Run(async token =>
            {
                ItemPlan plan = await WithDiskAsync(() => PlanNowAsync(kind, manifestSha256, itemName, token), token).ConfigureAwait(false);
                return () =>
                {
                    state.Planning = false;
                    state.Error = null;
                    state.Plan = plan;
                };
            }, error =>
            {
                state.Planning = false;
                state.Error = error;
                ErrorModal.Show(itemName, error);
            });
        }

        /// <summary>Baixa e instala o item; "Cancelar" deixa os blocos já baixados para retomar depois.</summary>
        internal void Download(ContentKind kind, string manifestSha256, string itemName)
        {
            ItemState state = State(manifestSha256);
            if (state.Plan == null || state.Downloading) return;
            state.Downloading = true;
            state.Error = null;
            state.Notice = null;
            Interlocked.Exchange(ref state.Done, 0);
            state.Total = state.Plan.Fetch.BytesToDownload;
            var cancel = CancellationTokenSource.CreateLinkedTokenSource(_closed.Token);
            state.Cancel = cancel;
            Run(async _ =>
            {
                ItemPlan plan = await WithDiskAsync(() => InstallAsync(kind, manifestSha256, itemName, state, cancel.Token), cancel.Token).ConfigureAwait(false);
                return () =>
                {
                    ReleaseCancel(state, cancel);
                    state.Downloading = false;
                    state.Plan = plan;
                };
            }, error =>
            {
                ReleaseCancel(state, cancel);
                state.Downloading = false;
                state.Plan = null;
                Plan(kind, manifestSha256, itemName);
                state.Notice = cancel.IsCancellationRequested ? "Download cancelado; o que já veio fica guardado." : error;
                if (!cancel.IsCancellationRequested) ErrorModal.Show(itemName, error);
            }, cancel.Token);
        }

        internal static void CancelDownload(ItemState state) => state.Cancel?.Cancel();

        static void ReleaseCancel(ItemState state, CancellationTokenSource cancel)
        {
            if (state.Cancel == cancel) state.Cancel = null;
            cancel.Dispose();
        }

        internal string ItemRoot(ContentKind kind, string itemName) => ContentRoots.ItemRoot(_contentRoot, _serverFolder, kind, itemName);

        internal long FreeBytes => ItemDownload.FreeBytes(_contentRoot);

        /// <summary>Prévia do ônibus, criada na primeira chamada; a textura fica null enquanto carrega ou se ele não tem.</summary>
        internal PreviewImage Preview(CatalogVehicle vehicle)
        {
            if (_previews.TryGetValue(vehicle.ManifestSha256, out PreviewImage? preview) && !preview.CanRetry(Environment.TickCount64)) return preview;
            preview = new PreviewImage();
            _previews[vehicle.ManifestSha256] = preview;
            string cache = Path.Combine(_contentRoot, "previas");
            Run(async token =>
            {
                string? path;
                try
                {
                    path = await VehiclePreview.GetAsync(_client, vehicle, cache, Path.Combine(cache, ".preparo"), token).ConfigureAwait(false);
                }
                catch (ContentRejectedException e)
                {
                    MelonLogger.Warning($"[Multiplayer] {Server.Address}: prévia de {vehicle.Folder} recusada ({e.Message})");
                    return () => preview.Rejected();
                }
                byte[]? bytes = path == null ? null : await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
                return () => preview.Load(bytes);
            }, error => preview.Failed(error, Environment.TickCount64));
            return preview;
        }

        /// <summary>Prévia da pintura lida da pasta instalada do ônibus, ou null se não houver imagem própria.</summary>
        internal PreviewImage? SkinPreview(CatalogVehicle vehicle, string skinFile)
        {
            string key = vehicle.ManifestSha256 + "|" + skinFile;
            if (_skinPreviews.TryGetValue(key, out PreviewImage? existing)) return existing;
            string? path = FindLocalSkinImage(vehicle, skinFile);
            if (path == null) return null;
            var preview = new PreviewImage();
            _skinPreviews[key] = preview;
            Run(async token =>
            {
                byte[] bytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
                return () => preview.Load(bytes);
            }, error => preview.Failed(error, Environment.TickCount64));
            return preview;
        }

        string? FindLocalSkinImage(CatalogVehicle vehicle, string skinFile)
        {
            try
            {
                string busRoot = ItemRoot(ContentKind.Bus, vehicle.Folder);
                Dictionary<string, string>? slots = VehicleSkin.FindLocal(busRoot, vehicle, skinFile);
                if (slots == null) return null;
                if (slots.TryGetValue("skin001", out string? primary)) return primary;
                return slots.Values.FirstOrDefault();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Falha ao procurar imagem local da pintura cai silenciosamente na prévia do ônibus.
                return null;
            }
        }

        async Task<ItemPlan> PlanNowAsync(ContentKind kind, string manifestSha256, string itemName, CancellationToken token)
        {
            if (!_scanned)
            {
                _index.Scan();
                _scanned = true;
            }
            ItemPlan plan = await ItemDownload.PlanAsync(_client, manifestSha256, kind, ItemRoot(kind, itemName), _index, Staging(manifestSha256), token)
                .ConfigureAwait(false);
            _index.Save();
            return plan;
        }

        async Task<ItemPlan> InstallAsync(ContentKind kind, string manifestSha256, string itemName, ItemState state, CancellationToken token)
        {
            ItemPlan plan = await PlanNowAsync(kind, manifestSha256, itemName, token).ConfigureAwait(false);
            var progress = new Progress(b => Interlocked.Add(ref state.Done, b));
            string root = ItemRoot(kind, itemName);
            string origin = Server.Address.ToString();
            try
            {
                InstallReport report = await ItemDownload.RunAsync(_client, plan, root, Staging(manifestSha256),
                    new InstallOrigin(origin, manifestSha256, DateTime.UtcNow), ItemDownload.FreeBytes(root), progress, token).ConfigureAwait(false);
                if (report.SkippedTooLong > 0)
                    MelonLogger.Warning($"[Multiplayer] {itemName}: {report.SkippedTooLong} arquivo(s) ignorado(s) por caminho longo demais para o Windows.");
                Log(new InstallRecord(DateTime.UtcNow, origin, kind, itemName, manifestSha256, Interlocked.Read(ref state.Done),
                    report.Written, report.Copied, "ok", null));
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Log(new InstallRecord(DateTime.UtcNow, origin, kind, itemName, manifestSha256, Interlocked.Read(ref state.Done), 0, 0,
                    token.IsCancellationRequested ? "cancelado" : "erro", e.GetType().Name));
                throw;
            }
            return await PlanNowAsync(kind, manifestSha256, itemName, CancellationToken.None).ConfigureAwait(false);
        }

        ChunkStaging Staging(string manifestSha256) => new(ContentRoots.Staging(_contentRoot, _serverFolder, manifestSha256));

        void Log(InstallRecord record)
        {
            try
            {
                InstallLog.Append(_contentRoot, record);
            }
            catch (IOException e)
            {
                MelonLogger.Warning($"[Multiplayer] instalacoes.jsonl: {e.Message}");
            }
        }

        async Task<T> WithDiskAsync<T>(Func<Task<T>> work, CancellationToken token)
        {
            await _diskWork.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return await work().ConfigureAwait(false);
            }
            finally
            {
                _diskWork.Release();
            }
        }

        void Run(Func<CancellationToken, Task<Action>> work, Action<string> failed, CancellationToken? token = null)
        {
            CancellationToken effective = token ?? _closed.Token;
            Task.Run(async () =>
            {
                Action done;
                try
                {
                    done = await work(effective).ConfigureAwait(false);
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    if (_closed.IsCancellationRequested) return;
                    string message = Describe(e);
                    if (e is OperationCanceledException) MelonLogger.Msg($"[Multiplayer] {Server.Address}: cancelado");
                    else MelonLogger.Warning($"[Multiplayer] {Server.Address}: {e.GetType().Name}: {e.Message}");
                    OnMainThreadWhileOpen(() => failed(message));
                    return;
                }
                OnMainThreadWhileOpen(done);
            });
        }

        // O Dispose roda na thread principal; conferir lá garante que nada chega a uma sessão já fechada.
        void OnMainThreadWhileOpen(Action action) => Telas.NaThreadPrincipal(() =>
        {
            if (!_closed.IsCancellationRequested) action();
        });

        internal static string Describe(Exception e) => e switch
        {
            ContentIntegrityException => "O conteúdo do servidor mudou ou chegou corrompido. Tente de novo.",
            ContentPathTooLongException p =>
                $"O mapa ficaria incompleto: {p.SkippedFiles} arquivo(s) passam do limite de caminho do Windows nesta pasta. Nada foi baixado. "
                + "Escolha uma pasta mais curta em \"Pasta do conteúdo baixado\", nas opções do Multiplayer.",
            ContentRejectedException r when r.Message.Contains("free disk space") => "Falta espaço em disco.",
            ContentRejectedException r when r.Message.Contains("not created by multiplayer") =>
                "Já existe uma pasta com esse nome que não é do multiplayer; nada foi apagado.",
            ContentRejectedException => "O servidor mandou conteúdo recusado pelas regras de segurança.",
            TimeoutException => "O servidor demorou demais para responder.",
            OperationCanceledException => "Cancelado.",
            System.Net.Http.HttpRequestException => "Não deu para falar com o servidor de conteúdo.",
            IOException => "Erro de disco ao gravar o conteúdo.",
            _ => "Erro inesperado; detalhes no log do MelonLoader.",
        };

        /// <summary>Libera as texturas de prévia da UI (ônibus e pinturas) ao entrar ou voltar para a partida.</summary>
        internal void ClearPreviews()
        {
            foreach (PreviewImage preview in _previews.Values) preview.Dispose();
            _previews.Clear();
            foreach (PreviewImage preview in _skinPreviews.Values) preview.Dispose();
            _skinPreviews.Clear();
        }

        public void Dispose()
        {
            _closed.Cancel();
            foreach (ItemState state in _items.Values) state.Cancel?.Cancel();
            ClearPreviews();
            _client.Dispose();
        }

        internal sealed class Progress : IProgress<long>
        {
            readonly Action<long> _report;

            internal Progress(Action<long> report) => _report = report;

            public void Report(long value) => _report(value);
        }
    }
}
