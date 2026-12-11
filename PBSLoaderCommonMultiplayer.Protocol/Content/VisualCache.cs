using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>Resultado de uma passada de limpeza por cota no cache de visualização.</summary>
    public readonly record struct CacheTrimReport(long BytesBefore, long BytesAfter, int EvictedCount, long FreedBytes);

    /// <summary>
    /// Controle de cota em disco e remoção LRU para o cache de visualização (<c>&lt;cacheRoot&gt;/visual/&lt;sha&gt;</c>).
    /// Registra o último acesso de cada pacote em <c>acessos.json</c> e remove primeiro os pacotes menos usados quando o
    /// total passa da cota, preservando os pacotes pinados da partida atual e nunca atravessando links ou junções.
    /// </summary>
    public sealed class VisualCache
    {
        /// <summary>Cota padrão do plano: 5 GB.</summary>
        public const long DefaultQuotaBytes = 5L << 30;
        public const string IndexFileName = "acessos.json";
        const int MaxIndexBytes = 4 << 20;

        readonly string _cacheRoot;
        readonly string _visualRoot;
        readonly string _indexPath;
        readonly Func<DateTime> _utcNow;
        readonly object _gate = new();
        readonly Dictionary<string, long> _lastAccess = new(StringComparer.OrdinalIgnoreCase);
        bool _loaded;

        public VisualCache(string cacheRoot, Func<DateTime>? utcNow = null)
        {
            _cacheRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cacheRoot));
            _visualRoot = Path.Combine(_cacheRoot, ContentRoots.VisualFolder);
            _indexPath = Path.Combine(_visualRoot, IndexFileName);
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
        }

        /// <summary>Registra o acesso atual ao pacote <paramref name="manifestSha256"/>.</summary>
        public void Touch(string manifestSha256)
        {
            if (!ContentHash.IsWellFormed(manifestSha256)) throw new ContentRejectedException("malformed manifest hash");
            lock (_gate)
            {
                EnsureLoaded();
                _lastAccess[manifestSha256] = _utcNow().Ticks;
                SaveIndex();
            }
        }

        /// <summary>
        /// Mede as pastas de pacotes visuais no disco e remove as menos recentemente usadas até ficar em no máximo
        /// <paramref name="quotaBytes"/>. Pacotes em <paramref name="pinnedSha256"/> nunca são removidos.
        /// </summary>
        public CacheTrimReport EnforceQuota(long quotaBytes, IReadOnlyCollection<string>? pinnedSha256 = null)
        {
            if (quotaBytes < 0) throw new ArgumentOutOfRangeException(nameof(quotaBytes));
            lock (_gate)
            {
                if (!Directory.Exists(_visualRoot)) return new CacheTrimReport(0, 0, 0, 0);
                if (ContentPaths.PassesThroughLink(_cacheRoot, _visualRoot))
                    throw new ContentRejectedException("visual cache folder goes through a link");

                EnsureLoaded();
                var entries = new List<(string Sha, string Path, long Bytes, long LastAccessTicks)>();
                long total = 0;

                foreach (string folder in Directory.EnumerateDirectories(_visualRoot))
                {
                    string name = Path.GetFileName(folder);
                    if (!ContentHash.IsWellFormed(name)) continue;
                    var info = new DirectoryInfo(folder);
                    if ((info.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    long bytes = FolderBytes(folder);
                    long accessed = _lastAccess.TryGetValue(name, out long ticks) ? ticks : info.LastWriteTimeUtc.Ticks;
                    entries.Add((name, folder, bytes, accessed));
                    total += bytes;
                }

                // Limpa do índice hashes que já não estão no disco.
                var present = new HashSet<string>(entries.Select(e => e.Sha), StringComparer.OrdinalIgnoreCase);
                bool indexChanged = false;
                foreach (string stale in _lastAccess.Keys.Where(k => !present.Contains(k)).ToList())
                {
                    _lastAccess.Remove(stale);
                    indexChanged = true;
                }

                long before = total;
                int evicted = 0;
                if (total > quotaBytes)
                {
                    var pinned = pinnedSha256 == null
                        ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                        : new HashSet<string>(pinnedSha256, StringComparer.OrdinalIgnoreCase);

                    foreach ((string sha, string path, long bytes, _) in entries.OrderBy(e => e.LastAccessTicks).ThenBy(e => e.Sha, StringComparer.OrdinalIgnoreCase))
                    {
                        if (total <= quotaBytes) break;
                        if (pinned.Contains(sha)) continue;
                        if (!TryDeleteSafe(path)) continue;
                        total -= bytes;
                        evicted++;
                        if (_lastAccess.Remove(sha)) indexChanged = true;
                    }
                }

                if (indexChanged) SaveIndex();
                return new CacheTrimReport(before, total, evicted, before - total);
            }
        }

        void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            if (!File.Exists(_indexPath)) return;
            try
            {
                var info = new FileInfo(_indexPath);
                if ((info.Attributes & FileAttributes.ReparsePoint) != 0 || info.Length > MaxIndexBytes) return;
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllBytes(_indexPath), new JsonDocumentOptions { MaxDepth = 4 });
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return;
                foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
                {
                    if (ContentHash.IsWellFormed(prop.Name) && prop.Value.TryGetInt64(out long ticks))
                        _lastAccess[prop.Name] = ticks;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                _lastAccess.Clear();
            }
        }

        void SaveIndex()
        {
            try
            {
                Directory.CreateDirectory(_visualRoot);
                if (ContentPaths.PassesThroughLink(_cacheRoot, _visualRoot)) return;
                if (File.Exists(_indexPath) && (File.GetAttributes(_indexPath) & FileAttributes.ReparsePoint) != 0) return;
                string temp = _indexPath + ContentPaths.TemporarySuffix;
                using (FileStream stream = File.Create(temp))
                using (var json = new Utf8JsonWriter(stream))
                {
                    json.WriteStartObject();
                    foreach (KeyValuePair<string, long> pair in _lastAccess.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
                        json.WriteNumber(pair.Key, pair.Value);
                    json.WriteEndObject();
                }
                File.Move(temp, _indexPath, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        static long FolderBytes(string folder)
        {
            long sum = 0;
            try
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                    IgnoreInaccessible = true,
                };
                foreach (string file in Directory.EnumerateFiles(folder, "*", options))
                {
                    try
                    {
                        var info = new FileInfo(file);
                        if ((info.Attributes & FileAttributes.ReparsePoint) == 0) sum += info.Length;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
            return sum;
        }

        static bool TryDeleteSafe(string folder)
        {
            try
            {
                var dir = new DirectoryInfo(folder);
                if (!dir.Exists || (dir.Attributes & FileAttributes.ReparsePoint) != 0) return false;
                // Confere subpastas antes de apagar para nunca seguir uma junção interna.
                foreach (DirectoryInfo sub in dir.EnumerateDirectories("*", SearchOption.AllDirectories))
                {
                    if ((sub.Attributes & FileAttributes.ReparsePoint) != 0) return false;
                }
                dir.Delete(recursive: true);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }
}
