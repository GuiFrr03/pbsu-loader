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

        /// <summary>
        /// Maior largura ou altura aceita. O teto de bytes não basta: um PNG pequeno pode declarar dimensões que, decodificadas,
        /// ocupam gigabytes de memória.
        /// </summary>
        public const int MaxSide = 4096;

        static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg" };
        static readonly byte[] PngSignature = { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };

        /// <summary>Se a imagem é PNG ou JPG com dimensões lidas do cabeçalho entre 1 e <see cref="MaxSide"/>.</summary>
        public static bool HasAcceptableSize(ReadOnlySpan<byte> image) =>
            TryReadSize(image, out int width, out int height) && width is > 0 and <= MaxSide && height is > 0 and <= MaxSide;

        /// <summary>Largura e altura declaradas no cabeçalho PNG (IHDR) ou JPEG (SOFn), sem decodificar a imagem.</summary>
        public static bool TryReadSize(ReadOnlySpan<byte> image, out int width, out int height)
        {
            if (image.StartsWith(PngSignature)) return TryReadPngSize(image, out width, out height);
            if (image.Length >= 2 && image[0] == 0xFF && image[1] == 0xD8) return TryReadJpegSize(image, out width, out height);
            width = height = 0;
            return false;
        }

        static bool TryReadPngSize(ReadOnlySpan<byte> image, out int width, out int height)
        {
            width = height = 0;
            // Assinatura (8), tamanho do bloco (4) e o tipo "IHDR" (4); largura e altura em big-endian logo depois.
            if (image.Length < 24 || !image.Slice(12, 4).SequenceEqual("IHDR"u8)) return false;
            uint w = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(image.Slice(16, 4));
            uint h = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(image.Slice(20, 4));
            if (w > int.MaxValue || h > int.MaxValue) return false;
            width = (int)w;
            height = (int)h;
            return true;
        }

        static bool TryReadJpegSize(ReadOnlySpan<byte> image, out int width, out int height)
        {
            width = height = 0;
            int position = 2;
            while (position + 4 <= image.Length)
            {
                if (image[position] != 0xFF) return false;
                byte marker = image[position + 1];
                position += 2;
                if (marker == 0xFF) { position--; continue; }
                if (marker == 0x01 || marker is >= 0xD0 and <= 0xD7) continue;
                if (marker is 0xD9 or 0xDA) return false;
                int length = (image[position] << 8) | image[position + 1];
                if (length < 2) return false;
                if (IsStartOfFrame(marker))
                {
                    if (position + 7 > image.Length || length < 7) return false;
                    height = (image[position + 3] << 8) | image[position + 4];
                    width = (image[position + 5] << 8) | image[position + 6];
                    return true;
                }
                position += length;
            }
            return false;
        }

        // SOF0 a SOF15, menos DHT (C4), JPG (C8) e DAC (CC), que dividem a faixa mas não são quadros (ITU T.81, tabela B.1).
        static bool IsStartOfFrame(byte marker) => marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC;

        // Uma prévia por vez para cada arquivo do cache: duas chamadas para o mesmo ônibus não gravam por cima uma da outra.
        static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Caminho da prévia em <paramref name="cacheFolder"/> (nome = SHA-256 do arquivo), baixando-a se ainda não estiver lá.
        /// Devolve null se o ônibus não tem prévia ou se ela não é PNG/JPG. Lança <see cref="ContentRejectedException"/> se a
        /// prévia não está no manifesto, passa de <see cref="MaxBytes"/> ou tem dimensões fora de <see cref="HasAcceptableSize"/>, e <see cref="ContentIntegrityException"/> se o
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
                if (!HasAcceptableSize(bytes)) throw new ContentRejectedException("preview dimensions not accepted");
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
