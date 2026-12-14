using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Export;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonUtils;
using PBSLoaderCommonUtils.Partida;
using PBSLoaderCommonUtils.Veiculos;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Sincronização visual P2P sem LOD1/LOD2 e sem servidor HTTP: captura o ônibus real (LOD0 + pintura já aplicada)
    /// do jogador local após o spawn, guarda em cache por SHA-256, anuncia via <see cref="VisualOffer"/> e transfere
    /// blocos confiáveis de 16 KB sob demanda pelo próprio canal UDP do LiteNetLib.
    /// </summary>
    internal sealed class LocalVisualProvider : IDisposable
    {
        const float CaptureSettleSeconds = 0.5f;
        const int P2pMaxTextureSize = 1024;
        const int SendChunkBytes = 8 * 1024;
        const int MaxUploadChunksPerTick = 2;
        const long CacheQuotaBytes = 2L << 30;

        sealed class DownloadState
        {
            public byte[] ShaBytes = Array.Empty<byte>();
            public byte[] Buffer = Array.Empty<byte>();
            public uint NextOffset;
        }

        sealed class UnpackJob
        {
            public string ShaHex = "";
            public Task<(LoadedVisualPackage Loaded, IReadOnlyList<SectionBox> Bounds)> Task = null!;
        }

        readonly ServerConnection _connection;
        readonly RemoteRoster _roster;
        readonly PuppetDirector _puppets;
        readonly string _cacheDir;
        readonly CancellationTokenSource _closed = new();

        readonly Dictionary<ushort, (string ShaHex, string VehicleId)> _playerVisuals = new();
        readonly Dictionary<string, DownloadState> _downloads = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, UnpackJob> _unpacking = new(StringComparer.OrdinalIgnoreCase);

        VehicleChoice _localVehicle;
        int _seenGeneration = -1;
        float _seenAtTime;
        int _capturedGeneration = -1;
        Task<(byte[] Blob, byte[] Sha, string Hex)>? _prepareTask;
        byte[]? _localBlob;
        byte[]? _localSha;
        string? _localShaHex;
        uint _uploadOffset;
        bool _uploading;
        bool _disposed;

        internal LocalVisualProvider(ServerConnection connection, RemoteRoster roster, PuppetDirector puppets, VehicleChoice localVehicle, string contentRoot)
        {
            _connection = connection;
            _roster = roster;
            _puppets = puppets;
            _localVehicle = localVehicle;
            _cacheDir = Path.Combine(contentRoot, "p2p_visuais");
            Directory.CreateDirectory(_cacheDir);
            _roster.PlayerRemoved += OnPlayerRemoved;
            _roster.PlayerVehicleChanged += OnPlayerVehicleChanged;
        }

        internal string LocalStatusText
        {
            get
            {
                if (_prepareTask != null) return "preparando visual do seu ônibus…";
                if (_uploading && _localBlob != null) return $"enviando seu ônibus ({(_uploadOffset * 100L) / Math.Max(1, _localBlob.Length)}%)";
                if (_localShaHex != null) return "seu ônibus pronto para amigos";
                return "aguardando ônibus na pista";
            }
        }

        internal void OnVehicleSwitched(VehicleChoice newVehicle)
        {
            _localVehicle = newVehicle;
            _seenGeneration = -1;
            _capturedGeneration = -1;
            _prepareTask = null;
            _localBlob = null;
            _localSha = null;
            _localShaHex = null;
            _uploading = false;
            _uploadOffset = 0;
        }

        internal void Tick(int captureGeneration, bool vehicleAnnounced, float timeSeconds)
        {
            if (_disposed) return;
            TickLocalCapture(captureGeneration, vehicleAnnounced, timeSeconds);
            TickUpload();
            TickUnpacking();
            TickEnsureInjected();
        }

        internal void HandleOffer(VisualOffer offer)
        {
            if (_disposed || offer.TotalBytes == 0 || offer.TotalBytes > VisualChunk.MaxTotalBytes) return;
            if (!_roster.TryGet(offer.PlayerId, out RemotePlayer? player)) return;

            string hex = Convert.ToHexString(offer.VisualSha256).ToLowerInvariant();
            string vehicleId = player.Vehicle.VehicleId;
            _playerVisuals[offer.PlayerId] = (hex, vehicleId);
            VisualEntry entry = _puppets.Visuals.ForP2p(offer.PlayerId, vehicleId);
            string key = entry.Key;
            // Se o mesmo pacote já está pronto ou em montagem para esse jogador, ignora a reoferta para não derrubar o modelo.
            if (entry.State is VisualState.Ready or VisualState.Building
                && entry.Assets != null
                && string.Equals(entry.P2pShaHex, hex, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            string cachedPath = BlobPath(hex);
            if (File.Exists(cachedPath))
            {
                _puppets.Visuals.SetP2pProgress(key, offer.TotalBytes, offer.TotalBytes);
                StartUnpackFromDisk(hex, offer.VisualSha256, cachedPath);
                return;
            }

            _puppets.Visuals.SetP2pProgress(key, 0, offer.TotalBytes);
            if (!_downloads.ContainsKey(hex))
            {
                _downloads[hex] = new DownloadState
                {
                    ShaBytes = (byte[])offer.VisualSha256.Clone(),
                    Buffer = new byte[offer.TotalBytes],
                    NextOffset = 0,
                };
                _connection.Send(new VisualRequest(offer.VisualSha256).Encode(), reliable: true);
                MelonLogger.Msg($"[Multiplayer] P2P: pedindo visual de {player.Name} ({offer.TotalBytes / 1024} KB)");
            }
        }

        internal void HandleRequest(VisualRequest request)
        {
            if (_disposed || _localBlob == null || _localSha == null) return;
            if (!request.VisualSha256.AsSpan().SequenceEqual(_localSha)) return;
            _uploading = true;
            _uploadOffset = 0;
            MelonLogger.Msg($"[Multiplayer] P2P: enviando visual do seu ônibus ({_localBlob.Length / 1024} KB)");
        }

        internal void HandleChunk(VisualChunk chunk)
        {
            if (_disposed) return;
            string hex = Convert.ToHexString(chunk.VisualSha256).ToLowerInvariant();
            if (!_downloads.TryGetValue(hex, out DownloadState? dl)) return;
            if (chunk.TotalBytes != dl.Buffer.Length || chunk.Offset != dl.NextOffset)
            {
                _downloads.Remove(hex);
                FailAllForSha(hex);
                return;
            }

            Buffer.BlockCopy(chunk.Data, 0, dl.Buffer, (int)chunk.Offset, chunk.Data.Length);
            dl.NextOffset += (uint)chunk.Data.Length;
            UpdateProgressForSha(hex, dl.NextOffset, dl.Buffer.Length);

            if (dl.NextOffset < dl.Buffer.Length) return;

            _downloads.Remove(hex);
            byte[] actualSha = SHA256.HashData(dl.Buffer);
            if (!CryptographicOperations.FixedTimeEquals(actualSha, dl.ShaBytes))
            {
                MelonLogger.Warning($"[Multiplayer] P2P: hash inválido ao receber visual {hex.Substring(0, 12)}");
                FailAllForSha(hex);
                return;
            }

            byte[] completed = dl.Buffer;
            string savePath = BlobPath(hex);
            MelonLogger.Msg($"[Multiplayer] P2P: visual {hex.Substring(0, 12)} recebido ({completed.Length / 1024} KB); abrindo…");
            StartUnpackFromBytes(hex, completed, savePath);
        }

        void TickLocalCapture(int captureGeneration, bool vehicleAnnounced, float timeSeconds)
        {
            if (_prepareTask != null)
            {
                if (!_prepareTask.IsCompleted) return;
                Task<(byte[] Blob, byte[] Sha, string Hex)> done = _prepareTask;
                _prepareTask = null;
                if (done.Status == TaskStatus.RanToCompletion)
                {
                    (byte[] blob, byte[] sha, string hex) = done.Result;
                    _localBlob = blob;
                    _localSha = sha;
                    _localShaHex = hex;
                    _connection.Send(new VisualOffer(0, sha, (uint)blob.Length).Encode(), reliable: true);
                    MelonLogger.Msg($"[Multiplayer] P2P: visual do seu ônibus anunciado ({blob.Length / 1024} KB, {hex.Substring(0, 12)})");
                }
                else if (!_closed.IsCancellationRequested)
                {
                    Exception? e = done.Exception?.GetBaseException();
                    MelonLogger.Warning($"[Multiplayer] P2P: falha ao empacotar ônibus local: {e?.GetType().Name}: {e?.Message}");
                }
                return;
            }

            if (Sdk.Fase != Fase.Dirigindo || !vehicleAnnounced || captureGeneration <= 0 || captureGeneration == _capturedGeneration) return;
            if (Veiculo.Raiz == null || Veiculo.Raiz.WasCollected) return;

            // Abrir telas internas (ex.: Opções) incrementa Veiculo.Geracao sem trocar o ônibus; não reanuncia o mesmo visual.
            if (_localBlob != null && _localSha != null && _localShaHex != null)
            {
                _capturedGeneration = captureGeneration;
                return;
            }

            if (_seenGeneration != captureGeneration)
            {
                _seenGeneration = captureGeneration;
                _seenAtTime = timeSeconds;
                return;
            }
            if (timeSeconds - _seenAtTime < CaptureSettleSeconds) return;

            _capturedGeneration = captureGeneration;
            StartLocalCapture(Veiculo.Raiz.gameObject);
        }

        void StartLocalCapture(GameObject busRoot)
        {
            string busesRoot = Caminhos.ModsDeOnibus;
            string refPath = LocalRefPath(_localVehicle, busesRoot);
            CancellationToken token = _closed.Token;

            // 1. Tenta reaproveitar o pacote já capturado em disco (0 ms de captura no Unity).
            try
            {
                if (File.Exists(refPath))
                {
                    string cachedHex = File.ReadAllText(refPath).Trim();
                    string cachedBlob = BlobPath(cachedHex);
                    if (cachedHex.Length == 64 && File.Exists(cachedBlob))
                    {
                        _prepareTask = Task.Run(() =>
                        {
                            byte[] blob = File.ReadAllBytes(cachedBlob);
                            byte[] sha = SHA256.HashData(blob);
                            string actualHex = Convert.ToHexString(sha).ToLowerInvariant();
                            if (!string.Equals(actualHex, cachedHex, StringComparison.OrdinalIgnoreCase))
                                throw new ContentRejectedException("cached p2p visual hash mismatch");
                            return (blob, sha, actualHex);
                        }, token);
                        return;
                    }
                }
            }
            catch
            {
            }

            // 2. Captura o ônibus vivo (malhas + pintura já aplicada + texturas de luz) em LOD0 único.
            string tempFolder = Path.Combine(_cacheDir, ".cap_" + Guid.NewGuid().ToString("N"));
            try
            {
                ClassicModIni? ini = TryLoadLocalIni(busesRoot, _localVehicle.VehicleId);
                var litCache = new Dictionary<string, string?>(StringComparer.Ordinal);
                string? LitPath(string mark)
                {
                    if (ini == null) return null;
                    if (!litCache.TryGetValue(mark, out string? p)) litCache[mark] = p = ClassicBusLights.LitTexturePath(busesRoot, ini, mark);
                    return p;
                }

                using (var raw = new RawVisualExport(tempFolder))
                {
                    BusCapture.Capture(busRoot, raw, LitPath, maxTextureSize: P2pMaxTextureSize, liveCapture: true);
                }

                _prepareTask = Task.Run(() =>
                {
                    try
                    {
                        (byte[] blob, byte[] sha, string hex) = VisualBlobCodec.PackFolder(tempFolder);
                        SaveBlobAtomically(BlobPath(hex), blob);
                        try { File.WriteAllText(refPath, hex); } catch { }
                        EnforceCacheQuota(_cacheDir);
                        return (blob, sha, hex);
                    }
                    finally
                    {
                        TryDeleteDirectory(tempFolder);
                    }
                }, token);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                TryDeleteDirectory(tempFolder);
                MelonLogger.Warning($"[Multiplayer] P2P: não foi possível capturar o ônibus local: {e.GetType().Name}: {e.Message}");
            }
        }

        void TickUpload()
        {
            if (!_uploading || _localBlob == null || _localSha == null) return;
            int sent = 0;
            while (sent < MaxUploadChunksPerTick && _uploadOffset < _localBlob.Length && _connection.CanSendReliable())
            {
                int len = (int)Math.Min(SendChunkBytes, _localBlob.Length - _uploadOffset);
                var slice = new byte[len];
                Buffer.BlockCopy(_localBlob, (int)_uploadOffset, slice, 0, len);
                _connection.Send(new VisualChunk(_localSha, _uploadOffset, (uint)_localBlob.Length, slice).Encode(), reliable: true);
                _uploadOffset += (uint)len;
                sent++;
            }
            if (_uploadOffset >= _localBlob.Length)
            {
                _uploading = false;
                MelonLogger.Msg($"[Multiplayer] P2P: envio do seu ônibus concluído ({_localBlob.Length / 1024} KB)");
            }
        }

        void StartUnpackFromDisk(string hex, byte[] expectedSha, string path)
        {
            if (_unpacking.ContainsKey(hex)) return;
            CancellationToken token = _closed.Token;
            Task<(LoadedVisualPackage, IReadOnlyList<SectionBox>)> task = Task.Run(() =>
            {
                byte[] bytes = File.ReadAllBytes(path);
                if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(bytes), expectedSha))
                {
                    try { File.Delete(path); } catch { }
                    throw new ContentRejectedException("cached p2p visual corrupted");
                }
                try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch { }
                LoadedVisualPackage loaded = VisualBlobCodec.UnpackToLoaded(bytes);
                return (loaded, PuppetBounds.OfSections(loaded));
            }, token);
            _unpacking[hex] = new UnpackJob { ShaHex = hex, Task = task };
        }

        void StartUnpackFromBytes(string hex, byte[] blob, string savePath)
        {
            if (_unpacking.ContainsKey(hex)) return;
            CancellationToken token = _closed.Token;
            Task<(LoadedVisualPackage, IReadOnlyList<SectionBox>)> task = Task.Run(() =>
            {
                SaveBlobAtomically(savePath, blob);
                EnforceCacheQuota(_cacheDir);
                LoadedVisualPackage loaded = VisualBlobCodec.UnpackToLoaded(blob);
                return (loaded, PuppetBounds.OfSections(loaded));
            }, token);
            _unpacking[hex] = new UnpackJob { ShaHex = hex, Task = task };
        }

        void TickUnpacking()
        {
            if (_unpacking.Count == 0) return;
            foreach (UnpackJob job in _unpacking.Values.Where(j => j.Task.IsCompleted).ToList())
            {
                _unpacking.Remove(job.ShaHex);
                if (job.Task.Status == TaskStatus.RanToCompletion)
                {
                    (LoadedVisualPackage loaded, IReadOnlyList<SectionBox> bounds) = job.Task.Result;
                    foreach (KeyValuePair<ushort, (string ShaHex, string VehicleId)> kv in _playerVisuals)
                    {
                        if (!string.Equals(kv.Value.ShaHex, job.ShaHex, StringComparison.OrdinalIgnoreCase)) continue;
                        VisualEntry entry = _puppets.Visuals.ForP2p(kv.Key, kv.Value.VehicleId);
                        _puppets.Visuals.InjectP2pVisual(entry.Key, job.ShaHex, loaded, bounds);
                    }
                }
                else if (!_closed.IsCancellationRequested)
                {
                    Exception? e = job.Task.Exception?.GetBaseException();
                    MelonLogger.Warning($"[Multiplayer] P2P: falha ao abrir visual {job.ShaHex.Substring(0, 12)}: {e?.GetType().Name}: {e?.Message}");
                    FailAllForSha(job.ShaHex);
                }
            }
        }

        void UpdateProgressForSha(string hex, long done, long total)
        {
            foreach (KeyValuePair<ushort, (string ShaHex, string VehicleId)> kv in _playerVisuals)
            {
                if (string.Equals(kv.Value.ShaHex, hex, StringComparison.OrdinalIgnoreCase))
                    _puppets.Visuals.SetP2pProgress(VisualLibrary.P2pKey(kv.Key, kv.Value.VehicleId), done, total);
            }
        }

        void FailAllForSha(string hex)
        {
            foreach (KeyValuePair<ushort, (string ShaHex, string VehicleId)> kv in _playerVisuals)
            {
                if (string.Equals(kv.Value.ShaHex, hex, StringComparison.OrdinalIgnoreCase))
                    _puppets.Visuals.FailP2pVisual(VisualLibrary.P2pKey(kv.Key, kv.Value.VehicleId));
            }
        }

        void TickEnsureInjected()
        {
            if (_playerVisuals.Count == 0) return;
            // Autorrecuperação: se o fantoche foi recriado (ex.: mudança de seções após oferta) e o visual já está no cache, reinjeta.
            foreach (KeyValuePair<ushort, (string ShaHex, string VehicleId)> kv in _playerVisuals)
            {
                if (_downloads.ContainsKey(kv.Value.ShaHex) || _unpacking.ContainsKey(kv.Value.ShaHex)) continue;
                VisualEntry entry = _puppets.Visuals.ForP2p(kv.Key, kv.Value.VehicleId);
                if (entry.State != VisualState.Idle) continue;
                string cachedPath = BlobPath(kv.Value.ShaHex);
                if (!File.Exists(cachedPath)) continue;
                StartUnpackFromDisk(kv.Value.ShaHex, Convert.FromHexString(kv.Value.ShaHex), cachedPath);
            }
        }

        void OnPlayerRemoved(RemotePlayer player) => _playerVisuals.Remove(player.Id);

        void OnPlayerVehicleChanged(RemotePlayer player)
        {
            // Se o veículo mudou de fato (outro .ini), descarta a associação; se foi só atualização de SectionCount do mesmo ônibus, preserva.
            if (_playerVisuals.TryGetValue(player.Id, out (string ShaHex, string VehicleId) current)
                && !string.Equals(current.VehicleId, player.Vehicle.VehicleId, StringComparison.OrdinalIgnoreCase))
            {
                _playerVisuals.Remove(player.Id);
            }
        }

        string BlobPath(string shaHex) => Path.Combine(_cacheDir, shaHex + ".p2pvis");

        string LocalRefPath(VehicleChoice vehicle, string busesRoot)
        {
            long len = 0;
            long ticks = 0;
            try
            {
                string iniPath = Path.Combine(busesRoot, vehicle.VehicleId);
                if (File.Exists(iniPath))
                {
                    var fi = new FileInfo(iniPath);
                    len = fi.Length;
                    ticks = fi.LastWriteTimeUtc.Ticks;
                }
            }
            catch
            {
            }
            string raw = $"v2|{vehicle.VehicleId.ToLowerInvariant()}|{vehicle.Skin.ToLowerInvariant()}|{len}|{ticks}";
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).Substring(0, 16).ToLowerInvariant();
            return Path.Combine(_cacheDir, $"local_{hash}.ref");
        }

        static ClassicModIni? TryLoadLocalIni(string busesRoot, string vehicleId)
        {
            try
            {
                string path = Path.Combine(busesRoot, vehicleId);
                return File.Exists(path) ? ClassicModIni.Load(path) : null;
            }
            catch
            {
                return null;
            }
        }

        static void SaveBlobAtomically(string path, byte[] bytes)
        {
            try
            {
                string tmp = path + ".tmp";
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, path, overwrite: true);
            }
            catch
            {
            }
        }

        static void EnforceCacheQuota(string cacheDir)
        {
            try
            {
                var files = new DirectoryInfo(cacheDir).GetFiles("*.p2pvis").OrderBy(f => f.LastWriteTimeUtc).ToList();
                long total = files.Sum(f => f.Length);
                foreach (FileInfo f in files)
                {
                    if (total <= CacheQuotaBytes) break;
                    total -= f.Length;
                    try { f.Delete(); } catch { }
                }
            }
            catch
            {
            }
        }

        static void TryDeleteDirectory(string path)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, true);
            }
            catch
            {
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _closed.Cancel();
            _roster.PlayerRemoved -= OnPlayerRemoved;
            _roster.PlayerVehicleChanged -= OnPlayerVehicleChanged;
            _playerVisuals.Clear();
            _downloads.Clear();
            _unpacking.Clear();
            _localBlob = null;
            _localSha = null;
        }
    }
}
