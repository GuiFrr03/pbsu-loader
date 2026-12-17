using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;

namespace PBSLoaderCommonMultiplayer.Client
{
    internal enum VisualState { Idle, Queued, Fetching, Building, Ready, Unavailable, Failed }

    /// <summary>Um nível (LOD0, LOD1 ou LOD2) de um ônibus do catálogo, compartilhado por todos os jogadores com ele.</summary>
    internal sealed class VisualEntry
    {
        internal VisualEntry(string key, string vehicleId, int lod, CatalogItem? level)
        {
            Key = key;
            VehicleId = vehicleId;
            Lod = lod;
            Level = level;
            State = level == null ? VisualState.Unavailable : VisualState.Idle;
        }

        internal string Key { get; }
        internal string VehicleId { get; }
        internal int Lod { get; }
        internal CatalogItem? Level { get; }
        internal VisualState State { get; set; }
        internal int Attempts { get; set; }
        internal long NextAttemptMs { get; set; }
        internal long LastWantedMs { get; set; }
        internal long LoadedBytes { get; set; }
        internal int ActiveUsers { get; set; }
        internal long Done;
        internal long Total = -1;
        internal string? P2pShaHex { get; set; }
        internal IReadOnlyList<SectionBox>? Bounds { get; set; }
        internal PuppetAssets? Assets { get; set; }
        internal Task<(LoadedVisualPackage Loaded, IReadOnlyList<SectionBox> Bounds)>? Fetch { get; set; }

        /// <summary>De 0 a 1 enquanto baixa, ou null antes de saber quanto falta.</summary>
        internal float? Progress
        {
            get
            {
                long total = Interlocked.Read(ref Total);
                if (total < 0) return null;
                return total == 0 ? 1f : (float)Math.Min(1.0, Interlocked.Read(ref Done) / (double)total);
            }
        }
    }

    /// <summary>
    /// Pacotes de visualização da partida por nível de detalhe (LOD2, LOD1 e LOD0). Download e leitura rodam numa thread de
    /// trabalho; a montagem no Unity entra na fila de quadros. O cache em disco respeita a cota LRU, e os pacotes sem uso ficam
    /// na memória dentro da reserva de <see cref="IdleVisualBudget"/>, para quem entra e sai do raio não montar tudo de novo.
    /// </summary>
    internal sealed class VisualLibrary : IDisposable
    {
        const int MaxParallelFetches = 2;
        const int MaxAttempts = 3;
        const long RetryDelayMs = 30_000;

        readonly ContentSession? _content;
        readonly string _cacheRoot;
        readonly FrameBudgetQueue _work;
        readonly VisualCache _cache;
        readonly CancellationTokenSource _closed = new();
        readonly Dictionary<string, VisualEntry> _entries = new(StringComparer.Ordinal);
        Task? _trimTask;
        bool _trimPending;

        internal VisualLibrary(ContentSession? content, string cacheRoot, FrameBudgetQueue work)
        {
            _content = content;
            _cacheRoot = cacheRoot;
            _work = work;
            _cache = new VisualCache(cacheRoot);
        }

        internal long QuotaBytes { get; set; } = VisualCache.DefaultQuotaBytes;

        internal IReadOnlyCollection<VisualEntry> Entries => _entries.Values;

        /// <summary>Entrada para o nível <paramref name="lod"/> (0, 1 ou 2) do veículo; não inicia o download até <see cref="Request"/>.</summary>
        internal VisualEntry For(string vehicleId, int lod)
        {
            CatalogVehicle? vehicle = _content?.Catalog?.Vehicles.FirstOrDefault(v => v.Id == vehicleId);
            CatalogItem? level = vehicle?.Visual is { Count: > 0 } levels && lod >= 0 && lod < levels.Count ? levels[lod] : null;
            string key = level != null ? $"{lod}:{level.ManifestSha256}" : $"sem-visual:{lod}:{vehicleId}";
            if (!_entries.TryGetValue(key, out VisualEntry? entry)) _entries[key] = entry = new VisualEntry(key, vehicleId, lod, level);
            return entry;
        }

        /// <summary>Chave estável da entrada visual P2P (LOD0 único, sem níveis LOD1/LOD2) para um jogador.</summary>
        internal static string P2pKey(ushort playerId, string vehicleId) => $"p2p:{playerId}:{vehicleId}";

        /// <summary>Entrada visual P2P dedicada ao jogador (cada um traz seu próprio ônibus + pintura capturados em tempo real).</summary>
        internal VisualEntry ForP2p(ushort playerId, string vehicleId)
        {
            string key = P2pKey(playerId, vehicleId);
            if (!_entries.TryGetValue(key, out VisualEntry? entry))
            {
                entry = new VisualEntry(key, vehicleId, lod: 0, level: null) { State = VisualState.Idle };
                _entries[key] = entry;
            }
            return entry;
        }

