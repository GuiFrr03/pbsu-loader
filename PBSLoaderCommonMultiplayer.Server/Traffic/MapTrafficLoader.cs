using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Server.Visual;

namespace PBSLoaderCommonMultiplayer.Server.Traffic
{
    /// <summary>Ponto de uma faixa de tráfego com distância acumulada, multiplicador de velocidade e setas.</summary>
    internal readonly record struct LanePoint(Vector3 Position, float Distance, float SpeedMultiplier, TrafficFlags Blinkers);

    /// <summary>Faixa (trilho 1D) de tráfego AI extraída dos arquivos <c>aivehicles</c> + <c>.3ds</c> do mapa.</summary>
    internal sealed class TrafficLane
    {
        public TrafficLane(string name, IReadOnlyList<LanePoint> points, bool loop, bool allowsBuses)
        {
            Name = name;
            Points = points;
            Loop = loop;
            AllowsBuses = allowsBuses;
            TotalLength = points.Count > 0 ? points[points.Count - 1].Distance : 0f;
            if (points.Count > 0)
            {
                Vector3 min = points[0].Position, max = points[0].Position;
                for (int i = 1; i < points.Count; i++)
                {
                    min = Vector3.Min(min, points[i].Position);
                    max = Vector3.Max(max, points[i].Position);
                }
                BoundsMin = min;
                BoundsMax = max;
            }
        }

        public string Name { get; }
        public IReadOnlyList<LanePoint> Points { get; }
        public bool Loop { get; }
        public bool AllowsBuses { get; }
        public float TotalLength { get; }
        public Vector3 BoundsMin { get; }
        public Vector3 BoundsMax { get; }

        /// <summary>Amostra posição, guinada (graus), multiplicador de velocidade e setas na distância <paramref name="distance"/>.</summary>
        public (Vector3 Position, float YawDegrees, Vector3 Forward, float SpeedMultiplier, TrafficFlags Blinkers) Sample(float distance)
        {
            if (Points.Count < 2 || TotalLength <= 0.01f)
                return (Points.Count > 0 ? Points[0].Position : Vector3.Zero, 0f, Vector3.UnitZ, 1f, TrafficFlags.None);

            float d = Loop ? ((distance % TotalLength) + TotalLength) % TotalLength : Math.Clamp(distance, 0f, TotalLength);
            int lo = 0, hi = Points.Count - 1;
            while (lo + 1 < hi)
            {
                int mid = (lo + hi) >> 1;
                if (Points[mid].Distance <= d) lo = mid;
                else hi = mid;
            }

            LanePoint a = Points[lo];
            LanePoint b = Points[hi];
            float segLen = b.Distance - a.Distance;
            float t = segLen > 1e-4f ? Math.Clamp((d - a.Distance) / segLen, 0f, 1f) : 0f;
            Vector3 pos = Vector3.Lerp(a.Position, b.Position, t);
            Vector3 dir = b.Position - a.Position;
            Vector3 flat = new(dir.X, 0f, dir.Z);
            float flatLen = flat.Length();
            Vector3 fwd = flatLen > 1e-4f ? flat / flatLen : Vector3.UnitZ;
            float yaw = MathF.Atan2(fwd.X, fwd.Z) * (180f / MathF.PI);
            if (yaw < 0f) yaw += 360f;

            // Reduz velocidade suavemente em curvas acentuadas olhando o segmento seguinte.
            float speedMult = a.SpeedMultiplier;
            if (hi + 1 < Points.Count)
            {
                Vector3 nextDir = Points[hi + 1].Position - b.Position;
                Vector3 nextFlat = new(nextDir.X, 0f, nextDir.Z);
                float nextLen = nextFlat.Length();
                if (nextLen > 1e-4f)
                {
                    float dot = Math.Clamp(Vector3.Dot(fwd, nextFlat / nextLen), -1f, 1f);
                    if (dot < 0.92f) speedMult *= Math.Clamp(0.45f + dot * 0.55f, 0.35f, 1f);
                }
            }
            return (pos, yaw, fwd, speedMult, a.Blinkers);
        }
    }

    /// <summary>Gatilho 3D de parada de semáforo vinculado a um relógio determinístico (<see cref="TrafficLightClock"/>).</summary>
    internal sealed class TrafficStopSignal
    {
        public TrafficStopSignal(Vector3 position, uint seed, float tickInterval, bool[] stopByTick)
        {
            Position = position;
            Seed = seed;
            TickInterval = tickInterval;
            StopByTick = stopByTick;
        }

