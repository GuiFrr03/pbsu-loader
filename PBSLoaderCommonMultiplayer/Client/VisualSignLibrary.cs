using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    internal enum SignState { Idle, Loading, Ready, Unavailable }

    /// <summary>Texturas de itinerário (letreiro digital 1..3, capelinha/lona e placa) carregadas da pasta <c>dest/</c> do mapa.</summary>
    internal sealed class SignEntry
    {
        internal SignEntry(string sign)
        {
            Sign = sign;
            State = string.IsNullOrWhiteSpace(sign) ? SignState.Unavailable : SignState.Idle;
        }

        internal string Sign { get; }
        internal SignState State { get; set; }
        internal int ActiveUsers { get; set; }
        internal Material[]? FrontFrames { get; set; }
        internal Material? BackMaterial { get; set; }
        internal Material? PlateMaterial { get; set; }
        internal List<UnityEngine.Object> Owned { get; } = new();
        internal Task<Dictionary<string, PreparedImage>?>? ReadTask { get; set; }
        // Imagens recebidas de outro jogador na sala P2P; ficam para remontar o letreiro depois de liberado.
        internal Dictionary<string, byte[]>? ReceivedFiles { get; set; }
        internal int BuildGeneration { get; set; }
    }

    /// <summary>
    /// Lê da pasta <c>dest/&lt;linha&gt;/</c> do mapa instalado (0 bytes na rede) os PNGs do itinerário anunciado por cada
    /// jogador remoto e monta materiais emissivos compartilhados (<c>Unlit/Texture</c>) via <see cref="FrameBudgetQueue"/>.
    /// </summary>
    internal sealed class VisualSignLibrary : IDisposable
    {
        const long MaxSignImageBytes = 8L << 20;
        const int MaxTextureSide = 2048;

        static readonly IReadOnlyList<string> FrontCandidates = SignPackage.FrontFiles;
        static readonly IReadOnlyList<string> BackCandidates = SignPackage.BackFiles;
        static readonly IReadOnlyList<string> PlateCandidates = SignPackage.PlateFiles;

        readonly ContentSession? _content;
        readonly FrameBudgetQueue _work;
        readonly CancellationTokenSource _closed = new();
        readonly Dictionary<string, SignEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
        string? _destRoot;
        bool _disposed;

        internal VisualSignLibrary(ContentSession? content, FrameBudgetQueue work)
        {
            _content = content;
            _work = work;
        }

        internal SignEntry For(string? sign)
        {
            string normalized = (sign ?? "").Trim();
            if (!_entries.TryGetValue(normalized, out SignEntry? entry))
                _entries[normalized] = entry = new SignEntry(normalized);
            return entry;
        }

        internal void Request(SignEntry? entry)
        {
            if (entry == null || entry.State != SignState.Idle) return;
            CancellationToken token = _closed.Token;
            if (entry.ReceivedFiles != null)
            {
                entry.State = SignState.Loading;
                Dictionary<string, byte[]> received = entry.ReceivedFiles;
                entry.ReadTask = Task.Run(() => Prepare(received, token), token);
                return;
            }
            string? destRoot = ResolveDestRoot();
            if (destRoot == null)
            {
                entry.State = SignState.Unavailable;
                return;
            }
            entry.State = SignState.Loading;
            string sign = entry.Sign;
            entry.ReadTask = Task.Run(() => Prepare(ReadSignFiles(destRoot, sign, token), token), token);
        }

        static Dictionary<string, PreparedImage>? Prepare(Dictionary<string, byte[]>? files, CancellationToken token)
        {
            if (files == null) return null;
            var prepared = new Dictionary<string, PreparedImage>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, byte[]> file in files)
            {
                token.ThrowIfCancellationRequested();
                if (PreparedImage.Prepare(file.Value, MaxTextureSide) is { } image) prepared[file.Key] = image;
            }
            return prepared.Count > 0 ? prepared : null;
        }

        internal bool HasLocalSign(string sign)
        {
            string? destRoot = ResolveDestRoot();
            if (destRoot == null || !TextRules.IsSafeFileName(sign)) return false;
            try
            {
                return FindSignFolder(destRoot, sign) != null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return false;
            }
        }

        internal Task<Dictionary<string, byte[]>?> ReadLocalSign(string sign)
        {
            string? destRoot = ResolveDestRoot();
            if (destRoot == null) return Task.FromResult<Dictionary<string, byte[]>?>(null);
            CancellationToken token = _closed.Token;
            return Task.Run(() => ReadSignFiles(destRoot, sign, token), token);
        }

        /// <summary>Monta o letreiro com imagens recebidas de outro jogador, a não ser que a pasta do mapa já o tenha.</summary>
        internal void Provide(string sign, Dictionary<string, byte[]> files)
        {
            if (_disposed) return;
            SignEntry entry = For(sign);
            if (entry.State == SignState.Ready && entry.ReceivedFiles == null) return;
            ReleaseEntry(entry);
            entry.ReceivedFiles = files;
            entry.State = SignState.Idle;
            Request(entry);
        }

        internal void Tick()
        {
            foreach (SignEntry entry in _entries.Values)
            {
                if (entry.State == SignState.Loading && entry.ReadTask is { IsCompleted: true }) Finish(entry);
            }
        }

        void Finish(SignEntry entry)
        {
            Task<Dictionary<string, PreparedImage>?> task = entry.ReadTask!;
            entry.ReadTask = null;
            if (task.Status != TaskStatus.RanToCompletion || task.Result is not { Count: > 0 } files)
            {
                entry.State = SignState.Unavailable;
                return;
            }
            EnqueueBuild(entry, files);
        }

        void EnqueueBuild(SignEntry entry, Dictionary<string, PreparedImage> files)
        {
            List<KeyValuePair<string, PreparedImage>> pending = files.ToList();
            var built = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
            int next = 0;
            int generation = entry.BuildGeneration;
            _work.Add(() =>
            {
                if (_disposed || entry.BuildGeneration != generation) return false;
                if (next < pending.Count)
                {
                    KeyValuePair<string, PreparedImage> item = pending[next++];
                    Material? mat = BuildSignMaterial(entry, item.Value);
                    if (mat != null) built[item.Key] = mat;
                    if (next < pending.Count) return true;
                }
                var frames = new List<Material>();
                foreach (string name in FrontCandidates)
                {
                    if (built.TryGetValue(name, out Material? m))
                    {
                        frames.Add(m);
                        if (frames.Count == 3) break;
                    }
                }
                entry.FrontFrames = frames.Count > 0 ? frames.ToArray() : null;
                entry.BackMaterial = FirstOf(built, BackCandidates) ?? entry.FrontFrames?.FirstOrDefault();
                entry.PlateMaterial = FirstOf(built, PlateCandidates) ?? entry.FrontFrames?.FirstOrDefault();
                entry.State = entry.FrontFrames != null || entry.BackMaterial != null ? SignState.Ready : SignState.Unavailable;
                if (entry.State == SignState.Ready)
                    MelonLogger.Msg($"[Multiplayer] letreiro \"{entry.Sign}\" pronto ({frames.Count} quadro(s))");
                return false;
            }, "letreiro");
        }

        Material? BuildSignMaterial(SignEntry entry, PreparedImage image)
        {
            Texture2D? texture = image.CreateTexture();
            if (texture == null) return null;
            texture.filterMode = FilterMode.Bilinear;
            entry.Owned.Add(texture);

            Shader shader = PuppetAssets.FindLitShader();
            var material = new Material(shader) { hideFlags = HideFlags.DontUnloadUnusedAsset };
            if (material.HasProperty("_Color")) material.color = Color.white;
            if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", texture);
            if (material.HasProperty("_EmissionMap"))
            {
                material.EnableKeyword("_EMISSION");
                material.SetTexture("_EmissionMap", texture);
                if (material.HasProperty("_EmissionColor")) material.SetColor("_EmissionColor", Color.white);
            }
            entry.Owned.Add(material);
            return material;
        }

        string? ResolveDestRoot()
        {
            if (_destRoot != null && Directory.Exists(_destRoot)) return _destRoot;
            try
            {
                string? gameBase = Il2Cpp.GerenciaModMapa1.pastaBaseDosLetreiros;
                if (!string.IsNullOrWhiteSpace(gameBase) && Directory.Exists(gameBase))
                {
                    _destRoot = gameBase;
                    return _destRoot;
                }
            }
            catch
            {
                // Campo do mapa mod pode estar vazio em mapas nativos.
            }

            if (_content?.Catalog?.Map is { } map)
            {
                try
                {
                    string mapRoot = _content.ItemRoot(ContentKind.Map, map.Name);
                    string mapFile = Path.Combine(mapRoot, map.MapFile);
                    if (File.Exists(mapFile))
                    {
                        string? baseDir = ContentPaths.NormalizeFolderPath(ClassicModIni.Load(mapFile).Get("map", "baseDir"));
                        if (baseDir != null)
                        {
                            string candidate = Path.Combine(mapRoot, baseDir.Replace('/', Path.DirectorySeparatorChar), "dest");
                            if (Directory.Exists(candidate))
                            {
                                _destRoot = candidate;
                                return _destRoot;
                            }
                        }
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
                {
                }
            }
            return null;
        }

        static Dictionary<string, byte[]>? ReadSignFiles(string destRoot, string sign, CancellationToken token)
        {
            if (!TextRules.IsSafeFileName(sign)) return null;
            try
            {
                string? dir = FindSignFolder(destRoot, sign);
                if (dir == null) return null;

                var needed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string f in FrontCandidates) needed.Add(f);
                foreach (string f in BackCandidates) needed.Add(f);
                foreach (string f in PlateCandidates) needed.Add(f);

                var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                foreach (string name in needed)
                {
                    token.ThrowIfCancellationRequested();
                    string path = ContentPaths.ResolveInside(dir, name);
                    if (!File.Exists(path) || new FileInfo(path).Length > MaxSignImageBytes) continue;
                    byte[] bytes = File.ReadAllBytes(path);
                    if (VehiclePreview.HasAcceptableSize(bytes)) files[name] = bytes;
                }
                return files.Count > 0 ? files : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or ContentRejectedException)
            {
                return null;
            }
        }

        static string? FindSignFolder(string destRoot, string sign)
        {
            string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destRoot));
            string exact = Path.GetFullPath(Path.Combine(fullRoot, sign));
            if (exact.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && Directory.Exists(exact))
                return exact;
            foreach (string candidate in Directory.EnumerateDirectories(fullRoot))
            {
                string folderName = Path.GetFileName(candidate);
                if (string.Equals(folderName, sign, StringComparison.OrdinalIgnoreCase)) return candidate;
            }
            return null;
        }

        static Material? FirstOf(Dictionary<string, Material> built, IReadOnlyList<string> candidates)
        {
            foreach (string name in candidates)
                if (built.TryGetValue(name, out Material? m)) return m;
            return null;
        }

        /// <summary>Libera texturas e materiais de letreiros sem nenhum fantoche ativo.</summary>
        internal void PruneUnused()
        {
            foreach (SignEntry entry in _entries.Values)
            {
                if (entry.ActiveUsers > 0 || entry.Owned.Count == 0) continue;
                ReleaseEntry(entry);
            }
        }

        static void ReleaseEntry(SignEntry entry)
        {
            foreach (UnityEngine.Object obj in entry.Owned)
                if (obj != null && !obj.WasCollected) UnityEngine.Object.Destroy(obj);
            entry.Owned.Clear();
            entry.FrontFrames = null;
            entry.BackMaterial = null;
            entry.PlateMaterial = null;
            entry.ReadTask = null;
            entry.BuildGeneration++;
            if (entry.State is SignState.Ready or SignState.Loading) entry.State = SignState.Idle;
        }

        public void Dispose()
        {
            _disposed = true;
            _closed.Cancel();
            foreach (SignEntry entry in _entries.Values) ReleaseEntry(entry);
            _entries.Clear();
        }
    }
}
