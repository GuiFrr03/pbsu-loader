using System;
using System.Collections.Generic;
using System.Linq;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    public enum ContentKind
    {
        Bus = 1,
        Map = 2,
        Visual = 3,
    }

    /// <summary>
    /// Um bloco de um arquivo. <see cref="Sha256"/> é do conteúdo cru e identifica o bloco em qualquer item;
    /// <see cref="StoredSize"/> é o tamanho guardado no servidor (1 byte de codec e o conteúdo, comprimido ou não).
    /// </summary>
    public sealed record ManifestChunk(string Sha256, int Size, int StoredSize);

    /// <summary>Arquivo do item. <see cref="Path"/> é relativo, com <c>/</c>, já normalizado.</summary>
    public sealed record ManifestFile(string Path, long Size, string Sha256, IReadOnlyList<ManifestChunk> Chunks);

    public sealed record ContentManifest(ContentKind Kind, string Name, int ChunkSize, IReadOnlyList<ManifestFile> Files)
    {
        public const int FormatVersion = 1;
        public const int DefaultChunkSize = 1 << 20;
        public const int MaxFiles = 100_000;
        public const long MaxFileBytes = 4L << 30;
        public const long MaxTotalBytes = 64L << 30;

        public long TotalBytes => Files.Sum(f => f.Size);

        public static long ChunkCountFor(long size, int chunkSize) => (size + chunkSize - 1) / chunkSize;
    }

    /// <summary>Invariantes do manifesto, conferidas tanto na leitura quanto na geração.</summary>
    public static class ManifestRules
    {
        /// <summary>Lança <see cref="ContentRejectedException"/> com o primeiro problema encontrado.</summary>
        public static void Validate(ContentManifest manifest)
        {
            if (!Enum.IsDefined(typeof(ContentKind), manifest.Kind)) throw Reject("unknown kind");
            if (!Validation.TextRules.IsValidIdentifier(manifest.Name)) throw Reject("invalid item name");
            if (manifest.ChunkSize != ContentManifest.DefaultChunkSize) throw Reject("unsupported chunk size");
            if (manifest.Files.Count > ContentManifest.MaxFiles) throw Reject("too many files");

            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            foreach (ManifestFile file in manifest.Files)
            {
                ValidateFile(file, manifest.ChunkSize);
                if (!files.Add(file.Path)) throw Reject($"duplicate path: {file.Path}");
                for (int slash = file.Path.IndexOf('/'); slash >= 0; slash = file.Path.IndexOf('/', slash + 1))
                    folders.Add(file.Path.Substring(0, slash));
                total += file.Size;
                if (total > ContentManifest.MaxTotalBytes) throw Reject("item too large");
            }
            // Um arquivo "a" e outro "a/b" não cabem no mesmo disco.
            string? clash = files.FirstOrDefault(folders.Contains);
            if (clash != null) throw Reject($"file and folder share a name: {clash}");
        }

        static void ValidateFile(ManifestFile file, int chunkSize)
        {
            if (file.Path == null || ContentPaths.NormalizeFilePath(file.Path) != file.Path) throw Reject($"path refused: {file.Path}");
            if (file.Size < 0 || file.Size > ContentManifest.MaxFileBytes) throw Reject($"invalid size: {file.Path}");
            if (!ContentHash.IsWellFormed(file.Sha256)) throw Reject($"invalid hash: {file.Path}");
            if (file.Chunks.Count != ContentManifest.ChunkCountFor(file.Size, chunkSize)) throw Reject($"chunk count mismatch: {file.Path}");
            for (int i = 0; i < file.Chunks.Count; i++)
            {
                ManifestChunk chunk = file.Chunks[i];
                long expected = i < file.Chunks.Count - 1 ? chunkSize : file.Size - (long)chunkSize * i;
                if (chunk.Size != expected) throw Reject($"wrong chunk size: {file.Path}");
                if (!ContentHash.IsWellFormed(chunk.Sha256)) throw Reject($"invalid chunk hash: {file.Path}");
                if (chunk.StoredSize < 1 || chunk.StoredSize > chunk.Size + 1) throw Reject($"invalid stored chunk size: {file.Path}");
            }
        }

        static ContentRejectedException Reject(string reason) => new(reason);
    }
}
