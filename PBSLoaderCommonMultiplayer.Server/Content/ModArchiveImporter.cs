using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using PBSLoaderCommonMultiplayer.Protocol.Content;

namespace PBSLoaderCommonMultiplayer.Server.Content
{
    /// <summary>
    /// Extrai automaticamente arquivos <c>.zip</c> colocados em <c>pasta_mapas</c> ou <c>pasta_onibus</c>, aceitando tanto
    /// zips com o <c>.ini</c>/<c>.map.txt</c> na raiz quanto zips com uma pasta embrulho por cima. Guarda estado em
    /// <c>.zips-importados.json</c> para pular zips já extraídos e reextrair se o arquivo mudar.
    /// </summary>
    internal static class ModArchiveImporter
    {
        public const string StateFileName = ".zips-importados.json";
        public const int MaxEntriesPerZip = 100_000;
        public const long MaxSingleEntryBytes = 2L << 30;
        public const long MaxTotalUncompressedBytes = 16L << 30;

        sealed record ImportedZipRecord(long Size, long LastWriteUtcTicks);

        /// <summary>
        /// Verifica todos os <c>.zip</c> no topo de <paramref name="folder"/> e extrai os novos ou alterados. Devolve
        /// quantos arquivos foram extraídos (0 quando nada mudou).
        /// </summary>
        public static int SyncFolder(string folder, bool isBusFolder, TextWriter report)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) return 0;
            string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
            string[] zips = Directory.GetFiles(fullRoot, "*.zip", SearchOption.TopDirectoryOnly)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (zips.Length == 0) return 0;

            Dictionary<string, ImportedZipRecord> state = LoadState(fullRoot);
            int extractedCount = 0;
            bool stateDirty = false;