        /// <summary>Atualiza o progresso de recebimento de um pacote visual P2P para exibição no painel.</summary>
        internal void SetP2pProgress(string key, long done, long total)
        {
            if (!_entries.TryGetValue(key, out VisualEntry? entry)) return;
            if (entry.State is VisualState.Ready or VisualState.Building) return;
            entry.State = VisualState.Fetching;
            Interlocked.Exchange(ref entry.Done, done);
            Interlocked.Exchange(ref entry.Total, total);
        }

        /// <summary>Injeta um pacote visual LOD0 recebido por P2P e enfileira a montagem na <see cref="FrameBudgetQueue"/>.</summary>
        internal void InjectP2pVisual(string key, string shaHex, LoadedVisualPackage loaded, IReadOnlyList<SectionBox> bounds)
        {
            if (!_entries.TryGetValue(key, out VisualEntry? entry)) return;
            // Evita destruir e reconstruir malhas/texturas já montadas quando o mesmo visual P2P é reanunciado.
            if (entry.State is VisualState.Ready or VisualState.Building
                && entry.Assets != null
                && string.Equals(entry.P2pShaHex, shaHex, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
            entry.Assets?.Destroy();
            entry.Assets = null;
            entry.P2pShaHex = shaHex;
            entry.Bounds = bounds;
            entry.LoadedBytes = loaded.Bytes;
            entry.State = VisualState.Building;
            var assets = new PuppetAssets(loaded, lod: 0);
            entry.Assets = assets;
            _work.Add(assets.BuildStep(() =>
            {
                entry.State = VisualState.Ready;
                MelonLogger.Msg($"[Multiplayer] visual P2P {key} pronto: {loaded.Package.Parts.Count} peças, {loaded.Bytes / 1024} KB");
            }, () =>
            {
                entry.Assets = null;
                entry.State = VisualState.Failed;
            }), "visual P2P");
        }

        /// <summary>Marca uma entrada P2P como falha de carregamento.</summary>
        internal void FailP2pVisual(string key)
        {
            if (_entries.TryGetValue(key, out VisualEntry? entry))
                entry.State = VisualState.Failed;
        }

        /// <summary>Libera uma entrada P2P específica quando o jogador troca de ônibus ou sai da sala.</summary>
        internal void ReleaseP2pKey(string key)
        {
            if (!_entries.Remove(key, out VisualEntry? entry)) return;
            entry.Assets?.Destroy();
            entry.Assets = null;
        }

        /// <summary>Marca que um fantoche precisa deste nível (para exibir ou pré-buscar) e coloca na fila se ainda estiver ocioso.</summary>
        internal void Request(VisualEntry entry, long nowMs)
        {
            entry.LastWantedMs = nowMs;
            if (_content != null && entry.Level != null && entry.State == VisualState.Idle) entry.State = VisualState.Queued;
        }

        internal void Tick(long nowMs)
        {
            if (_content == null) return;
            foreach (VisualEntry entry in _entries.Values)
            {
                if (entry.State == VisualState.Fetching && entry.Fetch is { IsCompleted: true }) Finish(entry, nowMs);
            }
            UnloadIdle(nowMs);

            int running = _entries.Values.Count(e => e.State == VisualState.Fetching);
            if (running < MaxParallelFetches)
            {
                // Prioriza LOD2 -> LOD1 -> LOD0 para o ônibus aparecer rápido antes de baixar os níveis pesados.
                foreach (VisualEntry entry in _entries.Values
                    .Where(e => e.State == VisualState.Queued && nowMs >= e.NextAttemptMs)
                    .OrderByDescending(e => e.Lod))
                {
                    if (running >= MaxParallelFetches) break;
                    Start(entry);
                    running++;
                }
            }

            if (_trimPending && (_trimTask == null || _trimTask.IsCompleted)) StartTrim();
        }

        void Start(VisualEntry entry)
        {
            if (_content == null || entry.Level == null) return;
            CatalogItem level = entry.Level;
            int lod = entry.Lod;
            long maxBytes = VisualDownload.MaxBytesForLod(lod);
            entry.State = VisualState.Fetching;
            entry.Attempts++;
            Interlocked.Exchange(ref entry.Done, 0);
            Interlocked.Exchange(ref entry.Total, -1);
            ContentClient client = _content.Client;
            string origin = _content.Server.Address.ToString();
            CancellationToken token = _closed.Token;
            var progress = new ContentSession.Progress(bytes => Interlocked.Add(ref entry.Done, bytes));
            entry.Fetch = Task.Run(async () =>
            {
                await VisualDownload.EnsureAsync(client, level, _cacheRoot, origin, maxBytes,
                    total => Interlocked.Exchange(ref entry.Total, total), progress, token).ConfigureAwait(false);
                LoadedVisualPackage loaded = VisualPackageReader.Read(_cacheRoot, level.ManifestSha256, lod, maxBytes);
                IReadOnlyList<SectionBox> bounds = PuppetBounds.OfSections(loaded);
                _cache.Touch(level.ManifestSha256);
                return (loaded, bounds);
            }, token);
        }

        void Finish(VisualEntry entry, long nowMs)
        {
            Task<(LoadedVisualPackage Loaded, IReadOnlyList<SectionBox> Bounds)> fetch = entry.Fetch!;
            entry.Fetch = null;
            if (fetch.Status == TaskStatus.RanToCompletion)
            {
                entry.Attempts = 0;
                _trimPending = true;
                (LoadedVisualPackage loaded, IReadOnlyList<SectionBox> bounds) = fetch.Result;
                entry.Bounds = bounds;
                entry.LoadedBytes = loaded.Bytes;
                entry.State = VisualState.Building;
                var assets = new PuppetAssets(loaded, entry.Lod);
                entry.Assets = assets;
                _work.Add(assets.BuildStep(() =>
                {
                    entry.State = VisualState.Ready;
                    MelonLogger.Msg($"[Multiplayer] LOD{entry.Lod} {Short(entry)} pronto: {loaded.Package.Parts.Count} peças, {loaded.Bytes / 1024} KB");
                }, () =>
                {
                    entry.Assets = null;
                    entry.State = VisualState.Failed;
                }), $"LOD{entry.Lod} montagem");
                return;
            }
            Exception? error = fetch.Exception?.GetBaseException();
            if (_closed.IsCancellationRequested) return;
            bool retry = entry.Attempts < MaxAttempts && error is not ContentRejectedException;
            entry.State = retry ? VisualState.Queued : VisualState.Failed;
            entry.NextAttemptMs = nowMs + RetryDelayMs;
            MelonLogger.Warning($"[Multiplayer] LOD{entry.Lod} {Short(entry)}: {error?.GetType().Name}: {error?.Message}{(retry ? "; nova tentativa em 30 s" : "")}");
        }

        void UnloadIdle(long nowMs)
        {
            IEnumerable<IdleVisual> idle = _entries.Values
                .Where(e => e.State == VisualState.Ready && e.ActiveUsers == 0)
                .Select(e => new IdleVisual(e.Key, e.Lod, e.LoadedBytes, nowMs - e.LastWantedMs));
            foreach (string key in IdleVisualBudget.PickToUnload(idle))
                ReleaseAssets(_entries[key], "sem uso");
        }

        /// <summary>Descarrega imediatamente malhas, texturas e materiais de veículos sem nenhum fantoche ativo.</summary>
        internal void PruneUnused(HashSet<string> activeVehicleIds)
        {
            foreach (VisualEntry entry in _entries.Values)
            {
                if (entry.ActiveUsers > 0 || entry.Assets == null) continue;
                if (activeVehicleIds.Contains(entry.VehicleId) && entry.Lod >= 2) continue;
                ReleaseAssets(entry, "limpeza de memória");
            }
        }

        static void ReleaseAssets(VisualEntry entry, string reason)
        {
            entry.Assets?.Destroy();
            entry.Assets = null;
            if (entry.State is VisualState.Ready or VisualState.Building) entry.State = VisualState.Idle;
            MelonLogger.Msg($"[Multiplayer] LOD{entry.Lod} {Short(entry)} descarregado da memória ({reason})");
        }

        void StartTrim()
        {
            _trimPending = false;
            long quota = QuotaBytes;
            string[] pinned = _entries.Values
                .Where(e => e.Level != null && e.State is VisualState.Queued or VisualState.Fetching or VisualState.Building or VisualState.Ready)
                .Select(e => e.Level!.ManifestSha256)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            _trimTask = Task.Run(() =>
            {
                try
                {
                    CacheTrimReport report = _cache.EnforceQuota(quota, pinned);
                    if (report.EvictedCount > 0)
                        MelonLogger.Msg($"[Multiplayer] cache visual: removidos {report.EvictedCount} pacote(s) ({report.FreedBytes / (1024 * 1024)} MB livres)");
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    MelonLogger.Warning($"[Multiplayer] limpeza do cache visual: {e.GetType().Name}: {e.Message}");
                }
            });
        }

        static string Short(VisualEntry entry) => entry.Level is { } level && level.ManifestSha256.Length > 12
            ? level.ManifestSha256.Substring(0, 12) : entry.Key;

        public void Dispose()
        {
            _closed.Cancel();
            foreach (VisualEntry entry in _entries.Values)
            {
                entry.Assets?.Destroy();
                entry.Assets = null;
            }
            _entries.Clear();
        }
    }
}
