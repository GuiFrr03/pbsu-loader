using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>Para onde vão os blocos gerados. O mesmo bloco pode aparecer em vários arquivos e itens.</summary>
    public interface IChunkSink
    {
        /// <summary>
        /// Tamanho guardado de um bloco que já existe e decodifica para <paramref name="rawSize"/> bytes com o hash
        /// <paramref name="sha256"/>; null se não existe ou não confere, e então o bloco é gravado de novo.
        /// </summary>
        int? StoredSizeOf(string sha256, int rawSize);

        void Put(string sha256, byte[] stored);
    }

    /// <summary>Blocos em <c>raiz/ab/abcdef...</c>, a forma servida pelo HTTP estático da MP3.</summary>
    public sealed class DirectoryChunkSink : IChunkSink
    {
        readonly string _root;

        public DirectoryChunkSink(string root)
        {
            _root = root;
        }

        public static string RelativePathOf(string sha256) => sha256.Substring(0, 2) + "/" + sha256;

        public int? StoredSizeOf(string sha256, int rawSize)
        {
            string path = PathOf(sha256);
            if (!File.Exists(path)) return null;
            byte[] stored = File.ReadAllBytes(path);
            try
            {
                ChunkCodec.Decode(stored, new ManifestChunk(sha256, rawSize, stored.Length));
                return stored.Length;
            }
            catch (ContentIntegrityException)
            {
                return null;
            }
        }

        public void Put(string sha256, byte[] stored)
        {
            string path = PathOf(sha256);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string temporary = path + ContentPaths.TemporarySuffix;
            File.WriteAllBytes(temporary, stored);
            File.Move(temporary, path, overwrite: true);
        }

        string PathOf(string sha256)
        {
            if (!ContentHash.IsWellFormed(sha256)) throw new ArgumentException("malformed hash", nameof(sha256));
            return Path.Combine(_root, sha256.Substring(0, 2), sha256);
        }
    }

    /// <summary>Manifesto gerado e os arquivos da pasta que ficaram de fora (extensão ou nome recusado).</summary>
    public sealed record BuildResult(ContentManifest Manifest, IReadOnlyList<string> Skipped);

    public static class ManifestBuilder
    {
        /// <summary>
        /// Lê <paramref name="folder"/> inteira, corta cada arquivo em blocos e entrega ao <paramref name="sink"/> os que
        /// ele ainda não tem. Links e junções são pulados, para o item não puxar arquivo de fora da pasta.
        /// </summary>
        public static BuildResult Build(string folder, ContentKind kind, string name, IChunkSink sink)
        {
            var paths = new List<(string Full, string Relative)>();
            foreach (string full in Directory.EnumerateFiles(folder, "*", RecursiveNoLinks))
                paths.Add((full, Path.GetRelativePath(folder, full).Replace('\\', '/')));
            return BuildFrom(paths, kind, name, sink);
        }

        /// <summary>
        /// Monta o item a partir de entradas de <paramref name="root"/>: cada uma é um arquivo ou uma pasta inteira (caminho
        /// relativo, pode ter mais de um nível). É o caso de um ônibus clássico, que são os <c>.ini</c> mais a pasta do
        /// <c>baseDir</c>, ao lado de outros mods. Lança <see cref="ContentRejectedException"/> se uma entrada for insegura
        /// ou não existir.
        /// </summary>
        public static BuildResult BuildFromEntries(string root, IEnumerable<string> entries, ContentKind kind, string name, IChunkSink sink)
        {
            var paths = new List<(string Full, string Relative)>();
            string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            foreach (string entry in entries)
            {
                string normalized = ContentPaths.NormalizeFolderPath(entry) ?? throw new ContentRejectedException("unsafe entry: " + entry);
                string full = Path.Combine(fullRoot, normalized.Replace('/', Path.DirectorySeparatorChar));
                if (ContentPaths.PassesThroughLink(fullRoot, full)) throw new ContentRejectedException("entry goes through a link: " + entry);
                if (File.Exists(full))
                {
                    paths.Add((full, normalized));
                    continue;
                }
                if (!Directory.Exists(full)) throw new ContentRejectedException("entry not found: " + entry);
                foreach (string file in Directory.EnumerateFiles(full, "*", RecursiveNoLinks))
                    paths.Add((file, normalized + "/" + Path.GetRelativePath(full, file).Replace('\\', '/')));
            }
            return BuildFrom(paths, kind, name, sink);
        }

        static EnumerationOptions RecursiveNoLinks => new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };

        static BuildResult BuildFrom(List<(string Full, string Relative)> paths, ContentKind kind, string name, IChunkSink sink)
        {
            // Ordenar pelo caminho com "/" dá o mesmo manifesto (e o mesmo hash) no servidor Windows e no Linux.
            paths.Sort((a, b) => string.CompareOrdinal(a.Relative, b.Relative));

            var files = new List<ManifestFile>();
            var skipped = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            byte[] buffer = new byte[ContentManifest.DefaultChunkSize];
            foreach ((string full, string relative) in paths)
            {
                string? normalized = ContentPaths.NormalizeFilePath(relative);
                if (normalized == null || !seen.Add(normalized))
                {
                    skipped.Add(relative);
                    continue;
                }
                // Evita embutir no manifesto arquivos internos com caminho longo demais para o MAX_PATH do Windows.
                if (normalized.Contains('/') && normalized.Length > ContentPaths.MaxSafeRelativePathChars)
                {
                    skipped.Add(relative + " (caminho longo demais para o Windows)");
                    continue;
                }
                files.Add(Chunk(full, normalized, buffer, sink));
            }
            var manifest = new ContentManifest(kind, name, ContentManifest.DefaultChunkSize, files);
            ManifestRules.Validate(manifest);
            return new BuildResult(manifest, skipped);
        }

        static ManifestFile Chunk(string path, string normalized, byte[] buffer, IChunkSink sink)
        {
            using FileStream stream = ContentHash.OpenSequential(path);
            using var whole = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var chunks = new List<ManifestChunk>();
            long size = 0;
            int read;
            while ((read = ReadFull(stream, buffer)) > 0)
            {
                ReadOnlySpan<byte> raw = buffer.AsSpan(0, read);
                whole.AppendData(raw);
                string sha = ContentHash.Of(raw);
                int? stored = sink.StoredSizeOf(sha, read);
                if (stored == null)
                {
                    byte[] encoded = ChunkCodec.Encode(raw);
                    sink.Put(sha, encoded);
                    stored = encoded.Length;
                }
                chunks.Add(new ManifestChunk(sha, read, stored.Value));
                size += read;
            }
            return new ManifestFile(normalized, size, ContentHash.Finish(whole), chunks);
        }

        internal static int ReadFull(Stream stream, byte[] buffer)
        {
            int total = 0;
            int read;
            while (total < buffer.Length && (read = stream.Read(buffer, total, buffer.Length - total)) > 0) total += read;
            return total;
        }
    }
}
