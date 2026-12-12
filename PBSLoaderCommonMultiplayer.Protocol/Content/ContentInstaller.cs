using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>De onde veio um item instalado pelo multiplayer; vai no marcador da raiz.</summary>
    public sealed record InstallOrigin(string Server, string ManifestSha256, DateTime InstalledUtc);

    public sealed record InstallReport(int Written, int Copied, int AlreadyPresent, int Removed, long BytesWritten, int SkippedTooLong = 0);

    /// <summary>
    /// Grava um item numa raiz do multiplayer. Todo arquivo é escrito num temporário ao lado, conferido pelo hash do
    /// manifesto e só então movido para o nome final; uma queda no meio nunca deixa arquivo pela metade no destino.
    /// </summary>
    public static class ContentInstaller
    {
        /// <summary>
        /// Cria a raiz com o marcador, ou atualiza o marcador de uma raiz que já é do multiplayer. Pasta que existe sem
        /// marcador é do jogador: lança <see cref="ContentRejectedException"/> e não toca em nada.
        /// </summary>
        public static void PrepareOwnedRoot(string root, ContentManifest manifest, InstallOrigin origin)
        {
            if (Directory.Exists(root) && !IsOwnedRoot(root) && Directory.EnumerateFileSystemEntries(root).Any())
                throw new ContentRejectedException("destination folder exists and was not created by multiplayer");
            Directory.CreateDirectory(root);
            string marker = Path.Combine(root, ContentPaths.OwnerMarkerFileName);
            string temporary = marker + ContentPaths.TemporarySuffix;
            using (FileStream stream = File.Create(temporary))
            using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                json.WriteStartObject();
                json.WriteString("kind", ManifestJson.KindName(manifest.Kind));
                json.WriteString("name", manifest.Name);
                json.WriteString("server", origin.Server);
                json.WriteString("manifestSha256", origin.ManifestSha256);
                json.WriteString("installedUtc", origin.InstalledUtc.ToUniversalTime().ToString("O"));
                json.WriteEndObject();
            }
            File.Move(temporary, marker, overwrite: true);
        }

        public static bool IsOwnedRoot(string root) => File.Exists(Path.Combine(root, ContentPaths.OwnerMarkerFileName));

        /// <summary>
        /// Executa o plano. Os blocos de todo arquivo a baixar precisam já estar no <paramref name="staging"/>. Lança
        /// <see cref="ContentIntegrityException"/> se uma cópia local mudou desde o plano (refazer o plano resolve).
        /// </summary>
        public static InstallReport Install(string root, FetchPlan plan, ChunkStaging staging)
        {
            if (!IsOwnedRoot(root)) throw new ContentRejectedException("root was not created by multiplayer");
            int written = 0, copied = 0, present = 0, skippedTooLong = 0;
            long bytes = 0;
            foreach (FilePlan file in plan.Files)
            {
                if (file.Action == FileAction.SkipTooLong)
                {
                    skippedTooLong++;
                    continue;
                }
                string destination = ContentPaths.ResolveInside(root, file.File.Path);
                switch (file.Action)
                {
                    case FileAction.Present:
                        present++;
                        continue;
                    case FileAction.CopyLocal:
                        WriteVerified(destination, file.File, output => CopyFrom(file.LocalSource!, output));
                        copied++;
                        break;
                    default:
                        WriteVerified(destination, file.File, output => AssembleFrom(staging, file.File, output));
                        written++;
                        break;
                }
                bytes += file.File.Size;
            }
            int removed = RemoveFilesNotIn(root, plan);
            return new InstallReport(written, copied, present, removed, bytes, skippedTooLong);
        }

        // Numa atualização, arquivo que saiu do manifesto ainda seria lido pelo jogo (um .ini a mais é um ônibus a mais).
        static int RemoveFilesNotIn(string root, FetchPlan plan)
        {
            var keep = new HashSet<string>(
                plan.Files.Where(f => f.Action != FileAction.SkipTooLong).Select(f => ContentPaths.ResolveInside(root, f.File.Path)),
                StringComparer.OrdinalIgnoreCase)
            {
                Path.GetFullPath(Path.Combine(root, ContentPaths.OwnerMarkerFileName)),
            };
            var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
            int removed = 0;
            foreach (string file in Directory.EnumerateFiles(root, "*", options).Select(Path.GetFullPath).ToList())
            {
                if (keep.Contains(file)) continue;
                File.Delete(file);
                removed++;
            }
            foreach (string dir in Directory.EnumerateDirectories(root, "*", options).OrderByDescending(d => d.Length).ToList())
            {
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            }
            return removed;
        }

        static void CopyFrom(string source, Stream output)
        {
            using FileStream input = ContentHash.OpenSequential(source);
            input.CopyTo(output);
        }

        static void AssembleFrom(ChunkStaging staging, ManifestFile file, Stream output)
        {
            foreach (ManifestChunk chunk in file.Chunks)
            {
                if (!staging.Has(chunk)) throw new InvalidOperationException("chunk not downloaded yet: " + chunk.Sha256);
                output.Write(staging.Read(chunk));
            }
        }

        static void WriteVerified(string destination, ManifestFile file, Action<Stream> fill)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            string temporary = destination + ContentPaths.TemporarySuffix;
            try
            {
                using (var hashing = new HashingStream(File.Create(temporary)))
                {
                    fill(hashing);
                    if (hashing.Length != file.Size || hashing.FinishHash() != file.Sha256)
                        throw new ContentIntegrityException("file does not match the manifest: " + file.Path);
                }
                File.Move(temporary, destination, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary)) File.Delete(temporary);
            }
        }

        /// <summary>Calcula o hash do que passa, para não reler o arquivo depois de escrito.</summary>
        sealed class HashingStream : Stream
        {
            readonly Stream _inner;
            readonly IncrementalHash _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long _length;

            public HashingStream(Stream inner)
            {
                _inner = inner;
            }

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => _length;

            public override long Position
            {
                get => _length;
                set => throw new NotSupportedException();
            }

            public string FinishHash() => ContentHash.Finish(_hash);

            public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

            public override void Write(ReadOnlySpan<byte> buffer)
            {
                _hash.AppendData(buffer);
                _inner.Write(buffer);
                _length += buffer.Length;
            }

            public override void Flush() => _inner.Flush();
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _inner.Dispose();
                    _hash.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
