using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Letreiro personalizado do jogador local: a pasta numerada em <c>ProtonPaths.pastaModsLetreiros</c> que o jogo usa
    /// quando a preferência <c>letreiro</c> não é -1 (<c>TrocaItinerario.ConfiguraLetreiroPersonalizado</c>). A leitura e o
    /// empacotamento rodam fora da thread principal; o resultado vira o letreiro anunciado na sala P2P.
    /// </summary>
    internal sealed class LocalCustomSign : IDisposable
    {
        const string SignPreferenceKey = "letreiro";

        sealed record ScanResult(string Folder, string Fingerprint, string? Name, byte[]? Package);

        readonly CancellationTokenSource _closed = new();
        Task<ScanResult?>? _scan;
        string? _folder;
        string _fingerprint = "";
        string? _lastError;

        /// <summary>Nome na rede e pacote do letreiro personalizado ativo, ou null se o jogador usa o letreiro do ônibus.</summary>
        internal (string Name, byte[] Package)? Current { get; private set; }

        /// <summary>Chamada a cada verificação do letreiro; uma troca de pasta ou de imagem aparece na chamada seguinte.</summary>
        internal void Refresh()
        {
            if (_scan != null)
            {
                if (!_scan.IsCompleted) return;
                Apply(_scan);
                _scan = null;
            }

            string? folder = ResolveFolder();
            if (folder == null)
            {
                _folder = null;
                _fingerprint = "";
                Current = null;
                return;
            }
            string? knownFolder = _folder;
            string knownFingerprint = _fingerprint;
            CancellationToken token = _closed.Token;
            _scan = Task.Run(() => Scan(folder, knownFolder, knownFingerprint, token), token);
        }

        static string? ResolveFolder()
        {
            try
            {
                if (!Il2Cpp.MepPrefs.hasInitialized) return null;
                int id = Il2Cpp.MepPrefs.GetInt(SignPreferenceKey, -1);
                if (id < 0) return null;
                string? root = Il2Cpp.ProtonPaths.pastaModsLetreiros;
                if (string.IsNullOrWhiteSpace(root)) return null;
                string folder = Path.Combine(root, id.ToString(CultureInfo.InvariantCulture));
                return Directory.Exists(folder) ? folder : null;
            }
            catch (Exception)
            {
                // Preferências e caminhos do jogo podem não existir ainda (tela inicial) ou lançar pela ponte Il2Cpp.
                return null;
            }
        }

        // Devolve null quando nada mudou desde a última leitura, para não reler e reempacotar as imagens a cada segundo.
        static ScanResult? Scan(string folder, string? knownFolder, string knownFingerprint, CancellationToken token)
        {
            string fingerprint = SignFolder.Fingerprint(folder);
            if (folder == knownFolder && fingerprint == knownFingerprint) return null;
            Dictionary<string, byte[]>? images = SignFolder.ReadImages(folder, token);
            byte[]? package = images == null ? null : SignPackage.Pack(images);
            if (package == null) return new ScanResult(folder, fingerprint, null, null);
            return new ScanResult(folder, fingerprint, SignFolder.CustomSignName(SHA256.HashData(package)), package);
        }

        void Apply(Task<ScanResult?> scan)
        {
            if (scan.Status != TaskStatus.RanToCompletion)
            {
                if (scan.Exception?.InnerException is { } error and (IOException or UnauthorizedAccessException or ContentRejectedException)
                    && error.Message != _lastError)
                {
                    _lastError = error.Message;
                    MelonLogger.Warning($"[Multiplayer] letreiro personalizado ilegível: {error.Message}");
                }
                return;
            }
            if (scan.Result is not { } result) return;
            _lastError = null;

            _folder = result.Folder;
            _fingerprint = result.Fingerprint;
            Current = result is { Name: { } name, Package: { } package } ? (name, package) : null;
            if (Current == null)
                MelonLogger.Msg($"[Multiplayer] letreiro personalizado sem imagem reconhecida em \"{result.Folder}\"");
            else
                MelonLogger.Msg($"[Multiplayer] letreiro personalizado lido de \"{result.Folder}\" ({result.Package!.Length / 1024} KB)");
        }

        public void Dispose()
        {
            _closed.Cancel();
            _scan = null;
            Current = null;
        }
    }
}
