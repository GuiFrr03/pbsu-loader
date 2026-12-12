using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Logging;
using PBSLoaderCommonMultiplayer.Server.Visual;
using PBSLoaderCommonMultiplayer.Protocol.Visual;

namespace PBSLoaderCommonMultiplayer.Server.Content
{
    internal sealed record PrepareResult(ContentCatalog? Catalog, IReadOnlyList<string> Errors);

    /// <summary>
    /// O <c>mp-servidor preparar</c>: monta o item do mapa e os itens de ônibus, grava blocos e manifestos e, por último, o
    /// catálogo. Nada é apagado, então um cliente que leu o catálogo anterior continua achando o que ele aponta.
    /// </summary>
    internal static class ContentPreparer
    {
        public const string CatalogFileName = CatalogJson.FileName;
        public const string ManifestFolder = "manifestos";
        public const string ChunkFolder = "blocos";
        public const string VisualFolder = "visual";

        sealed record BusGroup(string Folder, List<(string Ini, ClassicModIni Data)> Variants);

        public static PrepareResult Prepare(ServerConfig config, ISessionLog log, TextWriter report, Func<DateTime> utcNow)
        {
            ContentConfig content = config.Content;
            var errors = new List<string>();
            if (content.MapFolder.Length == 0) errors.Add("conteudo.pasta_mapas é obrigatório");
            if (content.BusFolder.Length == 0) errors.Add("conteudo.pasta_onibus é obrigatório");
            bool autoDiscoverBuses = content.AutoPrepare && content.Buses.Count == 0
                || content.Buses.Any(b => b == "*");
            if (content.Buses.Count == 0 && !autoDiscoverBuses) errors.Add("conteudo.onibus precisa de pelo menos um .ini");
            if (errors.Count > 0) return new PrepareResult(null, errors);

            try
            {
                if (content.AutoPrepare)
                {
                    Directory.CreateDirectory(content.MapFolder);
                    Directory.CreateDirectory(content.BusFolder);
                }
                ModArchiveImporter.SyncFolder(content.MapFolder, isBusFolder: false, report);
                ModArchiveImporter.SyncFolder(content.BusFolder, isBusFolder: true, report);
                return PrepareItems(config, autoDiscoverBuses, log, report, utcNow, errors);
            }
            catch (Exception e) when (e is ContentRejectedException or IOException or UnauthorizedAccessException or InvalidDataException)
            {
                errors.Add(e.Message);
                return new PrepareResult(null, errors);
            }
        }

        static PrepareResult PrepareItems(ServerConfig config, bool autoDiscoverBuses, ISessionLog log, TextWriter report, Func<DateTime> utcNow, List<string> errors)
        {
            ContentConfig content = config.Content;
            string? resolvedMapName = ResolveMapName(config.MapName, content.MapFolder, errors);
            IReadOnlyList<string> busInis = autoDiscoverBuses ? DiscoverBuses(content.BusFolder, errors) : content.Buses;
            if (errors.Count > 0) return new PrepareResult(null, errors);

            string mapName = resolvedMapName!;
            string mapFile = mapName + ".map.txt";
            string? mapFolder = ReadMapFolder(content.MapFolder, mapFile, errors);
            List<BusGroup> groups = ReadBusGroups(content.BusFolder, busInis, errors);
            if (errors.Count > 0) return new PrepareResult(null, errors);

            var sink = new DirectoryChunkSink(Path.Combine(content.PreparedFolder, ChunkFolder));
            (ContentManifest mapManifest, string mapSha) = BuildItem(content, content.MapFolder, new[] { mapFile, mapFolder! }, ContentKind.Map,
                mapName, sink, report);
            var vehicles = new List<CatalogVehicle>();
            var withoutVisual = new List<string>();
            foreach (BusGroup group in groups)
            {
                IEnumerable<string> entries = group.Variants.Select(v => v.Ini).Append(group.Folder);
                (ContentManifest manifest, string sha) = BuildItem(content, content.BusFolder, entries, ContentKind.Bus, group.Folder, sink, report);
                foreach ((string ini, ClassicModIni data) in group.Variants)
                {
                    List<CatalogItem>? visual = BuildVisual(content, sha, ini, data, group.Folder, sink, report);
                    if (visual == null) withoutVisual.Add(ini);
                    vehicles.Add(Describe(content.BusFolder, ini, data, group.Folder, manifest, sha) with { Visual = visual });
                }
            }
            if (withoutVisual.Count > 0)
            {
                report.WriteLine($"Sem pacote de visualização: {string.Join(", ", withoutVisual)}. Para exportar, abra o jogo com "
                    + $"--pbsloadercommonmultiplayer-exportar=\"{Path.GetFullPath(content.PreparedFolder)}\" e rode o preparar de novo.");
            }

            var catalog = new ContentCatalog(config.ServerName, content.BaseUrl, utcNow(),
                new CatalogMap(mapFile, mapName, mapSha, mapManifest.TotalBytes), vehicles);
            WriteAtomically(Path.Combine(content.PreparedFolder, CatalogFileName), CatalogJson.Write(catalog));
            log.Write(new SessionEvent(utcNow(), "content_prepared",
                Reason: $"map {mapName} {mapSha}; " + string.Join("; ", vehicles.Select(v => $"{v.Id} {v.ManifestSha256}"))));
            return new PrepareResult(catalog, errors);
        }

