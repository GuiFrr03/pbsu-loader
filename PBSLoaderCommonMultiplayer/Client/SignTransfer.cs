using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Visual;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Sala privada P2P: oferece as imagens do letreiro local num <see cref="SignPackage"/> e baixa, pelo mesmo canal do
    /// visual do ônibus, o letreiro de quem usa uma linha que não existe na pasta do mapa deste jogador.
    /// </summary>
    internal sealed class SignTransfer : IDisposable
    {
        const int SendChunkBytes = 8 * 1024;
        const int MaxUploadChunksPerTick = 2;
        const int MaxConcurrentDownloads = 4;
        const long DownloadTimeoutMs = 60_000;

        sealed class Download
        {
            public string Sign = "";
            public byte[] ShaBytes = Array.Empty<byte>();
            public byte[] Buffer = Array.Empty<byte>();
            public uint NextOffset;
            public long LastActivityMs;
        }

        readonly ServerConnection _connection;
        readonly VisualSignLibrary _signs;
        readonly CancellationTokenSource _closed = new();
        readonly Dictionary<string, Download> _downloads = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string> _receivedShaBySign = new(StringComparer.OrdinalIgnoreCase);
        readonly SignOfferBook _offers = new();
        readonly List<(string Sign, string ShaHex, Task<Dictionary<string, byte[]>?> Task)> _unpacking = new();

        string _localSign = "";
        Task<byte[]?>? _prepareTask;
        byte[]? _localPackage;
        byte[]? _localSha;
        uint _uploadOffset;
        bool _uploading;
        bool _disposed;

        internal SignTransfer(ServerConnection connection, VisualSignLibrary signs)
        {
            _connection = connection;
            _signs = signs;
        }

        /// <summary>
        /// Troca o letreiro oferecido à sala. Com <paramref name="readyPackage"/> (letreiro personalizado já empacotado) o
        /// pacote vai direto; sem ele, as imagens saem da pasta <c>dest/</c> do mapa.
        /// </summary>
        internal void OnLocalSignChanged(string sign, byte[]? readyPackage = null)
        {
            if (_disposed) return;
            _localSign = sign;
            _localPackage = null;
            _localSha = null;
            _uploading = false;
            _uploadOffset = 0;
            _prepareTask = null;
            if (sign.Length == 0) return;
            if (readyPackage != null)
            {
                _prepareTask = Task.FromResult<byte[]?>(readyPackage);
                return;
            }

            Task<Dictionary<string, byte[]>?> read = _signs.ReadLocalSign(sign);
            _prepareTask = read.ContinueWith(
                done => done.Status == TaskStatus.RanToCompletion && done.Result != null ? SignPackage.Pack(done.Result) : null,
                _closed.Token, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        internal void HandleOffer(SignOffer offer)
        {
            if (_disposed) return;
            string hex = Convert.ToHexString(offer.PackageSha256).ToLowerInvariant();
            _offers.Record(offer.PlayerId, hex, offer.Sign);
            if (_receivedShaBySign.TryGetValue(offer.Sign, out string? known) && known == hex) return;
            if (_downloads.ContainsKey(hex) || _unpacking.Any(u => u.ShaHex == hex)) return;
            if (_downloads.Count >= MaxConcurrentDownloads || _signs.HasLocalSign(offer.Sign)) return;

            _downloads[hex] = new Download
            {
                Sign = offer.Sign,
                ShaBytes = (byte[])offer.PackageSha256.Clone(),
                Buffer = new byte[offer.TotalBytes],
                LastActivityMs = Environment.TickCount64,
            };
            _connection.Send(new VisualRequest(offer.PackageSha256).Encode(), reliable: true);
            MelonLogger.Msg($"[Multiplayer] P2P: pedindo letreiro \"{offer.Sign}\" ({offer.TotalBytes / 1024} KB)");
        }

        internal void OnRemoteSignChanged(ushort playerId, string sign)
        {
            if (!_disposed) DropOrphanedDownload(_offers.SignChanged(playerId, sign));
        }

        internal void OnRemotePlayerRemoved(ushort playerId)
        {
            if (!_disposed) DropOrphanedDownload(_offers.Forget(playerId));
        }

        // Sem ninguém oferecendo o pacote, nenhum bloco chega mais; a vaga volta antes do prazo de DownloadTimeoutMs.
        void DropOrphanedDownload(string? hex)
        {
            if (hex == null || !_downloads.Remove(hex, out Download? download)) return;
            MelonLogger.Msg($"[Multiplayer] P2P: letreiro \"{download.Sign}\" não é mais oferecido; download largado");
        }

        internal void HandleRequest(VisualRequest request)
        {
            if (_disposed || _localPackage == null || _localSha == null) return;
            if (!request.VisualSha256.AsSpan().SequenceEqual(_localSha)) return;
            _uploading = true;
            _uploadOffset = 0;
        }

        internal void HandleChunk(VisualChunk chunk)
        {
            if (_disposed) return;
            string hex = Convert.ToHexString(chunk.VisualSha256).ToLowerInvariant();
            if (!_downloads.TryGetValue(hex, out Download? download)) return;
            // O host recomeça do zero quando passa o envio para outro jogador que tem o mesmo pacote.
            if (chunk.Offset == 0) download.NextOffset = 0;
            if (chunk.TotalBytes != download.Buffer.Length || chunk.Offset != download.NextOffset)
            {
                _downloads.Remove(hex);
                return;
            }

            Buffer.BlockCopy(chunk.Data, 0, download.Buffer, (int)chunk.Offset, chunk.Data.Length);
            download.NextOffset += (uint)chunk.Data.Length;
            download.LastActivityMs = Environment.TickCount64;
            if (download.NextOffset < download.Buffer.Length) return;

            _downloads.Remove(hex);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(download.Buffer), download.ShaBytes))
            {
                MelonLogger.Warning($"[Multiplayer] P2P: hash inválido no letreiro \"{download.Sign}\"");
                return;
            }
            byte[] package = download.Buffer;
            _unpacking.Add((download.Sign, hex, Task.Run(() => SignPackage.Unpack(package), _closed.Token)));
        }

        internal void Tick()
        {
            if (_disposed) return;
            TickPrepare();
            TickUpload();
            TickUnpacking();
            DropStalledDownloads();
        }

        // Se o dono sai da sala no meio do envio, nenhum bloco chega mais; a vaga volta para uma nova oferta.
        void DropStalledDownloads()
        {
            if (_downloads.Count == 0) return;
            long now = Environment.TickCount64;
            foreach (string hex in _downloads.Where(d => now - d.Value.LastActivityMs > DownloadTimeoutMs).Select(d => d.Key).ToList())
            {
                MelonLogger.Warning($"[Multiplayer] P2P: letreiro \"{_downloads[hex].Sign}\" parou de chegar; desistindo");
                _downloads.Remove(hex);
            }
        }

        void TickPrepare()
        {
            if (_prepareTask is not { IsCompleted: true } done) return;
            _prepareTask = null;
            if (done.Status != TaskStatus.RanToCompletion || done.Result is not { } package)
            {
                MelonLogger.Msg($"[Multiplayer] P2P: letreiro \"{_localSign}\" sem imagens para oferecer à sala ({_signs.DescribeLookup(_localSign)})");
                return;
            }
            _localPackage = package;
            _localSha = SHA256.HashData(package);
            _connection.Send(new SignOffer(0, _localSign, _localSha, (uint)package.Length).Encode(), reliable: true);
            MelonLogger.Msg($"[Multiplayer] P2P: letreiro \"{_localSign}\" disponível para a sala ({package.Length / 1024} KB)");
        }

        void TickUpload()
        {
            if (!_uploading || _localPackage == null || _localSha == null) return;
            int sent = 0;
            while (sent < MaxUploadChunksPerTick && _uploadOffset < _localPackage.Length && _connection.CanSendReliable())
            {
                int length = (int)Math.Min(SendChunkBytes, _localPackage.Length - _uploadOffset);
                var slice = new byte[length];
                Buffer.BlockCopy(_localPackage, (int)_uploadOffset, slice, 0, length);
                _connection.Send(new VisualChunk(_localSha, _uploadOffset, (uint)_localPackage.Length, slice).Encode(), reliable: true);
                _uploadOffset += (uint)length;
                sent++;
            }
            if (_uploadOffset >= _localPackage.Length) _uploading = false;
        }

        void TickUnpacking()
        {
            for (int i = _unpacking.Count - 1; i >= 0; i--)
            {
                (string sign, string hex, Task<Dictionary<string, byte[]>?> task) = _unpacking[i];
                if (!task.IsCompleted) continue;
                _unpacking.RemoveAt(i);
                if (task.Status != TaskStatus.RanToCompletion || task.Result is not { } files)
                {
                    MelonLogger.Warning($"[Multiplayer] P2P: letreiro \"{sign}\" recebido em formato inválido");
                    continue;
                }
                _receivedShaBySign[sign] = hex;
                _signs.Provide(sign, files);
            }
        }

        public void Dispose()
        {
            _disposed = true;
            _closed.Cancel();
            _downloads.Clear();
            _unpacking.Clear();
            _offers.Clear();
            _localPackage = null;
            _localSha = null;
        }
    }
}
