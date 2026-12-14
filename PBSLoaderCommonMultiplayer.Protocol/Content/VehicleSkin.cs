using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using PBSLoaderCommonMultiplayer.Protocol.Visual;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>
    /// Resolve os arquivos de imagem (<c>skin001</c>..<c>skin010</c>) de uma pintura escolhida por um jogador: primeiro tenta
    /// a pasta local do ônibus (sem rede); se o jogador local não instalou aquele ônibus, baixa sob demanda do manifesto só o
    /// <c>.txt</c> e as imagens da pintura, validando hash, tamanho e dimensões.
    /// </summary>
    public static class VehicleSkin
    {
        public const long MaxDescriptorBytes = 64L << 10;
        public const long MaxImageBytes = 32L << 20;

        /// <summary>
        /// Maior largura ou altura aceita para pinturas de ônibus (articulados e mods modernos usam atlas 8K como 8192×4500;
        /// o teto bloqueia bombas de dimensão mantendo compatibilidade com o limite de textura das GPUs atuais).
        /// </summary>
        public const int MaxSide = 16384;

        static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg" };
        static readonly string[] DefaultSkinFolders = { "skins", "Skins", "skin", "Skin", "Pinturas", "pinturas", "textures/skins", "Texturas/Skins" };
        static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Se a extensão é PNG ou JPG (formatos decodificados pelo Unity sem perda de compatibilidade).</summary>
        public static bool IsSupportedImage(string path) =>
            ImageExtensions.Contains(Path.GetExtension(path).ToLowerInvariant());

        /// <summary>Se a imagem é PNG ou JPG com dimensões lidas do cabeçalho entre 1 e <see cref="MaxSide"/>.</summary>
        public static bool HasAcceptableSize(ReadOnlySpan<byte> image) =>
            VehiclePreview.TryReadSize(image, out int width, out int height)
            && width is > 0 and <= MaxSide
            && height is > 0 and <= MaxSide;

        /// <summary>
        /// Procura os arquivos de imagem da pintura na pasta local de um ônibus instalado (ou na pasta de mods do jogador).
        /// Devolve mapa <c>skinNNN -&gt; caminho completo</c>, ou null se a pintura não existe ali.
        /// </summary>
        public static Dictionary<string, string>? FindLocal(string busesRoot, CatalogVehicle vehicle, string skinFile)
        {
            if (string.IsNullOrEmpty(busesRoot) || !TextRules.IsSafeFileName(skinFile)) return null;
            try
            {
                (string skinsRelDir, string target)? located = LocateLocalSkin(busesRoot, vehicle, skinFile);
                if (located == null) return null;
                (string skinsRelDir, string target) = located.Value;

                if (IsSupportedImage(skinFile))
                {
                    return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["skin001"] = target };
                }

                if (!skinFile.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) return null;
                if (new FileInfo(target).Length > MaxDescriptorBytes) return null;
                string text = ClassicBusParts.DecodeText(File.ReadAllBytes(target));
                Dictionary<string, string> slots = ClassicBusParts.ParseSkinDefinition(text);
                var resolved = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (KeyValuePair<string, string> pair in slots)
                {
                    if (!IsSupportedImage(pair.Value)) continue;
                    string? relImg = ContentPaths.NormalizeFilePath(skinsRelDir + "/" + pair.Value);
                    if (relImg == null) continue;
                    string imagePath = ContentPaths.ResolveInside(busesRoot, relImg);
                    if (File.Exists(imagePath) && new FileInfo(imagePath).Length <= MaxImageBytes)
                        resolved[pair.Key] = imagePath;
                }
                return resolved.Count > 0 ? resolved : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or ContentRejectedException)
            {
                return null;
            }
        }

        /// <summary>
        /// Encontra no manifesto do ônibus a entrada da pintura (<c>.txt</c> ou imagem solta) e o prefixo da pasta de pinturas.
        /// </summary>
        public static (ManifestFile Entry, string SkinsPrefix)? FindInManifest(ContentManifest manifest, CatalogVehicle vehicle, string skinFile)
        {
            if (!TextRules.IsSafeFileName(skinFile)) return null;
            string folderPrefix = vehicle.Folder + "/";
            string suffix = "/" + skinFile;
            ManifestFile? best = null;
            int bestScore = -1;
            foreach (ManifestFile file in manifest.Files)
            {
                if (!file.Path.StartsWith(folderPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!file.Path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
                int slash = file.Path.LastIndexOf('/');
                string prefix = file.Path.Substring(0, slash + 1);
                string relDir = prefix.Substring(folderPrefix.Length).TrimEnd('/');
                int score = ScoreSkinsDir(relDir);
                if (score > bestScore)
                {
                    bestScore = score;
                    best = file;
                }
            }
            if (best == null) return null;
            int cut = best.Path.LastIndexOf('/');
            return (best, best.Path.Substring(0, cut + 1));
        }

        /// <summary>
        /// Baixa sob demanda (com cache em <paramref name="cacheFolder"/> indexado pelo SHA-256) só o descritor e as imagens
        /// da pintura <paramref name="skinFile"/>, devolvendo <c>skinNNN -&gt; caminho no cache</c>. Devolve null quando a
        /// pintura não existe no manifesto ou não tem imagens suportadas.
        /// </summary>
        public static async Task<Dictionary<string, string>?> GetAsync(ContentClient client, CatalogVehicle vehicle, string skinFile,
            string cacheFolder, string stagingFolder, CancellationToken token)
        {
            if (!TextRules.IsSafeFileName(skinFile)) return null;
            ContentManifest manifest = await client.GetManifestAsync(vehicle.ManifestSha256, token).ConfigureAwait(false);
            (ManifestFile Entry, string SkinsPrefix)? found = FindInManifest(manifest, vehicle, skinFile);
            if (found == null) return null;

            (ManifestFile entry, string skinsPrefix) = found.Value;
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (IsSupportedImage(skinFile))
            {
                string? path = await EnsureImageAsync(client, entry, cacheFolder, stagingFolder, token).ConfigureAwait(false);
                if (path != null) result["skin001"] = path;
                return result.Count > 0 ? result : null;
            }

            if (!skinFile.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) return null;
            if (entry.Size > MaxDescriptorBytes) throw new ContentRejectedException("skin descriptor too large");

            byte[] descriptorBytes = await DownloadVerifiedAsync(client, entry, stagingFolder, token).ConfigureAwait(false);
            Dictionary<string, string> slots = ClassicBusParts.ParseSkinDefinition(ClassicBusParts.DecodeText(descriptorBytes));
            if (slots.Count == 0) return null;

            var byPath = new Dictionary<string, ManifestFile>(StringComparer.OrdinalIgnoreCase);
            foreach (ManifestFile file in manifest.Files) byPath[file.Path] = file;

            ContentRejectedException? firstRejection = null;
            foreach (KeyValuePair<string, string> pair in slots)
            {
                if (!IsSupportedImage(pair.Value)) continue;
                string? relative = ContentPaths.NormalizeFilePath(skinsPrefix + pair.Value);
                if (relative == null || !byPath.TryGetValue(relative, out ManifestFile? imageFile)) continue;
                try
                {
                    string? cached = await EnsureImageAsync(client, imageFile, cacheFolder, stagingFolder, token).ConfigureAwait(false);
                    if (cached != null) result[pair.Key] = cached;
                }
                catch (ContentRejectedException e)
                {
                    // Um slot secundário inválido não deve impedir a aplicação dos demais slots da pintura.
                    firstRejection ??= e;
                }
            }
            if (result.Count == 0 && firstRejection != null) throw firstRejection;
            return result.Count > 0 ? result : null;
        }

        static async Task<string?> EnsureImageAsync(ContentClient client, ManifestFile file, string cacheFolder, string stagingFolder,
            CancellationToken token)
        {
            string extension = Path.GetExtension(file.Path).ToLowerInvariant();
            if (!ImageExtensions.Contains(extension)) return null;
            if (file.Size > MaxImageBytes) throw new ContentRejectedException("skin image too large");

            Directory.CreateDirectory(cacheFolder);
            string cached = Path.Combine(cacheFolder, file.Sha256 + extension);
            SemaphoreSlim gate = Gates.GetOrAdd(cached, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (File.Exists(cached) && ContentHash.OfFile(cached) == file.Sha256) return cached;
                byte[] bytes = await DownloadVerifiedAsync(client, file, stagingFolder, token).ConfigureAwait(false);
                if (!HasAcceptableSize(bytes)) throw new ContentRejectedException("skin image dimensions not accepted");
                string temporary = cached + ContentPaths.TemporarySuffix;
                File.WriteAllBytes(temporary, bytes);
                try
                {
                    File.Move(temporary, cached, overwrite: true);
                }
                catch
                {
                    File.Delete(temporary);
                    throw;
                }
                return cached;
            }
            finally
            {
                gate.Release();
            }
        }

        static async Task<byte[]> DownloadVerifiedAsync(ContentClient client, ManifestFile file, string stagingFolder, CancellationToken token)
        {
            var staging = new ChunkStaging(Path.Combine(stagingFolder, Guid.NewGuid().ToString("N")));
            try
            {
                await client.DownloadChunksAsync(file.Chunks, staging, null, token).ConfigureAwait(false);
                using var stream = new MemoryStream((int)Math.Min(file.Size, int.MaxValue));
                foreach (ManifestChunk chunk in file.Chunks)
                {
                    byte[] data = staging.Read(chunk);
                    stream.Write(data, 0, data.Length);
                }
                byte[] bytes = stream.ToArray();
                if (bytes.LongLength != file.Size || ContentHash.Of(bytes) != file.Sha256)
                    throw new ContentIntegrityException("skin file does not match the manifest");
                return bytes;
            }
            finally
            {
                staging.Clear();
            }
        }

        static (string SkinsRelDir, string TargetPath)? LocateLocalSkin(string busesRoot, CatalogVehicle vehicle, string skinFile)
        {
            // Primeiro respeita [folders] skins= do .ini (alguns mods usam Pinturas ou textures/skins).
            string? iniRel = ContentPaths.NormalizeFilePath(vehicle.Id);
            if (iniRel != null)
            {
                string iniPath = ContentPaths.ResolveInside(busesRoot, iniRel);
                if (File.Exists(iniPath))
                {
                    string? configured = ContentPaths.NormalizeFolderPath(ClassicModIni.Load(iniPath).Get("folders", "skins"));
                    if (configured != null && TryResolveSkinFile(busesRoot, vehicle.Folder + "/" + configured, skinFile) is { } configuredHit)
                        return configuredHit;
                }
            }

            foreach (string folder in DefaultSkinFolders)
            {
                if (TryResolveSkinFile(busesRoot, vehicle.Folder + "/" + folder, skinFile) is { } hit)
                    return hit;
            }
            return null;
        }

        static (string SkinsRelDir, string TargetPath)? TryResolveSkinFile(string busesRoot, string relDir, string skinFile)
        {
            string? relPath = ContentPaths.NormalizeFilePath(relDir + "/" + skinFile);
            if (relPath == null) return null;
            string full = ContentPaths.ResolveInside(busesRoot, relPath);
            return File.Exists(full) ? (relDir, full) : null;
        }

        static int ScoreSkinsDir(string relDir)
        {
            if (relDir.Equals("skins", StringComparison.OrdinalIgnoreCase)) return 4;
            if (relDir.Equals("pinturas", StringComparison.OrdinalIgnoreCase)) return 3;
            if (relDir.Equals("textures/skins", StringComparison.OrdinalIgnoreCase)
                || relDir.Equals("texturas/skins", StringComparison.OrdinalIgnoreCase)) return 3;
            if (relDir.Contains("skin", StringComparison.OrdinalIgnoreCase)
                || relDir.Contains("pintura", StringComparison.OrdinalIgnoreCase)) return 2;
            return 1;
        }
    }
}