        static string? ResolveMapName(string configuredName, string mapsFolder, List<string> errors)
        {
            if (configuredName.Length > 0) return configuredName;
            string[] maps = Directory.GetFiles(mapsFolder, "*.map.txt", SearchOption.TopDirectoryOnly)
                .Select(p => Path.GetFileName(p))
                .Where(n => n.Length > ".map.txt".Length)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            if (maps.Length == 0)
            {
                errors.Add($"nenhum arquivo .map.txt encontrado em {mapsFolder}; coloque o .zip do mapa lá ou configure mapa.nome");
                return null;
            }
            if (maps.Length > 1)
            {
                string list = string.Join(", ", maps.Select(m => m.Substring(0, m.Length - ".map.txt".Length)));
                errors.Add($"vários mapas encontrados em {mapsFolder} ({list}); defina mapa.nome no servidor.toml");
                return null;
            }
            return maps[0].Substring(0, maps[0].Length - ".map.txt".Length);
        }

        static List<string> DiscoverBuses(string busesFolder, List<string> errors)
        {
            var found = new List<string>();
            foreach (string path in Directory.GetFiles(busesFolder, "*.ini", SearchOption.TopDirectoryOnly)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                string ini = Path.GetFileName(path);
                if (ini.EndsWith(".extra.ini", StringComparison.OrdinalIgnoreCase) || !TextRules.IsValidIdentifier(ini)) continue;
                try
                {
                    ClassicModIni data = ClassicModIni.Load(path);
                    string? folder = ContentPaths.NormalizeFolderPath(data.Get("config", "baseDir"));
                    if (folder == null || folder.Contains('/') || !Directory.Exists(Path.Combine(busesFolder, folder))) continue;
                    found.Add(ini);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                }
            }
            if (found.Count == 0)
                errors.Add($"nenhum ônibus (.ini) válido encontrado em {busesFolder}; coloque os .zip dos ônibus lá");
            return found;
        }

        static (ContentManifest Manifest, string Sha256) BuildItem(ContentConfig content, string root, IEnumerable<string> entries, ContentKind kind,
            string name, IChunkSink sink, TextWriter report)
        {
            BuildResult result = ManifestBuilder.BuildFromEntries(root, entries, kind, name, sink);
            byte[] json = ManifestJson.Write(result.Manifest);
            string sha = ContentHash.Of(json);
            string path = Path.Combine(content.PreparedFolder, ManifestFolder, sha + ".json");
            if (!File.Exists(path)) WriteAtomically(path, json);

            long stored = result.Manifest.Files.SelectMany(f => f.Chunks).GroupBy(c => c.Sha256).Sum(g => (long)g.First().StoredSize);
            report.WriteLine($"{name}: {result.Manifest.Files.Count} arquivos, {Megabytes(result.Manifest.TotalBytes)} MB, guardado {Megabytes(stored)} MB");
            foreach (string skipped in result.Skipped) report.WriteLine("  pulado: " + skipped);
            return (result.Manifest, sha);
        }

