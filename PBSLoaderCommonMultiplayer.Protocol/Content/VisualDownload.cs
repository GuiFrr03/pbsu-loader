using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>
    /// Pacote de visualização de outro jogador no cache (<see cref="ContentRoots.VisualRoot"/>). Não procura nada nas pastas
    /// de mods do jogador: o pacote é malha e textura já convertidas, que nenhum mod tem.
    /// </summary>
    public static class VisualDownload
    {
        /// <summary>Maior LOD2 aceito, pelo catálogo e pelo manifesto.</summary>
        public const long MaxLod2Bytes = 32L << 20;

        /// <summary>Maior LOD1 aceito, pelo catálogo e pelo manifesto.</summary>
        public const long MaxLod1Bytes = 96L << 20;

        /// <summary>Maior LOD0 visual aceito, pelo catálogo e pelo manifesto.</summary>
        public const long MaxLod0Bytes = 256L << 20;

        /// <summary>Teto em bytes do pacote visual para o nível <paramref name="lod"/> (0, 1 ou 2).</summary>
        public static long MaxBytesForLod(int lod) => lod switch
        {
            0 => MaxLod0Bytes,
            1 => MaxLod1Bytes,
            2 => MaxLod2Bytes,
            _ => throw new ArgumentOutOfRangeException(nameof(lod)),
        };

        // Dois jogadores com o mesmo ônibus pedem o mesmo pacote: um download por pasta do cache.
        static readonly ConcurrentDictionary<string, SemaphoreSlim> Gates = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Pasta do pacote no cache, baixando o que falta. <paramref name="planned"/> recebe os bytes a baixar (guardados,
        /// a mesma unidade de <paramref name="progress"/>), 0 se já está tudo lá. Lança <see cref="ContentRejectedException"/>
        /// se o catálogo ou o manifesto passam de <paramref name="maxBytes"/> ou se o manifesto não é de visualização, e
        /// <see cref="ContentIntegrityException"/> se um bloco não confere.
        /// </summary>
        public static async Task<string> EnsureAsync(ContentClient client, CatalogItem level, string cacheRoot, string origin, long maxBytes,
            Action<long>? planned, IProgress<long>? progress, CancellationToken token)
        {
            if (maxBytes < 0 || level.TotalBytes < 0 || level.TotalBytes > maxBytes) throw new ContentRejectedException("visual package too large");
            string root = ContentRoots.VisualRoot(cacheRoot, level.ManifestSha256);
            SemaphoreSlim gate = Gates.GetOrAdd(root, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var staging = new ChunkStaging(ContentRoots.Staging(cacheRoot, ContentRoots.VisualFolder, level.ManifestSha256));
                var noLocalMods = new LocalContentIndex(Array.Empty<string>(), Path.Combine(cacheRoot, ContentRoots.VisualFolder, "indice.json"));
                ItemPlan plan = await ItemDownload.PlanAsync(client, level.ManifestSha256, ContentKind.Visual, root, noLocalMods, staging, token)
                    .ConfigureAwait(false);
                if (ExceedsLimit(plan.Manifest, maxBytes)) throw new ContentRejectedException("visual package too large");
                planned?.Invoke(plan.UpToDate ? 0 : plan.Fetch.BytesToDownload);
                if (plan.UpToDate) return root;
                await ItemDownload.RunAsync(client, plan, root, staging, new InstallOrigin(origin, level.ManifestSha256, DateTime.UtcNow),
                    ItemDownload.FreeBytes(root), progress, token).ConfigureAwait(false);
                return root;
            }
            finally
            {
                gate.Release();
            }
        }

        static bool ExceedsLimit(ContentManifest manifest, long maxBytes)
        {
            long total = 0;
            foreach (ManifestFile file in manifest.Files)
            {
                if (file.Size < 0 || file.Size > maxBytes - total) return true;
                total += file.Size;
            }
            return false;
        }
    }
}
