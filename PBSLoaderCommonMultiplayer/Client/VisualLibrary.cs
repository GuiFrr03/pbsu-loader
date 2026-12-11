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
    internal enum VisualState { Queued, Fetching, Building, Ready, Unavailable, Failed }

    /// <summary>O LOD2 de um ônibus do catálogo, compartilhado por todos os jogadores que estão com ele.</summary>
    internal sealed class VisualEntry
    {
        internal VisualEntry(string key, CatalogItem? level)
        {
            Key = key;
            Level = level;
            State = level == null ? VisualState.Unavailable : VisualState.Queued;
        }

        internal string Key { get; }
        internal CatalogItem? Level { get; }
        internal VisualState State { get; set; }
        internal int Attempts { get; set; }
        internal long NextAttemptMs { get; set; }
        internal long Done;
        internal long Total = -1;
        internal IReadOnlyList<SectionBox>? Bounds { get; set; }
        internal PuppetAssets? Assets { get; set; }
        internal Task<LoadedVisualPackage>? Fetch { get; set; }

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
    /// Pacotes de visualização da partida, um por LOD2 do catálogo. Download e leitura rodam numa thread de trabalho; a
    /// montagem no Unity entra na fila de quadros. O que foi montado fica até o fim da partida: o catálogo é finito e o
    /// mesmo ônibus volta quando um jogador sai e entra.
    /// </summary>
    internal sealed class VisualLibrary : IDisposable
    {
        const int MaxParallelFetches = 2;
        const int MaxAttempts = 3;
        const long RetryDelayMs = 30_000;
        const int Lod = 2;

        readonly ContentSession _content;
        readonly string _cacheRoot;
        readonly FrameBudgetQueue _work;
        readonly CancellationTokenSource _closed = new();
        readonly Dictionary<string, VisualEntry> _entries = new(StringComparer.Ordinal);

        internal VisualLibrary(ContentSession content, string cacheRoot, FrameBudgetQueue work)
        {
            _content = content;
            _cacheRoot = cacheRoot;
            _work = work;
        }

        internal IReadOnlyCollection<VisualEntry> Entries => _entries.Values;

        /// <summary>O pacote do veículo do catálogo; sem LOD2 no catálogo, uma entrada que fica <see cref="VisualState.Unavailable"/>.</summary>
        internal VisualEntry For(string vehicleId)
        {
            CatalogVehicle? vehicle = _content.Catalog?.Vehicles.FirstOrDefault(v => v.Id == vehicleId);
            CatalogItem? level = vehicle?.Visual is { Count: > Lod } levels ? levels[Lod] : null;
            string key = level?.ManifestSha256 ?? "sem-visual:" + vehicleId;
            if (!_entries.TryGetValue(key, out VisualEntry? entry)) _entries[key] = entry = new VisualEntry(key, level);
            return entry;
        }

        internal void Tick(long nowMs)
        {
            foreach (VisualEntry entry in _entries.Values)
            {
                if (entry.State == VisualState.Fetching && entry.Fetch is { IsCompleted: true }) Finish(entry, nowMs);
            }
            int running = _entries.Values.Count(e => e.State == VisualState.Fetching);
            foreach (VisualEntry entry in _entries.Values)
            {
                if (running >= MaxParallelFetches) break;
                if (entry.State != VisualState.Queued || nowMs < entry.NextAttemptMs) continue;
                Start(entry);
                running++;
            }
        }

        void Start(VisualEntry entry)
        {
            CatalogItem level = entry.Level!;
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
                await VisualDownload.EnsureAsync(client, level, _cacheRoot, origin, VisualDownload.MaxLod2Bytes,
                    total => Interlocked.Exchange(ref entry.Total, total), progress, token).ConfigureAwait(false);
                return VisualPackageReader.Read(_cacheRoot, level.ManifestSha256, Lod, VisualDownload.MaxLod2Bytes);
            }, token);
        }

        void Finish(VisualEntry entry, long nowMs)
        {
            Task<LoadedVisualPackage> fetch = entry.Fetch!;
            entry.Fetch = null;
            if (fetch.Status == TaskStatus.RanToCompletion)
            {
                LoadedVisualPackage loaded = fetch.Result;
                entry.Bounds = PuppetBounds.OfSections(loaded);
                entry.State = VisualState.Building;
                var assets = new PuppetAssets(loaded);
                entry.Assets = assets;
                _work.Add(assets.BuildStep(() =>
                {
                    entry.State = VisualState.Ready;
                    MelonLogger.Msg($"[Multiplayer] LOD2 {Short(entry)} pronto: {loaded.Package.Parts.Count} peças, {loaded.Bytes / 1024} KB");
                }, () => entry.State = VisualState.Failed));
                return;
            }
            Exception? error = fetch.Exception?.GetBaseException();
            if (_closed.IsCancellationRequested) return;
            bool retry = entry.Attempts < MaxAttempts && error is not ContentRejectedException;
            entry.State = retry ? VisualState.Queued : VisualState.Failed;
            entry.NextAttemptMs = nowMs + RetryDelayMs;
            MelonLogger.Warning($"[Multiplayer] LOD2 {Short(entry)}: {error?.GetType().Name}: {error?.Message}{(retry ? "; nova tentativa em 30 s" : "")}");
        }

        static string Short(VisualEntry entry) => entry.Key.Length > 12 ? entry.Key.Substring(0, 12) : entry.Key;

        public void Dispose()
        {
            _closed.Cancel();
            foreach (VisualEntry entry in _entries.Values) entry.Assets?.Destroy();
            _entries.Clear();
        }
    }
}