        public Vector3 Position { get; }
        public uint Seed { get; }
        public float TickInterval { get; }
        public bool[] StopByTick { get; }

        public bool IsStoppedAt(double serverTimeSeconds)
        {
            if (StopByTick.Length == 0 || TickInterval <= 0f) return false;
            (int phase, _) = TrafficLightClock.EvaluateUniform(serverTimeSeconds, Seed, StopByTick.Length, TickInterval);
            return phase >= 0 && phase < StopByTick.Length && StopByTick[phase];
        }
    }

    /// <summary>Grafo de tráfego carregado do mapa: faixas 1D e gatilhos de semáforo.</summary>
    internal sealed record MapTrafficGraph(IReadOnlyList<TrafficLane> Lanes, IReadOnlyList<TrafficStopSignal> Signals)
    {
        public static readonly MapTrafficGraph Empty = new(Array.Empty<TrafficLane>(), Array.Empty<TrafficStopSignal>());
    }

    /// <summary>
    /// Extrai faixas de tráfego (<c>aivehicles/*.txt</c> + centróides dos <c>.3ds</c>) e gatilhos de semáforo
    /// (<c>trafficlights/*.txt</c>) de um mapa clássico do Proton Bus para simulação autoritativa no servidor.
    /// </summary>
    internal static class MapTrafficLoader
    {
        const float MaxSegmentGapMetres = 260f;
        const float MinSegmentGapMetres = 0.25f;

        public static MapTrafficGraph Load(string? mapsFolder, string? mapName)
        {
            if (string.IsNullOrWhiteSpace(mapsFolder) || string.IsNullOrWhiteSpace(mapName) || !Directory.Exists(mapsFolder))
                return MapTrafficGraph.Empty;

            string mapFile = Path.Combine(mapsFolder, mapName + ".map.txt");
            if (!File.Exists(mapFile)) return MapTrafficGraph.Empty;

            try
            {
                ClassicModIni mapIni = ClassicModIni.Load(mapFile);
                string? baseDir = ContentPaths.NormalizeFolderPath(mapIni.Get("map", "baseDir"));
                if (baseDir == null) return MapTrafficGraph.Empty;
                string mapRoot = Path.Combine(mapsFolder, baseDir.Replace('/', Path.DirectorySeparatorChar));
                string tilesRoot = Path.Combine(mapRoot, "tiles");
                if (!Directory.Exists(tilesRoot)) return MapTrafficGraph.Empty;

                var lanes = new List<TrafficLane>();
                var signals = new List<TrafficStopSignal>();

                foreach (string tileDir in Directory.EnumerateDirectories(tilesRoot, "*", SearchOption.TopDirectoryOnly)
                    .OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    LoadTile(tileDir, lanes, signals);
                }

                return new MapTrafficGraph(lanes, signals);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ContentRejectedException)
            {
                return MapTrafficGraph.Empty;
            }
        }

