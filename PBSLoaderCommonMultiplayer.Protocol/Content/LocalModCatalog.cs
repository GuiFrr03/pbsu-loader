using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Validation;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>Mapa clássico instalado na pasta local de mapas do jogador (para salas privadas P2P).</summary>
    public sealed record LocalMapInfo(string Name, string MapFile, string MapsFolder);

    /// <summary>Ônibus clássico instalado na pasta local de ônibus do jogador (para salas privadas P2P).</summary>
    public sealed record LocalBusInfo(
        string Id,
        string DisplayName,
        string BusesFolder,
        string? BaseDir,
        string? PreviewPath,
        IReadOnlyList<string> Skins);

    /// <summary>
    /// Descobre mapas (<c>*.map.txt</c>) e ônibus (<c>*.ini</c>) diretamente nas pastas de mods do jogador (somente
    /// leitura), usado pelo modo Sala Privada P2P sem lista estática de mods nem <c>mp-servidor</c>.
    /// </summary>
    public static class LocalModCatalog
    {
        const string MapSuffix = ".map.txt";
        const string BusSuffix = ".ini";
        const string SkinSuffix = ".txt";

        static readonly string[] PreviewCandidates = { "preview.png", "preview.jpg", "preview.jpeg" };

        /// <summary>Lista todos os mapas válidos em <paramref name="mapsFolder"/>, ordenados por nome.</summary>
        public static IReadOnlyList<LocalMapInfo> ScanMaps(string? mapsFolder)
        {
            if (string.IsNullOrWhiteSpace(mapsFolder) || !Directory.Exists(mapsFolder))
                return Array.Empty<LocalMapInfo>();

            var result = new List<LocalMapInfo>();
            try
            {
                foreach (string path in Directory.EnumerateFiles(mapsFolder, "*.map.txt", SearchOption.TopDirectoryOnly))
                {
                    string file = Path.GetFileName(path);
                    if (!TextRules.IsSafeFileName(file) || file.Length <= MapSuffix.Length) continue;
                    string name = file.Substring(0, file.Length - MapSuffix.Length);
                    if (!TextRules.IsDisplayText(name, ProtocolLimits.MaxServerTextBytes)) continue;
                    result.Add(new LocalMapInfo(name, file, mapsFolder));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
            result.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
            return result;
        }

        /// <summary>Procura um mapa instalado cujo nome (ou nome de arquivo) bata com <paramref name="announcedMapName"/>.</summary>
        public static LocalMapInfo? FindMap(string? mapsFolder, string? announcedMapName)
        {
            if (string.IsNullOrWhiteSpace(announcedMapName)) return null;
            string wanted = announcedMapName.Trim();
            if (wanted.EndsWith(MapSuffix, StringComparison.OrdinalIgnoreCase))
                wanted = wanted.Substring(0, wanted.Length - MapSuffix.Length);

            foreach (LocalMapInfo map in ScanMaps(mapsFolder))
            {
                if (string.Equals(map.Name, wanted, StringComparison.OrdinalIgnoreCase))
                    return map;
            }
            return null;
        }

        /// <summary>Lista todos os ônibus clássicos válidos em <paramref name="busesFolder"/> com suas pinturas e prévia.</summary>
        public static IReadOnlyList<LocalBusInfo> ScanBuses(string? busesFolder)
        {
            if (string.IsNullOrWhiteSpace(busesFolder) || !Directory.Exists(busesFolder))
                return Array.Empty<LocalBusInfo>();

            var result = new List<LocalBusInfo>();
            try
            {
                foreach (string path in Directory.EnumerateFiles(busesFolder, "*.ini", SearchOption.TopDirectoryOnly))
                {
                    string file = Path.GetFileName(path);
                    if (!TextRules.IsValidIdentifier(file) || file.Length <= BusSuffix.Length) continue;

                    string display = Path.GetFileNameWithoutExtension(file);
                    string? baseDir = null;
                    string? preview = null;
                    var skins = new List<string>();

                    try
                    {
                        ClassicModIni ini = ClassicModIni.Load(path);
                        string? iniName = ini.Get("mod", "name")?.Trim();
                        if (!string.IsNullOrWhiteSpace(iniName)) display = iniName;
                        baseDir = ContentPaths.NormalizeFolderPath(ini.Get("mod", "baseDir"));
                        if (baseDir != null)
                        {
                            string baseFull = Path.Combine(busesFolder, baseDir.Replace('/', Path.DirectorySeparatorChar));
                            preview = FindPreview(baseFull);
                            skins.AddRange(ScanSkins(baseFull));
                        }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ContentRejectedException)
                    {
                    }

                    result.Add(new LocalBusInfo(file, display, busesFolder, baseDir, preview, skins));
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }

            result.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.DisplayName, b.DisplayName));
            return result;
        }

        /// <summary>Encontra a imagem principal de uma pintura local do ônibus para exibir na prévia, ou null.</summary>
        public static string? FindSkinPreview(LocalBusInfo bus, string skinFile)
        {
            if (string.IsNullOrWhiteSpace(bus.BaseDir) || !TextRules.IsSafeFileName(skinFile)) return null;
            try
            {
                string skinsDir = Path.Combine(bus.BusesFolder, bus.BaseDir.Replace('/', Path.DirectorySeparatorChar), "skins");
                string skinTxt = Path.Combine(skinsDir, skinFile);
                if (!File.Exists(skinTxt)) return null;
                ClassicModIni ini = ClassicModIni.Load(skinTxt);
                string? imageRel = ini.Get("skin", "skin001") ?? ini.Get("skin", "skin002") ?? ini.Get("skin", "skin000");
                if (string.IsNullOrWhiteSpace(imageRel)) return null;
                string normalized = imageRel.Trim().Replace('\\', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                string candidate = Path.Combine(skinsDir, normalized);
                if (File.Exists(candidate)) return candidate;
                string fromBase = Path.Combine(bus.BusesFolder, bus.BaseDir.Replace('/', Path.DirectorySeparatorChar), normalized);
                return File.Exists(fromBase) ? fromBase : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return null;
            }
        }

        static string? FindPreview(string baseFolder)
        {
            if (!Directory.Exists(baseFolder)) return null;
            foreach (string name in PreviewCandidates)
            {
                string path = Path.Combine(baseFolder, name);
                if (File.Exists(path)) return path;
            }
            return null;
        }

        static IEnumerable<string> ScanSkins(string baseFolder)
        {
            string skinsDir = Path.Combine(baseFolder, "skins");
            if (!Directory.Exists(skinsDir)) return Array.Empty<string>();
            var list = new List<string>();
            try
            {
                foreach (string path in Directory.EnumerateFiles(skinsDir, "*.txt", SearchOption.TopDirectoryOnly))
                {
                    string file = Path.GetFileName(path);
                    if (!TextRules.IsValidIdentifier(file) || file.Length <= SkinSuffix.Length) continue;
                    list.Add(file);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list;
        }
    }
}