        // Exportação quebrada conta como ausente, para não segurar os outros ônibus.
        static List<CatalogItem>? BuildVisual(ContentConfig content, string busSha, string ini, ClassicModIni data, string baseFolder,
            IChunkSink sink, TextWriter report)
        {
            try
            {
                string raw = VisualPackageFiles.RawFolder(content.PreparedFolder, busSha, ini);
                if (!File.Exists(Path.Combine(raw, VisualPackageFiles.Description)))
                {
                    if (HeadlessBusExporter.TryExport(content.BusFolder, ini, data, baseFolder, raw, out string reason))
                    {
                        report.WriteLine($"{ini}: pacote visual gerado automaticamente sem o jogo (.3ds -> DXT)");
                    }
                    else
                    {
                        if (reason.Contains("protegido", StringComparison.OrdinalIgnoreCase))
                            report.WriteLine($"{ini}: {reason}");
                        return null;
                    }
                }
                string stem = Path.GetFileName(raw);
                VisualPackage package = VisualLodBuilder.ReadRaw(raw);
                report.WriteLine($"{ini}, pacote de visualização:");
                var levels = new List<CatalogItem>();
                for (int lod = 0; lod < VisualLodBuilder.Levels.Count; lod++)
                {
                    string folder = raw;
                    VisualPackage level = package;
                    if (lod > 0)
                    {
                        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(content.PreparedFolder));
                        folder = Path.Combine(root, VisualFolder, busSha, stem, "lod" + lod.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        if (ContentPaths.PassesThroughLink(root, folder)) throw new ContentRejectedException("visual level folder goes through a link");
                        VisualLodBuilder.WriteLevel(package, raw, lod, folder);
                        level = VisualLodBuilder.ReadLevel(folder);
                    }
                    (ContentManifest manifest, string sha) = BuildItem(content, folder, VisualPackageFiles.All(level), ContentKind.Visual,
                        "LOD" + lod.ToString(System.Globalization.CultureInfo.InvariantCulture), sink, report);
                    levels.Add(new CatalogItem(sha, manifest.TotalBytes));
                }
                return levels;
            }
            catch (Exception e) when (e is ContentRejectedException or IOException or UnauthorizedAccessException)
            {
                report.WriteLine($"{ini}: pacote de visualização recusado ({e.Message}); exporte esse ônibus de novo.");
                return null;
            }
        }

        static string? ReadMapFolder(string mapsRoot, string mapFile, List<string> errors)
        {
            string path = Path.Combine(mapsRoot, mapFile);
            if (!File.Exists(path))
            {
                errors.Add("mapa não encontrado: " + path);
                return null;
            }
            string? folder = ContentPaths.NormalizeFolderPath(ClassicModIni.Load(path).Get("map", "baseDir"));
            if (folder == null || !Directory.Exists(Path.Combine(mapsRoot, folder)))
            {
                errors.Add($"{mapFile}: [map] baseDir ausente, inseguro ou sem a pasta correspondente");
                return null;
            }
            return folder;
        }

