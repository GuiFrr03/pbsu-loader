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
        IReadOnlyList<string> Skins,
        string SkinsSubDir = "skins");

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
        static readonly string[] DefaultSkinDirs = { "skins", "Skins", "skin", "Pinturas", "pinturas", "textures/skins", "Texturas/Skins" };
        static readonly string[] LooseSkinExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".tga" };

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
                    string skinsSubDir = "skins";
                    var skins = new List<string>();

                    try
                    {
                        ClassicModIni ini = ClassicModIni.Load(path);
                        string? iniName = ini.Get("mod", "name")?.Trim();
                        if (!string.IsNullOrWhiteSpace(iniName)) display = iniName;
                        // Mods clássicos do Proton Bus usam [config] baseDir (fallback para [mod] baseDir por compatibilidade).
                        baseDir = ContentPaths.NormalizeFolderPath(ini.Get("config", "baseDir"))
                            ?? ContentPaths.NormalizeFolderPath(ini.Get("mod", "baseDir"));
                        if (baseDir != null)
                        {
                            string baseFull = Path.Combine(busesFolder, baseDir.Replace('/', Path.DirectorySeparatorChar));
                            preview = FindPreview(baseFull, ini.Get("mod", "preview"));
                            string? configuredSkins = ContentPaths.NormalizeFolderPath(ini.Get("folders", "skins"));
                            (string resolvedSkinsDir, IReadOnlyList<string> foundSkins) = ScanSkins(baseFull, configuredSkins);
                            skinsSubDir = resolvedSkinsDir;
                            skins.AddRange(foundSkins);
                        }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ContentRejectedException)
                    {
                    }

                    result.Add(new LocalBusInfo(file, display, busesFolder, baseDir, preview, skins, skinsSubDir));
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
                string baseFull = Path.Combine(bus.BusesFolder, bus.BaseDir.Replace('/', Path.DirectorySeparatorChar));
                string skinsDir = Path.Combine(baseFull, bus.SkinsSubDir.Replace('/', Path.DirectorySeparatorChar));
                string skinPath = Path.Combine(skinsDir, skinFile);
                if (!File.Exists(skinPath)) return null;
                if (VehicleSkin.IsSupportedImage(skinFile)) return skinPath;
                if (!skinFile.EndsWith(SkinSuffix, StringComparison.OrdinalIgnoreCase)) return null;

                ClassicModIni ini = ClassicModIni.Load(skinPath);
                string? imageRel = ini.Get("skin", "skin001") ?? ini.Get("skin", "skin002") ?? ini.Get("skin", "skin000");
                if (string.IsNullOrWhiteSpace(imageRel)) return null;
                string normalized = imageRel.Trim().Replace('\\', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);
                string candidate = Path.Combine(skinsDir, normalized);
                if (File.Exists(candidate)) return candidate;
                string fromBase = Path.Combine(baseFull, normalized);
                return File.Exists(fromBase) ? fromBase : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return null;
            }
        }

        static string? FindPreview(string baseFolder, string? configuredPreview)
        {
            if (!Directory.Exists(baseFolder)) return null;
            if (!string.IsNullOrWhiteSpace(configuredPreview))
            {
                string? normalized = ContentPaths.NormalizeFilePath(configuredPreview);
                if (normalized != null)
                {
                    string path = Path.Combine(baseFolder, normalized.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(path)) return path;
                }
            }
            foreach (string name in PreviewCandidates)
            {
                string path = Path.Combine(baseFolder, name);
                if (File.Exists(path)) return path;
            }
            return null;
        }

        static (string SubDir, IReadOnlyList<string> Skins) ScanSkins(string baseFolder, string? configuredSkins)
        {
            if (!Directory.Exists(baseFolder)) return ("skins", Array.Empty<string>());

            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(configuredSkins)) candidates.Add(configuredSkins);
            foreach (string def in DefaultSkinDirs)
            {
                if (!candidates.Contains(def, StringComparer.OrdinalIgnoreCase)) candidates.Add(def);
            }

            foreach (string relDir in candidates)
            {
                string fullDir = Path.Combine(baseFolder, relDir.Replace('/', Path.DirectorySeparatorChar));
                if (!Directory.Exists(fullDir)) continue;
                List<string> found = ReadSkinsInFolder(fullDir);
                if (found.Count > 0) return (relDir, found);
            }
            return (configuredSkins ?? "skins", Array.Empty<string>());
        }

        static List<string> ReadSkinsInFolder(string skinsDir)
        {
            var txtSkins = new List<string>();
            var looseImages = new List<string>();
            try
            {
                foreach (string path in Directory.EnumerateFiles(skinsDir, "*", SearchOption.TopDirectoryOnly))
                {
                    string file = Path.GetFileName(path);
                    if (!TextRules.IsValidIdentifier(file)) continue;
                    if (file.EndsWith(SkinSuffix, StringComparison.OrdinalIgnoreCase) && file.Length > SkinSuffix.Length)
                    {
                        if (HasAnySkinSlot(path, skinsDir)) txtSkins.Add(file);
                    }
                    else if (IsLooseSkinImage(file))
                    {
                        looseImages.Add(file);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }

            List<string> chosen = txtSkins.Count > 0 ? txtSkins : looseImages;
            chosen.Sort(StringComparer.OrdinalIgnoreCase);
            return chosen;
        }

        static bool HasAnySkinSlot(string descriptorPath, string skinsDir)
        {
            try
            {
                ClassicModIni skin = ClassicModIni.Load(descriptorPath);
                for (int slot = 1; slot <= 10; slot++)
                {
                    string? entry = skin.Get("skin", "skin" + slot.ToString("000", System.Globalization.CultureInfo.InvariantCulture));
                    if (string.IsNullOrWhiteSpace(entry)) continue;
                    string? normalized = ContentPaths.NormalizeFilePath(entry);
                    if (normalized == null) continue;
                    string candidate = Path.Combine(skinsDir, normalized.Replace('/', Path.DirectorySeparatorChar));
                    if (File.Exists(candidate)) return true;
                }
            }
            catch
            {
            }
            return false;
        }

        static bool IsLooseSkinImage(string file) =>
            LooseSkinExtensions.Contains(Path.GetExtension(file).ToLowerInvariant());
    }
}