            foreach (string zipPath in zips)
            {
                string zipName = Path.GetFileName(zipPath);
                var info = new FileInfo(zipPath);
                if (state.TryGetValue(zipName, out ImportedZipRecord? prev)
                    && prev.Size == info.Length
                    && prev.LastWriteUtcTicks == info.LastWriteTimeUtc.Ticks)
                {
                    continue;
                }

                try
                {
                    int files = ExtractArchive(zipPath, fullRoot, isBusFolder, out int skipped);
                    state[zipName] = new ImportedZipRecord(info.Length, info.LastWriteTimeUtc.Ticks);
                    stateDirty = true;
                    extractedCount++;
                    report.WriteLine($"zip \"{zipName}\": {files} arquivo(s) extraído(s){(skipped > 0 ? $", {skipped} ignorado(s)" : "")}");
                }
                catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException or ContentRejectedException)
                {
                    report.WriteLine($"zip \"{zipName}\": ignorado ({e.Message})");
                }
            }

            if (stateDirty) SaveState(fullRoot, state);
            return extractedCount;
        }

        static int ExtractArchive(string zipPath, string destinationRoot, bool isBusFolder, out int skipped)
        {
            skipped = 0;
            using ZipArchive archive = ZipFile.OpenRead(zipPath);
            if (archive.Entries.Count > MaxEntriesPerZip)
                throw new ContentRejectedException($"zip tem entradas demais ({archive.Entries.Count})");

            // Coleta apenas arquivos reais (sem diretórios, travessia ".." nem lixo de sistema como __MACOSX).
            var rawEntries = new List<(ZipArchiveEntry Entry, string CleanPath)>();
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue;
                string clean = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (IsJunkPath(clean) || HasUnsafeSegment(clean))
                {
                    skipped++;
                    continue;
                }
                rawEntries.Add((entry, clean));
            }
            if (rawEntries.Count == 0) return 0;

            string stripPrefix = DetectWrapperPrefix(rawEntries.Select(e => e.CleanPath), isBusFolder);
            long totalWritten = 0;
            int extracted = 0;
            var buffer = new byte[81920];

            foreach ((ZipArchiveEntry entry, string clean) in rawEntries)
            {
                string relative = stripPrefix.Length > 0 && clean.StartsWith(stripPrefix, StringComparison.OrdinalIgnoreCase)
                    ? clean.Substring(stripPrefix.Length)
                    : clean;

                string? normalized = ContentPaths.NormalizeFilePath(relative);
                if (normalized == null)
                {
                    skipped++;
                    continue;
                }

                if (entry.Length > MaxSingleEntryBytes)
                    throw new ContentRejectedException($"arquivo grande demais no zip: {normalized}");

                if (!ContentPaths.TryResolveInside(destinationRoot, normalized, out string? target))
                {
                    skipped++;
                    continue;
                }
                string? targetDir = Path.GetDirectoryName(target!);
                if (targetDir != null) Directory.CreateDirectory(targetDir);

                string temp = target + ContentPaths.TemporarySuffix;
                long entryWritten = 0;
                try
                {
                    using (Stream src = entry.Open())
                    using (var dst = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        int read;
                        while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            entryWritten += read;
                            totalWritten += read;
                            if (entryWritten > MaxSingleEntryBytes || totalWritten > MaxTotalUncompressedBytes)
                                throw new ContentRejectedException("zip excedeu o limite seguro de descompressão");
                            dst.Write(buffer, 0, read);
                        }
                    }
                    File.Move(temp, target, overwrite: true);
                    extracted++;
                }
                catch
                {
                    if (File.Exists(temp)) File.Delete(temp);
                    throw;
                }
            }

            return extracted;
        }

        // Se todos os .ini (ônibus) ou .map.txt (mapa) estão sob o mesmo prefixo de pasta embrulho (ex.: "Pacote/"),
        // remove esse prefixo para o mod ficar pronto direto na raiz da pasta de destino.
        internal static string DetectWrapperPrefix(IEnumerable<string> paths, bool isBusFolder)
        {
            List<string> list = paths.ToList();
            string suffix = isBusFolder ? ".ini" : ".map.txt";
            List<string> descriptors = list
                .Where(p => p.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
                    && !(isBusFolder && p.EndsWith(".extra.ini", StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (descriptors.Count == 0) return "";
            // Escolhe o descritor mais raso: mods podem ter .ini internos dentro de subpastas (ex.: scripts/config.ini).
            int minDepth = descriptors.Min(DepthOf);
            if (minDepth == 0) return "";

            List<string> shallow = descriptors.Where(p => DepthOf(p) == minDepth).ToList();
            int slash = shallow[0].LastIndexOf('/');
            string prefix = shallow[0].Substring(0, slash + 1);
            return shallow.All(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                && list.All(p => p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                ? prefix
                : "";
        }

        static int DepthOf(string path)
        {
            int count = 0;
            foreach (char c in path) if (c == '/') count++;
            return count;
        }

        static bool HasUnsafeSegment(string path)
        {
            foreach (string segment in path.Split('/'))
            {
                if (segment == ".." || segment == "." || segment.IndexOf(':') >= 0) return true;
            }
            return false;
        }

        static bool IsJunkPath(string path)
        {
            if (path.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase)) return true;
            string name = Path.GetFileName(path);
            return name.Equals(".DS_Store", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase)
                || name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase);
        }

        static Dictionary<string, ImportedZipRecord> LoadState(string root)
        {
            string path = Path.Combine(root, StateFileName);
            if (!File.Exists(path)) return new Dictionary<string, ImportedZipRecord>(StringComparer.OrdinalIgnoreCase);
            try
            {
                var loaded = JsonSerializer.Deserialize<Dictionary<string, ImportedZipRecord>>(File.ReadAllText(path));
                return loaded != null
                    ? new Dictionary<string, ImportedZipRecord>(loaded, StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, ImportedZipRecord>(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                return new Dictionary<string, ImportedZipRecord>(StringComparer.OrdinalIgnoreCase);
            }
        }

        static void SaveState(string root, Dictionary<string, ImportedZipRecord> state)
        {
            string path = Path.Combine(root, StateFileName);
            string temp = path + ContentPaths.TemporarySuffix;
            try
            {
                File.WriteAllText(temp, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(temp, path, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }
}