        static List<BusGroup> ReadBusGroups(string busesRoot, IReadOnlyList<string> inis, List<string> errors)
        {
            var groups = new List<BusGroup>();
            foreach (string ini in inis.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                string path = Path.Combine(busesRoot, ini);
                if (!TextRules.IsValidIdentifier(ini) || !ini.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                {
                    errors.Add("ônibus não encontrado: " + ini);
                    continue;
                }
                ClassicModIni data = ClassicModIni.Load(path);
                string? folder = ContentPaths.NormalizeFolderPath(data.Get("config", "baseDir"));
                if (folder == null || folder.Contains('/') || !Directory.Exists(Path.Combine(busesRoot, folder)))
                {
                    errors.Add($"{ini}: [config] baseDir ausente, inseguro ou sem a pasta correspondente");
                    continue;
                }
                BusGroup? group = groups.FirstOrDefault(g => string.Equals(g.Folder, folder, StringComparison.OrdinalIgnoreCase));
                if (group == null) groups.Add(group = new BusGroup(folder, new List<(string, ClassicModIni)>()));
                group.Variants.Add((ini, data));
            }
            return groups;
        }

        static CatalogVehicle Describe(string busesRoot, string ini, ClassicModIni data, string folder, ContentManifest manifest, string sha)
        {
            string stem = Path.GetFileNameWithoutExtension(ini);
            string? displayName = data.Get("mod", "name");
            if (displayName == null || !TextRules.IsDisplayText(displayName, CatalogJson.MaxDisplayBytes)) displayName = stem;

            string? wantedPreview = data.Get("mod", "preview") is string p ? ContentPaths.NormalizeFilePath(folder + "/" + p) : null;
            string? preview = wantedPreview == null ? null
                : manifest.Files.FirstOrDefault(f => string.Equals(f.Path, wantedPreview, StringComparison.OrdinalIgnoreCase))?.Path;

            string? url = data.Get("mod", "url");
            if (url != null && !CatalogJson.IsWebUrl(url)) url = null;

            string skinsPrefix = folder + "/" + (ContentPaths.NormalizeFolderPath(data.Get("folders", "skins")) ?? "skins") + "/";
            List<string> skins = SkinNames(busesRoot, skinsPrefix, manifest);
            return new CatalogVehicle(ini, displayName, folder, sha, manifest.TotalBytes, preview, url, skins);
        }

        // Mesma lista de pinturas do jogo (OnibusMod.Skins na Interface): os .txt com ao menos um [skin] skinNNN que aponta
        // para arquivo existente; sem nenhum, as imagens soltas da pasta. O nome é o que vai no skinDoMod.
        static List<string> SkinNames(string busesRoot, string skinsPrefix, ContentManifest manifest)
        {
            var known = new HashSet<string>(manifest.Files.Select(f => f.Path), StringComparer.OrdinalIgnoreCase);
            List<string> inFolder = known
                .Where(p => p.StartsWith(skinsPrefix, StringComparison.OrdinalIgnoreCase) && p.IndexOf('/', skinsPrefix.Length) < 0)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            List<string> chosen = inFolder
                .Where(p => p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) && HasSkinSlot(Path.Combine(busesRoot, p), skinsPrefix, known))
                .ToList();
            if (chosen.Count == 0) chosen = inFolder.Where(IsSkinImage).ToList();
            return chosen.Select(p => p.Substring(skinsPrefix.Length)).Where(TextRules.IsValidIdentifier).Take(CatalogJson.MaxSkinsPerVehicle).ToList();
        }

        static bool HasSkinSlot(string descriptor, string skinsPrefix, HashSet<string> known)
        {
            ClassicModIni skin = ClassicModIni.Load(descriptor);
            for (int slot = 1; slot <= 10; slot++)
            {
                if (skin.Get("skin", "skin" + slot.ToString("000", CultureInfo.InvariantCulture)) is string entry
                    && ContentPaths.NormalizeFilePath(skinsPrefix + entry) is string path && known.Contains(path)) return true;
            }
            return false;
        }

        static bool IsSkinImage(string path) =>
            path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".tga", StringComparison.OrdinalIgnoreCase);

        static void WriteAtomically(string path, byte[] content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string temporary = path + ContentPaths.TemporarySuffix;
            File.WriteAllBytes(temporary, content);
            // O HTTP pode estar lendo o catálogo neste instante, e no Windows a troca falha enquanto ele estiver aberto.
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(temporary, path, overwrite: true);
                    return;
                }
                catch (Exception e) when (attempt < MoveAttempts && e is IOException or UnauthorizedAccessException)
                {
                    Thread.Sleep(100);
                }
            }
        }

        const int MoveAttempts = 20;

        static string Megabytes(long bytes) => (bytes / 1048576.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
    }
}
