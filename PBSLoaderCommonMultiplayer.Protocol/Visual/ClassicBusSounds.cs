using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using PBSLoaderCommonMultiplayer.Protocol.Content;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>Caminhos locais resolvidos dos principais arquivos de áudio de um mod clássico de ônibus.</summary>
    public sealed record BusSoundFiles(string? EngineIdle, string? EngineRev, string? Horn, string? Door, string? Brake);

    /// <summary>
    /// Lê a configuração <c>sounds1</c> de um mod clássico de ônibus para encontrar os arquivos reais de motor externo,
    /// buzina, porta e freio já presentes no disco, permitindo que fantoches toquem o som autêntico do ônibus.
    /// </summary>
    public static class ClassicBusSounds
    {
        const int MaxSoundSections = 64;

        public static BusSoundFiles? FindLocal(string? busesRoot, string? iniFile)
        {
            if (string.IsNullOrWhiteSpace(busesRoot) || string.IsNullOrWhiteSpace(iniFile) || !Directory.Exists(busesRoot))
                return null;
            string? iniRel = ContentPaths.NormalizeFilePath(iniFile);
            if (iniRel == null) return null;
            try
            {
                string iniPath = ContentPaths.ResolveInside(busesRoot, iniRel);
                if (!File.Exists(iniPath)) return null;
                ClassicModIni ini = ClassicModIni.Load(iniPath);
                string? baseFolder = ContentPaths.NormalizeFolderPath(ini.Get("config", "baseDir"));
                string? sounds1 = ini.Get("config", "sounds1");
                if (baseFolder == null || sounds1 == null) return null;

                string? sounds1Rel = ContentPaths.NormalizeFilePath(baseFolder + "/" + sounds1);
                if (sounds1Rel == null) return null;
                string sounds1Path = ContentPaths.ResolveInside(busesRoot, sounds1Rel);
                if (!File.Exists(sounds1Path)) return null;

                ClassicModIni cfg = ClassicModIni.Load(sounds1Path);
                var searchRoots = new List<string> { baseFolder };
                string? customSounds = ContentPaths.NormalizeFolderPath(ini.Get("folders", "sounds"));
                if (customSounds != null) searchRoots.Add(baseFolder + "/" + customSounds);
                searchRoots.Add(baseFolder + "/sounds");

                string? Resolve(string? raw)
                {
                    if (string.IsNullOrWhiteSpace(raw)) return null;
                    string clean = raw.Trim();
                    foreach (string prefix in searchRoots)
                    {
                        string? rel = ContentPaths.NormalizeFilePath(prefix + "/" + clean);
                        if (rel == null) continue;
                        if (!ContentPaths.TryResolveInside(busesRoot, rel, out string? full)) continue;
                        if (File.Exists(full)) return full;
                    }
                    return null;
                }

                string? idleExternal = null;
                string? idleAny = null;
                string? revExternal = null;
                string? revAny = null;

                for (int n = 1; n <= MaxSoundSections; n++)
                {
                    string sec = "sound" + n.ToString(CultureInfo.InvariantCulture);
                    string? file = Resolve(cfg.Get(sec, "file"));
                    if (file == null) continue;

                    string when = cfg.Get(sec, "whenToPlay") ?? "";
                    bool external = when.Equals("externalCam", StringComparison.OrdinalIgnoreCase)
                        || when.Equals("allCams", StringComparison.OrdinalIgnoreCase)
                        || when.Length == 0;
                    bool isIdle = cfg.Get(sec, "is_idle") == "1";
                    bool isAuxiliary = cfg.Get(sec, "is_transmission") == "1"
                        || cfg.Get(sec, "is_retarder") == "1"
                        || cfg.Get(sec, "is_turbo") == "1";

                    if (isIdle)
                    {
                        if (external && idleExternal == null) idleExternal = file;
                        idleAny ??= file;
                    }
                    else if (!isAuxiliary)
                    {
                        if (external && revExternal == null) revExternal = file;
                        revAny ??= file;
                    }
                }

                string? engineIdle = idleExternal ?? idleAny ?? revExternal ?? revAny;
                string? engineRev = revExternal ?? revAny;
                if (string.Equals(engineRev, engineIdle, StringComparison.OrdinalIgnoreCase)) engineRev = null;

                string? horn = Resolve(cfg.Get("horn", "file"));
                string? door = Resolve(cfg.Get("rightDoor1Open", "file"))
                    ?? Resolve(cfg.Get("leftDoor1Open", "file"))
                    ?? Resolve(cfg.Get("rightDoor2Open", "file"));
                string? brake = Resolve(cfg.Get("parkingBrakeOn", "file"))
                    ?? Resolve(cfg.Get("parkingBrakeOff", "file"));

                if (engineIdle == null && horn == null && door == null && brake == null) return null;
                return new BusSoundFiles(engineIdle, engineRev, horn, door, brake);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ContentRejectedException)
            {
                return null;
            }
        }

        // O mesmo ônibus remoto tem o mesmo som de tráfego em todo cliente e em toda sessão; string.GetHashCode muda a cada
        // execução do .NET.
        public static int TrafficSoundIndex(string? vehicleId, int optionCount)
        {
            if (optionCount <= 0) return -1;
            uint hash = 2166136261;
            foreach (char c in (vehicleId ?? string.Empty).ToUpperInvariant())
                hash = (hash ^ c) * 16777619;
            return (int)(hash % (uint)optionCount);
        }
    }
}