        static void LoadTile(string tileDir, List<TrafficLane> lanes, List<TrafficStopSignal> signals)
        {
            string aiDir = Path.Combine(tileDir, "aivehicles");
            string tlDir = Path.Combine(tileDir, "trafficlights");
            string[] aiFiles = Directory.Exists(aiDir)
                ? Directory.GetFiles(aiDir, "*.txt", SearchOption.TopDirectoryOnly).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray()
                : Array.Empty<string>();
            string[] tlFiles = Directory.Exists(tlDir)
                ? Directory.GetFiles(tlDir, "*.txt", SearchOption.TopDirectoryOnly).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToArray()
                : Array.Empty<string>();
            if (aiFiles.Length == 0 && tlFiles.Length == 0) return;

            var laneSpecs = new List<(string Name, ClassicModIni Ini, string Prefix, bool Reverse, bool Loop, bool AllowsBuses, float BaseSpeedMult)>();
            var wantedPrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string file in aiFiles)
            {
                try
                {
                    ClassicModIni ini = ClassicModIni.Load(file);
                    if (ini.Get("automatic_setup", "enabled") == "0") continue;
                    bool readFrom3d = ini.Get("from_3d", "readFrom3D") == "1";
                    string? prefix = ini.Get("from_3d", "prefix")?.Trim();
                    bool reverse = ini.Get("automatic_setup", "reverse") == "1";
                    bool loop = ini.Get("automatic_setup", "loop") == "1";
                    bool allowsBuses = ini.Get("defaults", "isBusSpawner") == "1" || ini.Get("000", "isBusSpawner") == "1";
                    float speedMult = ParseFloat(ini.Get("defaults", "speedMultiplier"), 1f);
                    if (speedMult <= 0.1f || speedMult > 2.5f) speedMult = 1f;

                    if (readFrom3d && !string.IsNullOrEmpty(prefix))
                    {
                        laneSpecs.Add((Path.GetFileNameWithoutExtension(file), ini, prefix, reverse, loop, allowsBuses, speedMult));
                        wantedPrefixes.Add(prefix);
                    }
                    else
                    {
                        TrafficLane? explicitLane = BuildExplicitLane(Path.GetFileNameWithoutExtension(file), ini, reverse, loop, allowsBuses, speedMult);
                        if (explicitLane != null) lanes.Add(explicitLane);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                }
            }

            var tlSpecs = new List<(string Prefix, uint Seed, float TickInterval, Dictionary<int, bool[]> PathStops)>();
            foreach (string file in tlFiles)
            {
                try
                {
                    var spec = ParseTrafficLight(ClassicModIni.Load(file));
                    if (spec != null)
                    {
                        tlSpecs.Add(spec.Value);
                        wantedPrefixes.Add("_" + spec.Value.Prefix + "_path");
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                }
            }

            if (laneSpecs.Count == 0 && tlSpecs.Count == 0) return;

            // Lê todos os centróides dos .3ds da pasta do tile numa única passada rápida.
            var allObjects = new List<(string Name, Vector3 Center)>();
            foreach (string meshFile in Directory.GetFiles(tileDir, "*.3ds", SearchOption.TopDirectoryOnly)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    allObjects.AddRange(ThreeDsReader.ReadObjectCentroids(meshFile));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ContentRejectedException)
                {
                }
            }

            foreach (var spec in laneSpecs)
            {
                var matched = new List<(int Index, Vector3 Center)>();
                foreach ((string objName, Vector3 center) in allObjects)
                {
                    if (TryMatchIndexedPrefix(objName, spec.Prefix, out int idx))
                        matched.Add((idx, center));
                }
                if (matched.Count < 2) continue;
                matched.Sort((a, b) => a.Index.CompareTo(b.Index));
                if (spec.Reverse) matched.Reverse();
                TrafficLane? lane = BuildLaneFromPoints(spec.Name, spec.Ini, matched, spec.Loop, spec.AllowsBuses, spec.BaseSpeedMult);
                if (lane != null) lanes.Add(lane);
            }

            foreach (var tl in tlSpecs)
            {
                string marker = "_" + tl.Prefix + "_path";
                foreach ((string objName, Vector3 center) in allObjects)
                {
                    if (!objName.Contains("_trigger", StringComparison.OrdinalIgnoreCase)) continue;
                    int at = objName.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                    if (at < 0) continue;
                    int digitStart = at + marker.Length;
                    int digitEnd = digitStart;
                    while (digitEnd < objName.Length && char.IsDigit(objName[digitEnd])) digitEnd++;
                    if (digitEnd == digitStart) continue;
                    if (!int.TryParse(objName.Substring(digitStart, digitEnd - digitStart), NumberStyles.None, CultureInfo.InvariantCulture, out int pathIdx))
                        continue;
                    if (tl.PathStops.TryGetValue(pathIdx, out bool[]? stopByTick))
                        signals.Add(new TrafficStopSignal(center, tl.Seed, tl.TickInterval, stopByTick));
                }
            }
        }

