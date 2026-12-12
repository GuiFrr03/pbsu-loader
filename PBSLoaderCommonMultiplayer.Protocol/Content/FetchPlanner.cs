using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    public enum FileAction
    {
        /// <summary>O destino já tem o arquivo certo.</summary>
        Present,

        /// <summary>Outro mod local tem o mesmo conteúdo; copia do disco.</summary>
        CopyLocal,

        /// <summary>Precisa dos blocos do servidor (os que ainda não estão no preparo).</summary>
        Download,

        /// <summary>Arquivo interno com caminho absoluto acima do limite do Windows; ignorado sem abortar o item.</summary>
        SkipTooLong,
    }

    public sealed record FilePlan(ManifestFile File, FileAction Action, string? LocalSource, IReadOnlyList<ManifestChunk> MissingChunks);

    public sealed record FetchPlan(IReadOnlyList<FilePlan> Files)
    {
        /// <summary>Blocos a baixar, sem repetição: o mesmo bloco em dois arquivos vem uma vez só.</summary>
        public IReadOnlyList<ManifestChunk> ChunksToDownload =>
            Files.SelectMany(f => f.MissingChunks).GroupBy(c => c.Sha256).Select(g => g.First()).ToList();

        public long BytesToDownload => ChunksToDownload.Sum(c => (long)c.StoredSize);

        public long BytesToCopy => Files.Where(f => f.Action == FileAction.CopyLocal).Sum(f => f.File.Size);

        public int Count(FileAction action) => Files.Count(f => f.Action == action);
    }

    public static class FetchPlanner
    {
        public static FetchPlan Plan(ContentManifest manifest, string destinationRoot, LocalContentIndex index, ChunkStaging staging)
        {
            var plans = new List<FilePlan>(manifest.Files.Count);
            foreach (ManifestFile file in manifest.Files)
            {
                if (!ContentPaths.TryResolveInside(destinationRoot, file.Path, out string? destination))
                {
                    // Descritores na raiz (.ini / .map.txt) são essenciais; arquivos internos longos demais são pulados.
                    if (!file.Path.Contains('/'))
                        throw new ContentRejectedException("path too long for the game: " + file.Path);
                    plans.Add(new FilePlan(file, FileAction.SkipTooLong, null, Array.Empty<ManifestChunk>()));
                    continue;
                }
                if (File.Exists(destination!) && new FileInfo(destination!).Length == file.Size && index.HashOf(destination!) == file.Sha256)
                {
                    plans.Add(new FilePlan(file, FileAction.Present, null, Array.Empty<ManifestChunk>()));
                    continue;
                }
                string? local = index.Find(file.Size, file.Sha256, excludeFolder: destinationRoot);
                if (local != null)
                {
                    plans.Add(new FilePlan(file, FileAction.CopyLocal, local, Array.Empty<ManifestChunk>()));
                    continue;
                }
                plans.Add(new FilePlan(file, FileAction.Download, null, file.Chunks.Where(c => !staging.Has(c)).ToList()));
            }
            return new FetchPlan(plans);
        }
    }
}
