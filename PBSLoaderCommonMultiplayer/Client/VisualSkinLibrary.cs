using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonUtils.Partida;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    internal enum SkinState { Idle, Queued, Fetching, Building, Ready, Unavailable, Failed }

    /// <summary>Pintura de um ônibus compartilhada por todos os fantoches que escolheram o mesmo arquivo de skin.</summary>
    internal sealed class SkinEntry
    {
        internal SkinEntry(string key, CatalogVehicle? vehicle, string? skinName)
        {
            Key = key;
            Vehicle = vehicle;
            SkinName = skinName;
            State = vehicle == null || string.IsNullOrWhiteSpace(skinName) ? SkinState.Unavailable : SkinState.Idle;
        }

        internal string Key { get; }
        internal CatalogVehicle? Vehicle { get; }
        internal string? SkinName { get; }
        internal SkinState State { get; set; }
        internal int Attempts { get; set; }
        internal long NextAttemptMs { get; set; }
        internal long LastWantedMs { get; set; }
        internal int ActiveUsers { get; set; }
        internal Dictionary<string, Texture2D>? Textures { get; set; }
        internal List<Texture2D> Owned { get; } = new();
        internal Task<Dictionary<string, PreparedImage>?>? Fetch { get; set; }
    }

    /// <summary>
    /// Carrega sob demanda as texturas de pintura (<c>skin001</c>..) escolhidas pelos outros jogadores: usa a pasta local do
    /// ônibus quando ele já está instalado, ou baixa do servidor só o <c>.txt</c> e as imagens da pintura. A decodificação e
    /// os mips saem numa thread de trabalho; a <see cref="FrameBudgetQueue"/> só envia cada textura pronta à placa de vídeo.
    /// </summary>
    internal sealed class VisualSkinLibrary : IDisposable
    {
        const int MaxParallelFetches = 2;
        const int MaxAttempts = 3;
        const long RetryDelayMs = 30_000;
        const long IdleUnloadMs = 30_000;
        // Pinturas de 3513×2048 chegam a ocupar ~40 MB com mips em RGBA32 e levam vários ms só para subir à placa.
        const int MaxTextureSide = 2048;

        readonly ContentSession? _content;
        readonly string _cacheRoot;
        readonly string _localModsRoot;
        readonly FrameBudgetQueue _work;
        readonly CancellationTokenSource _closed = new();
        readonly Dictionary<string, SkinEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
        bool _disposed;

        internal VisualSkinLibrary(ContentSession? content, string cacheRoot, FrameBudgetQueue work)
        {
            _content = content;
            _cacheRoot = cacheRoot;
            _localModsRoot = Caminhos.ModsDeOnibus;
            _work = work;
        }

        /// <summary>Entrada para a pintura do veículo; não inicia leitura nem download até <see cref="Request"/>.</summary>
        internal SkinEntry For(string vehicleId, string? skinName)
        {
            if (_content == null)
            {
                string keyP2p = $"p2p-baked:{vehicleId}";
                if (!_entries.TryGetValue(keyP2p, out SkinEntry? p2pEntry))
                    _entries[keyP2p] = p2pEntry = new SkinEntry(keyP2p, null, null);
                return p2pEntry;
            }
            CatalogVehicle? vehicle = _content.Catalog?.Vehicles.FirstOrDefault(v => v.Id == vehicleId);
            string? effective = !string.IsNullOrWhiteSpace(skinName)
                ? skinName
                : vehicle?.Skins.FirstOrDefault();
            string key = vehicle != null && !string.IsNullOrWhiteSpace(effective)
                ? $"{vehicle.ManifestSha256}|{effective}"
                : $"sem-pintura:{vehicleId}";
            if (!_entries.TryGetValue(key, out SkinEntry? entry))
                _entries[key] = entry = new SkinEntry(key, vehicle, effective);
            return entry;
        }

        /// <summary>Enfileira o carregamento da pintura se ainda estiver ociosa.</summary>
        internal void Request(SkinEntry? entry, long nowMs)
        {
            if (entry == null) return;
            entry.LastWantedMs = nowMs;
            if (entry.State == SkinState.Idle) entry.State = SkinState.Queued;
        }

        internal void Tick(long nowMs)
        {
            foreach (SkinEntry entry in _entries.Values)
            {
                if (entry.State == SkinState.Fetching && entry.Fetch is { IsCompleted: true }) Finish(entry, nowMs);
            }
            UnloadIdle(nowMs);

            int running = _entries.Values.Count(e => e.State == SkinState.Fetching);
            if (running >= MaxParallelFetches) return;
            foreach (SkinEntry entry in _entries.Values.Where(e => e.State == SkinState.Queued && nowMs >= e.NextAttemptMs))
            {
                if (running >= MaxParallelFetches) break;
                Start(entry);
                running++;
            }
        }

        void Start(SkinEntry entry)
        {
            if (_content == null || entry.Vehicle == null || entry.SkinName == null) return;
            CatalogVehicle vehicle = entry.Vehicle;
            string skinName = entry.SkinName;
            entry.State = SkinState.Fetching;
            entry.Attempts++;
            string installedRoot = _content.ItemRoot(ContentKind.Bus, vehicle.Folder);
            string localModsRoot = _localModsRoot;
            string cacheDir = Path.Combine(_cacheRoot, "pinturas");
            string stagingDir = Path.Combine(cacheDir, ".preparo");
            ContentClient client = _content.Client;
            CancellationToken token = _closed.Token;

            entry.Fetch = Task.Run(async () =>
            {
                Dictionary<string, string>? files = VehicleSkin.FindLocal(installedRoot, vehicle, skinName)
                    ?? VehicleSkin.FindLocal(localModsRoot, vehicle, skinName)
                    ?? await VehicleSkin.GetAsync(client, vehicle, skinName, cacheDir, stagingDir, token).ConfigureAwait(false);
                if (files == null || files.Count == 0) return null;

                var images = new Dictionary<string, PreparedImage>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, string> pair in files)
                {
                    token.ThrowIfCancellationRequested();
                    if (!File.Exists(pair.Value) || new FileInfo(pair.Value).Length > VehicleSkin.MaxImageBytes) continue;
                    byte[] bytes = await File.ReadAllBytesAsync(pair.Value, token).ConfigureAwait(false);
                    if (!VehicleSkin.HasAcceptableSize(bytes)) continue;
                    if (PreparedImage.Prepare(bytes, MaxTextureSide, compress: true) is { } image) images[pair.Key] = image;
                }
                return images.Count > 0 ? images : null;
            }, token);
        }

        void Finish(SkinEntry entry, long nowMs)
        {
            Task<Dictionary<string, PreparedImage>?> fetch = entry.Fetch!;
            entry.Fetch = null;
            if (fetch.Status == TaskStatus.RanToCompletion)
            {
                entry.Attempts = 0;
                Dictionary<string, PreparedImage>? images = fetch.Result;
                if (images == null || images.Count == 0)
                {
                    entry.State = SkinState.Unavailable;
                    return;
                }
                EnqueueBuild(entry, images);
                return;
            }
            Exception? error = fetch.Exception?.GetBaseException();
            if (_closed.IsCancellationRequested) return;
            bool retry = entry.Attempts < MaxAttempts && error is not ContentRejectedException;
            entry.State = retry ? SkinState.Queued : SkinState.Failed;
            entry.NextAttemptMs = nowMs + RetryDelayMs;
            MelonLogger.Warning($"[Multiplayer] pintura \"{entry.SkinName}\" de {entry.Vehicle?.Id}: {error?.GetType().Name}: {error?.Message}");
        }

        void EnqueueBuild(SkinEntry entry, Dictionary<string, PreparedImage> images)
        {
            entry.State = SkinState.Building;
            List<KeyValuePair<string, PreparedImage>> pending = images.ToList();
            var built = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
            int next = 0;
            _work.Add(() =>
            {
                if (_disposed) return false;
                if (next < pending.Count)
                {
                    KeyValuePair<string, PreparedImage> item = pending[next++];
                    Texture2D? texture = BuildTexture(entry, item.Value);
                    if (texture != null) built[item.Key] = texture;
                    if (next < pending.Count) return true;
                }
                if (entry.ActiveUsers == 0 && entry.State != SkinState.Building)
                {
                    ReleaseEntry(entry);
                    return false;
                }
                entry.Textures = built;
                entry.State = built.Count > 0 ? SkinState.Ready : SkinState.Unavailable;
                if (built.Count > 0)
                    MelonLogger.Msg($"[Multiplayer] pintura \"{entry.SkinName}\" de {entry.Vehicle?.Id} pronta ({built.Count} textura(s))");
                return false;
            }, "pintura");
        }

        // Sem Compress(true): pinturas reais podem ter largura que não é múltiplo de 4 (ex.: 3513×2048).
        Texture2D? BuildTexture(SkinEntry entry, PreparedImage image)
        {
            Texture2D? texture = image.CreateTexture();
            if (texture == null)
            {
                MelonLogger.Warning($"[Multiplayer] falha ao decodificar textura da pintura \"{entry.SkinName}\" de {entry.Vehicle?.Id}");
                return null;
            }
            texture.filterMode = FilterMode.Trilinear;
            texture.anisoLevel = 4;
            entry.Owned.Add(texture);
            return texture;
        }

        void UnloadIdle(long nowMs)
        {
            foreach (SkinEntry entry in _entries.Values)
            {
                if (entry.State != SkinState.Ready || entry.ActiveUsers > 0) continue;
                if (nowMs - entry.LastWantedMs < IdleUnloadMs) continue;
                ReleaseEntry(entry);
            }
        }

        /// <summary>Libera imediatamente texturas de pinturas sem nenhum fantoche ativo.</summary>
        internal void PruneUnused()
        {
            foreach (SkinEntry entry in _entries.Values)
            {
                if (entry.ActiveUsers > 0 || entry.Owned.Count == 0) continue;
                ReleaseEntry(entry);
            }
        }

        static void ReleaseEntry(SkinEntry entry)
        {
            foreach (Texture2D texture in entry.Owned)
                if (texture != null && !texture.WasCollected) UnityEngine.Object.Destroy(texture);
            entry.Owned.Clear();
            entry.Textures = null;
            if (entry.State is SkinState.Ready or SkinState.Building) entry.State = SkinState.Idle;
        }

        public void Dispose()
        {
            _disposed = true;
            _closed.Cancel();
            foreach (SkinEntry entry in _entries.Values) ReleaseEntry(entry);
            _entries.Clear();
        }
    }
}