        internal static bool TryMatchIndexedPrefix(string objectName, string prefix, out int index)
        {
            index = 0;
            if (!objectName.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
            if (objectName.Length == prefix.Length)
            {
                index = 0;
                return true;
            }
            string rest = objectName.Substring(prefix.Length);
            if (rest[0] is '.' or '_' or '-') rest = rest.Substring(1);
            if (rest.Length == 0 || !char.IsDigit(rest[0])) return false;
            int end = 0;
            while (end < rest.Length && char.IsDigit(rest[end])) end++;
            if (end < rest.Length && rest[end] != '_' && rest[end] != '.') return false;
            return int.TryParse(rest.Substring(0, end), NumberStyles.None, CultureInfo.InvariantCulture, out index);
        }

        static TrafficLane? BuildExplicitLane(string name, ClassicModIni ini, bool reverse, bool loop, bool allowsBuses, float baseSpeedMult)
        {
            var pts = new List<(int Index, Vector3 Center)>();
            for (int i = 0; i < 999; i++)
            {
                string sec = i.ToString("000", CultureInfo.InvariantCulture);
                string? xs = ini.Get(sec, "posX");
                string? ys = ini.Get(sec, "posY");
                string? zs = ini.Get(sec, "posZ");
                if (xs == null || ys == null || zs == null)
                {
                    if (pts.Count > 0) break;
                    continue;
                }
                pts.Add((i, new Vector3(ParseFloat(xs, 0f), ParseFloat(ys, 0f), ParseFloat(zs, 0f))));
            }
            if (pts.Count < 2) return null;
            if (reverse) pts.Reverse();
            return BuildLaneFromPoints(name, ini, pts, loop, allowsBuses, baseSpeedMult);
        }

        static TrafficLane? BuildLaneFromPoints(string name, ClassicModIni ini, List<(int Index, Vector3 Center)> raw, bool loop, bool allowsBuses, float baseSpeedMult)
        {
            var points = new List<LanePoint>(raw.Count);
            float dist = 0f;
            for (int i = 0; i < raw.Count; i++)
            {
                (int idx, Vector3 pos) = raw[i];
                if (points.Count > 0)
                {
                    float gap = Vector3.Distance(points[points.Count - 1].Position, pos);
                    if (gap < MinSegmentGapMetres) continue;
                    // Ignora saltos desconexos que quebrariam a continuidade da faixa.
                    if (gap > MaxSegmentGapMetres) break;
                    dist += gap;
                }

                string sec = idx.ToString("000", CultureInfo.InvariantCulture);
                float mult = ParseFloat(ini.Get(sec, "speedMultiplier"), baseSpeedMult);
                if (mult <= 0.1f || mult > 2.5f) mult = baseSpeedMult;
                TrafficFlags blinkers = TrafficFlags.None;
                if (ini.Get(sec, "leftBlinker") == "1") blinkers |= TrafficFlags.LeftBlinker;
                if (ini.Get(sec, "rightBlinker") == "1") blinkers |= TrafficFlags.RightBlinker;
                points.Add(new LanePoint(pos, dist, mult, blinkers));
            }
            if (points.Count < 2 || points[points.Count - 1].Distance < 25f) return null;
            if (loop && Vector3.Distance(points[points.Count - 1].Position, points[0].Position) <= MaxSegmentGapMetres)
            {
                float closeGap = Vector3.Distance(points[points.Count - 1].Position, points[0].Position);
                if (closeGap >= MinSegmentGapMetres)
                    points.Add(new LanePoint(points[0].Position, dist + closeGap, points[0].SpeedMultiplier, points[0].Blinkers));
            }
            return new TrafficLane(name, points, loop, allowsBuses);
        }

        static (string Prefix, uint Seed, float TickInterval, Dictionary<int, bool[]> PathStops)? ParseTrafficLight(ClassicModIni ini)
        {
            string? prefix = ini.Get("trafficlight", "prefix")?.Trim();
            if (string.IsNullOrEmpty(prefix)) return null;
            int paths = Math.Clamp((int)ParseFloat(ini.Get("trafficlight", "howManyPaths"), 2f), 1, 8);
            int ticks = Math.Clamp((int)ParseFloat(ini.Get("trafficlight", "howManyTicks"), 0f), 1, 64);
            float interval = ParseFloat(ini.Get("trafficlight", "tickInterval"), 1f);
            if (interval <= 0.05f) interval = 1f;

            var expandedByPath = new Dictionary<int, List<bool>>();
            for (int p = 1; p <= paths; p++) expandedByPath[p] = new List<bool>();

            for (int t = 1; t <= ticks; t++)
            {
                string sec = "tick" + t.ToString(CultureInfo.InvariantCulture);
                int repeat = Math.Clamp((int)ParseFloat(ini.Get(sec, "repeat"), 1f), 1, 200);
                for (int p = 1; p <= paths; p++)
                {
                    string ps = p.ToString(CultureInfo.InvariantCulture);
                    bool stop = ini.Get(sec, $"path{ps}_trigger") == "1"
                        || ini.Get(sec, $"path{ps}_red") == "1"
                        || ini.Get(sec, $"path{ps}_yellow") == "1";
                    for (int r = 0; r < repeat; r++) expandedByPath[p].Add(stop);
                }
            }

            if (expandedByPath[1].Count == 0) return null;
            var result = expandedByPath.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray());
            return (prefix, TrafficLightClock.SeedOfPrefix(prefix), interval, result);
        }

        static float ParseFloat(string? raw, float fallback) =>
            raw != null && float.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) && float.IsFinite(v)
                ? v
                : fallback;
    }
}
