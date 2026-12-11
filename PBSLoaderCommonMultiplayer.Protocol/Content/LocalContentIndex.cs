using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>
    /// O que já existe nas pastas de mods do jogador. A varredura só lê tamanho e data; o hash é calculado quando um
    /// arquivo tem o tamanho de algum procurado, e fica em cache por caminho, tamanho e data de escrita. Uma thread só.
    /// </summary>
    public sealed class LocalContentIndex
    {
        const int CacheFormat = 1;
        const int MaxCacheBytes = 64 << 20;

        readonly IReadOnlyList<string> _roots;
        readonly string _cacheFile;
        readonly Dictionary<long, List<string>> _bySize = new();
        readonly Dictionary<string, CachedHash> _hashes = new(StringComparer.OrdinalIgnoreCase);
        bool _cacheLoaded;

        public LocalContentIndex(IReadOnlyList<string> roots, string cacheFile)
        {
            _roots = roots;
            _cacheFile = cacheFile;
        }

        public int FileCount { get; private set; }

        /// <summary>Quantos arquivos tiveram o hash calculado (não veio do cache) desde a criação.</summary>
        public int HashesComputed { get; private set; }

        public void Scan()
        {
            if (!_cacheLoaded) LoadCache();
            _cacheLoaded = true;
            _bySize.Clear();
            FileCount = 0;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
                IgnoreInaccessible = true,
            };
            foreach (string root in _roots)
            {
                if (!Directory.Exists(root)) continue;
                foreach (string path in Directory.EnumerateFiles(root, "*", options))
                {
                    if (ContentPaths.NormalizeFilePath(Path.GetFileName(path)) == null) continue;
                    long? size = SizeOf(path);
                    if (size == null) continue;
                    if (!_bySize.TryGetValue(size.Value, out List<string>? list)) _bySize[size.Value] = list = new List<string>();
                    list.Add(path);
                    FileCount++;
                }
            }
        }

        /// <summary>
        /// Um arquivo local com esse conteúdo, ou null. Arquivos dentro de <paramref name="excludeFolder"/> não contam:
        /// é a raiz que está sendo instalada, e a cópia poderia ler um arquivo que a própria instalação já sobrescreveu.
        /// </summary>
        public string? Find(long size, string sha256, string? excludeFolder = null)
        {
            if (!_bySize.TryGetValue(size, out List<string>? candidates)) return null;
            string? excluded = excludeFolder == null ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(excludeFolder)) + Path.DirectorySeparatorChar;
            foreach (string path in candidates)
            {
                if (excluded != null && Path.GetFullPath(path).StartsWith(excluded, StringComparison.OrdinalIgnoreCase)) continue;
                if (HashOf(path) == sha256) return path;
            }
            return null;
        }

        /// <summary>
        /// Hash de um arquivo, do cache quando tamanho e data não mudaram; null se ele sumiu ou não pode ser lido (o índice
        /// só economiza download, então um arquivo preso por outro programa é apenas ignorado).
        /// </summary>
        public string? HashOf(string path)
        {
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists) return null;
                long ticks = info.LastWriteTimeUtc.Ticks;
                if (_hashes.TryGetValue(path, out CachedHash cached) && cached.Size == info.Length && cached.Ticks == ticks)
                    return cached.Sha256;
                string sha = ContentHash.OfFile(path);
                HashesComputed++;
                _hashes[path] = new CachedHash(info.Length, ticks, sha);
                return sha;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        static long? SizeOf(string path)
        {
            try
            {
                return new FileInfo(path).Length;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <summary>Grava o cache de hashes, sem as entradas de arquivos que sumiram.</summary>
        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_cacheFile))!);
            string temporary = _cacheFile + ContentPaths.TemporarySuffix;
            using (FileStream stream = File.Create(temporary))
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                json.WriteNumber("format", CacheFormat);
                json.WriteStartArray("entries");
                foreach (KeyValuePair<string, CachedHash> entry in _hashes)
                {
                    if (!File.Exists(entry.Key)) continue;
                    json.WriteStartObject();
                    json.WriteString("path", entry.Key);
                    json.WriteNumber("size", entry.Value.Size);
                    json.WriteNumber("ticks", entry.Value.Ticks);
                    json.WriteString("sha256", entry.Value.Sha256);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            File.Move(temporary, _cacheFile, overwrite: true);
        }

        // Cache corrompido ou de outro formato é descartado: o pior caso é recalcular hashes.
        void LoadCache()
        {
            _hashes.Clear();
            var info = new FileInfo(_cacheFile);
            if (!info.Exists || info.Length > MaxCacheBytes) return;
            try
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(_cacheFile));
                JsonElement root = document.RootElement;
                if (root.GetProperty("format").GetInt32() != CacheFormat) return;
                foreach (JsonElement entry in root.GetProperty("entries").EnumerateArray())
                {
                    string? sha = entry.GetProperty("sha256").GetString();
                    string? path = entry.GetProperty("path").GetString();
                    if (path == null || !ContentHash.IsWellFormed(sha)) continue;
                    _hashes[path] = new CachedHash(entry.GetProperty("size").GetInt64(), entry.GetProperty("ticks").GetInt64(), sha!);
                }
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
            {
                _hashes.Clear();
            }
        }

        readonly record struct CachedHash(long Size, long Ticks, string Sha256);
    }
}
