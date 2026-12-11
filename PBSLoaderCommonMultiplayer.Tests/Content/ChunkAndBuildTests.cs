using System;
using System.IO;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using Xunit;
using static PBSLoaderCommonMultiplayer.Tests.Content.ContentData;

namespace PBSLoaderCommonMultiplayer.Tests.Content
{
    public class ChunkAndBuildTests
    {
        [Fact]
        public void CompressibleChunkGoesBrotliAndComesBack()
        {
            byte[] raw = Repeated(100_000);
            byte[] stored = ChunkCodec.Encode(raw);
            Assert.Equal(ChunkCodec.Brotli, stored[0]);
            Assert.True(stored.Length < 1000);
            Assert.Equal(raw, ChunkCodec.Decode(stored, new ManifestChunk(ContentHash.Of(raw), raw.Length, stored.Length)));
        }

        [Fact]
        public void IncompressibleChunkGoesRaw()
        {
            byte[] raw = Random(50_000, 1);
            byte[] stored = ChunkCodec.Encode(raw);
            Assert.Equal(ChunkCodec.Raw, stored[0]);
            Assert.Equal(raw.Length + 1, stored.Length);
            Assert.Equal(raw, ChunkCodec.Decode(stored, new ManifestChunk(ContentHash.Of(raw), raw.Length, stored.Length)));
        }

        [Fact]
        public void RuntimeCheckPassesWhereBrotliExists() => ChunkCodec.VerifyRuntime();

        [Fact]
        public void EmptyChunkEncodesRaw()
        {
            Assert.Equal(new[] { ChunkCodec.Raw }, ChunkCodec.Encode(ReadOnlySpan<byte>.Empty));
        }

        [Fact]
        public void DecompressionBombIsStopped()
        {
            byte[] stored = ChunkCodec.Encode(Repeated(1_000_000));
            var claimsSmall = new ManifestChunk(ContentHash.Of(Repeated(1000)), 1000, stored.Length);
            Assert.Throws<ContentIntegrityException>(() => ChunkCodec.Decode(stored, claimsSmall));
        }

        [Fact]
        public void BrokenChunksAreRefused()
        {
            byte[] raw = Random(100, 2);
            byte[] stored = ChunkCodec.Encode(raw);
            var chunk = new ManifestChunk(ContentHash.Of(raw), raw.Length, stored.Length);

            Assert.Throws<ContentIntegrityException>(() => ChunkCodec.Decode(stored.Take(50).ToArray(), chunk));
            Assert.Throws<ContentIntegrityException>(() => ChunkCodec.Decode(stored, chunk with { Sha256 = Hash('0') }));
            Assert.Throws<ContentIntegrityException>(() => ChunkCodec.Decode(stored, chunk with { Size = 99 }));

            byte[] unknownCodec = (byte[])stored.Clone();
            unknownCodec[0] = 7;
            Assert.Throws<ContentIntegrityException>(() => ChunkCodec.Decode(unknownCodec, chunk));

            byte[] garbage = new byte[] { ChunkCodec.Brotli, 1, 2, 3 };
            Assert.Throws<ContentIntegrityException>(() => ChunkCodec.Decode(garbage, chunk with { StoredSize = 4 }));
        }

        [Fact]
        public void BuilderChunksFilesSkipsForbiddenOnesAndDeduplicates()
        {
            using var folder = new TempFolder();
            byte[] big = Random(ContentManifest.DefaultChunkSize * 2 + 123, 3);
            folder.Write("modelo/onibus.3ds", big);
            folder.Write("copia/onibus.3ds", big);
            folder.Write("onibus.ini", Repeated(5000));
            folder.Write("vazio.txt", Array.Empty<byte>());
            folder.Write("plugin.dll", new byte[] { 1 });
            folder.Write("pbsmp-instalado.json", new byte[] { 1 });
            var sink = new MemorySink();

            BuildResult result = ManifestBuilder.Build(folder.Path, ContentKind.Bus, "Teste", sink);

            Assert.Equal(new[] { "copia/onibus.3ds", "modelo/onibus.3ds", "onibus.ini", "vazio.txt" }, result.Manifest.Files.Select(f => f.Path));
            Assert.Equal(new[] { "pbsmp-instalado.json", "plugin.dll" }, result.Skipped.OrderBy(s => s));
            ManifestFile model = result.Manifest.Files[1];
            Assert.Equal(ContentHash.Of(big), model.Sha256);
            Assert.Equal(3, model.Chunks.Count);
            Assert.Equal(123, model.Chunks[2].Size);
            Assert.Equal(4, sink.Puts);
            Assert.Equal(model.Chunks, result.Manifest.Files[0].Chunks);
            Assert.Empty(result.Manifest.Files[3].Chunks);
            ManifestRules.Validate(ManifestJson.Read(ManifestJson.Write(result.Manifest)));
        }

