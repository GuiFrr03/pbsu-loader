using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Security;

namespace PBSLoaderCommonMultiplayer.Protocol.Servers
{
    public enum TrustOutcome { FirstUse, Trusted, Mismatch }

    public readonly record struct TrustCheck(TrustOutcome Outcome, string PresentedFingerprint, string? SavedFingerprint);

    /// <summary>
    /// Guarda as impressões digitais das chaves públicas dos servidores já visitados (TOFU — confiança no primeiro uso)
    /// em <c>identidades.json</c>. Se um servidor conhecido aparecer com outra chave, o cliente bloqueia e avisa antes de
    /// baixar conteúdo ou enviar senha.
    /// </summary>
    public sealed class ServerTrustStore
    {
        public const string FileName = "identidades.json";
        const int MaxFileBytes = 4 << 20;

        readonly string _root;
        readonly string _filePath;
        readonly object _gate = new();
        readonly Dictionary<string, string> _fingerprints = new(StringComparer.OrdinalIgnoreCase);
        bool _loaded;

        public ServerTrustStore(string folder)
        {
            _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            _filePath = Path.Combine(_root, FileName);
        }

        public TrustCheck Check(string serverKey, ReadOnlySpan<byte> publicKey)
        {
            string key = NormalizeKey(serverKey);
            string presented = ServerIdentity.FingerprintOf(publicKey);
            lock (_gate)
            {
                EnsureLoaded();
                if (!_fingerprints.TryGetValue(key, out string? saved))
                    return new TrustCheck(TrustOutcome.FirstUse, presented, null);
                return string.Equals(saved, presented, StringComparison.OrdinalIgnoreCase)
                    ? new TrustCheck(TrustOutcome.Trusted, presented, saved)
                    : new TrustCheck(TrustOutcome.Mismatch, presented, saved);
            }
        }

        /// <summary>Grava (ou substitui, após confirmação do jogador) a impressão digital do servidor.</summary>
        public string Trust(string serverKey, ReadOnlySpan<byte> publicKey)
        {
            string key = NormalizeKey(serverKey);
            string fingerprint = ServerIdentity.FingerprintOf(publicKey);
            lock (_gate)
            {
                EnsureLoaded();
                _fingerprints[key] = fingerprint;
                Save();
            }
            return fingerprint;
        }

        public bool Forget(string serverKey)
        {
            string key = NormalizeKey(serverKey);
            lock (_gate)
            {
                EnsureLoaded();
                if (!_fingerprints.Remove(key)) return false;
                Save();
                return true;
            }
        }

        static string NormalizeKey(string serverKey)
        {
            if (string.IsNullOrWhiteSpace(serverKey)) throw new ArgumentException("server key", nameof(serverKey));
            return serverKey.Trim().ToLowerInvariant();
        }

        void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            if (!File.Exists(_filePath)) return;
            try
            {
                var info = new FileInfo(_filePath);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > MaxFileBytes) return;
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(_filePath), new JsonDocumentOptions { MaxDepth = 4 });
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
                foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
                {
                    string? fp = prop.Value.ValueKind == JsonValueKind.String ? prop.Value.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(prop.Name) && fp != null && ContentHash.IsWellFormed(fp))
                        _fingerprints[prop.Name.Trim().ToLowerInvariant()] = fp;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                _fingerprints.Clear();
            }
        }

        void Save()
        {
            try
            {
                Directory.CreateDirectory(_root);
                if (ContentPaths.PassesThroughLink(Path.GetPathRoot(_root) ?? _root, _root)) return;
                if (File.Exists(_filePath) && (File.GetAttributes(_filePath) & FileAttributes.ReparsePoint) != 0) return;
                string temp = _filePath + ContentPaths.TemporarySuffix;
                using (FileStream stream = File.Create(temp))
                using (var json = new Utf8JsonWriter(stream))
                {
                    json.WriteStartObject();
                    foreach (KeyValuePair<string, string> pair in _fingerprints.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                        json.WriteString(pair.Key, pair.Value);
                    json.WriteEndObject();
                }
                File.Move(temp, _filePath, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
