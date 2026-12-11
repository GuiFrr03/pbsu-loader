using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>
    /// Imagem de prévia de um ônibus do catálogo, baixada sozinha (só os blocos do arquivo <see cref="CatalogVehicle.Preview"/>)
    /// para a tela de escolha não exigir o ônibus inteiro.
    /// </summary>
    public static class VehiclePreview
    {
        /// <summary>Maior prévia aceita. Um servidor que aponte a prévia para um arquivo grande não faz o cliente baixá-lo.</summary>
        public const long MaxBytes = 4L << 20;

        static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg" };

        // Uma prévia por vez para cada arquivo do cache: duas chamadas para o mesmo ônibus não gravam por cima uma da outra.
        static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Caminho da prévia em <paramref name="cacheFolder"/> (nome = SHA-256 do arquivo), baixando-a se ainda não estiver lá.
        /// Devolve null se o ônibus não tem prévia ou se ela não é PNG/JPG. Lança <see cref="ContentRejectedException"/> se a
        /// prévia não está no manifesto ou passa de <see cref="MaxBytes"/>, e <see cref="ContentIntegrityException"/> se o
        /// arquivo montado não confere com o manifesto. Cada chamada usa e apaga uma subpasta própria de
        /// <paramref name="stagingFolder"/>; chamadas ao mesmo tempo são permitidas.
        /// </summary>
        public static async Task<string?> GetAsync(ContentClient client, CatalogVehicle vehicle, string cacheFolder, string stagingFolder,
            CancellationToken token)
        {
            if (vehicle.Preview == null) return null;
            string extension = Path.GetExtension(vehicle.Preview).ToLowerInvariant();
            if (!ImageExtensions.Contains(extension)) return null;

            ContentManifest manifest = await client.GetManifestAsync(vehicle.ManifestSha256, token).ConfigureAwait(false);
            ManifestFile file = manifest.Files.FirstOrDefault(f => f.Path == vehicle.Preview)
                ?? throw new ContentRejectedException("preview is not in the manifest");
            if (file.Size > MaxBytes) throw new ContentRejectedException("preview too large");

            Directory.CreateDirectory(cacheFolder);
            string cached = Path.Combine(cacheFolder, file.Sha256 + extension);
            SemaphoreSlim gate = Gates.GetOrAdd(cached, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (File.Exists(cached) && ContentHash.OfFile(cached) == file.Sha256) return cached;
                byte[] bytes = await DownloadAsync(client, file, stagingFolder, token).ConfigureAwait(false);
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

        static async Task<byte[]> DownloadAsync(ContentClient client, ManifestFile file, string stagingFolder, CancellationToken token)
        {
            var staging = new ChunkStaging(Path.Combine(stagingFolder, Guid.NewGuid().ToString("N")));
            try
            {
                await client.DownloadChunksAsync(file.Chunks, staging, null, token).ConfigureAwait(false);
                using var image = new MemoryStream();
                foreach (ManifestChunk chunk in file.Chunks)
                {
                    byte[] data = staging.Read(chunk);
                    image.Write(data, 0, data.Length);
                }
                byte[] bytes = image.ToArray();
                if (bytes.LongLength != file.Size || ContentHash.Of(bytes) != file.Sha256)
                    throw new ContentIntegrityException("preview does not match the manifest");
                return bytes;
            }
            finally
            {
                staging.Clear();
            }
        }
    }
}