        [Fact]
        public void ManifestOrderIsTheSameOnEveryOperatingSystem()
        {
            using var folder = new TempFolder();
            folder.Write("a0.ini", new byte[] { 1 });
            folder.Write("a/x.ini", new byte[] { 2 });
            BuildResult result = ManifestBuilder.Build(folder.Path, ContentKind.Bus, "Teste", new MemorySink());
            Assert.Equal(new[] { "a/x.ini", "a0.ini" }, result.Manifest.Files.Select(f => f.Path));
        }

        [Fact]
        public void DirectorySinkStoresByHashAndIsReused()
        {
            using var source = new TempFolder();
            using var blocks = new TempFolder();
            source.Write("a.ini", Repeated(3000));
            var sink = new DirectoryChunkSink(blocks.Path);

            ContentManifest first = ManifestBuilder.Build(source.Path, ContentKind.Map, "Mapa", sink).Manifest;
            ManifestChunk chunk = first.Files[0].Chunks[0];
            string stored = Path.Combine(blocks.Path, DirectoryChunkSink.RelativePathOf(chunk.Sha256));
            Assert.True(File.Exists(stored));
            Assert.Equal(chunk.StoredSize, new FileInfo(stored).Length);
            Assert.Equal(Repeated(3000), ChunkCodec.Decode(File.ReadAllBytes(stored), chunk));

            DateTime written = File.GetLastWriteTimeUtc(stored);
            ContentManifest second = ManifestBuilder.Build(source.Path, ContentKind.Map, "Mapa", sink).Manifest;
            Assert.Equal(first.Files[0].Chunks, second.Files[0].Chunks);
            Assert.Equal(written, File.GetLastWriteTimeUtc(stored));
            Assert.Throws<ArgumentException>(() => sink.StoredSizeOf("../x", 1));
        }

        [Fact]
        public void DamagedStoredChunkIsWrittenAgain()
        {
            using var source = new TempFolder();
            using var blocks = new TempFolder();
            source.Write("a.ini", Repeated(3000));
            var sink = new DirectoryChunkSink(blocks.Path);
            ManifestChunk chunk = ManifestBuilder.Build(source.Path, ContentKind.Map, "Mapa", sink).Manifest.Files[0].Chunks[0];
            string stored = Path.Combine(blocks.Path, DirectoryChunkSink.RelativePathOf(chunk.Sha256));
            byte[] good = File.ReadAllBytes(stored);

            File.WriteAllBytes(stored, new byte[] { 9, 9, 9 });
            Assert.Null(sink.StoredSizeOf(chunk.Sha256, chunk.Size));
            ContentManifest again = ManifestBuilder.Build(source.Path, ContentKind.Map, "Mapa", sink).Manifest;
            Assert.Equal(chunk, again.Files[0].Chunks[0]);
            Assert.Equal(good, File.ReadAllBytes(stored));
            Assert.Null(sink.StoredSizeOf(new string('c', ContentHash.HexLength), 10));
        }

        [Fact]
        public void BuilderSkipsJunctions()
        {
            using var folder = new TempFolder();
            using var outside = new TempFolder();
            outside.Write("segredo.txt", new byte[] { 1 });
            folder.Write("a.txt", new byte[] { 2 });
            if (!TryCreateJunction(folder.Sub("link"), outside.Path)) return;

            BuildResult result = ManifestBuilder.Build(folder.Path, ContentKind.Bus, "Teste", new MemorySink());
            Assert.Equal(new[] { "a.txt" }, result.Manifest.Files.Select(f => f.Path));
        }
    }
}
