using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using Xunit;
using static PBSLoaderCommonMultiplayer.Tests.Content.ContentData;

namespace PBSLoaderCommonMultiplayer.Tests.Content
{
    public class ManifestTests
    {
        [Theory]
        [InlineData("onibus.ini", "onibus.ini")]
        [InlineData("texturas\\pintura.png", "texturas/pintura.png")]
        [InlineData("a/b/c/modelo.3ds", "a/b/c/modelo.3ds")]
        [InlineData("Som Motor.OGG", "Som Motor.OGG")]
        [InlineData("a..b.png", "a..b.png")]
        public void AcceptedPathsAreNormalized(string input, string expected)
        {
            Assert.Equal(expected, ContentPaths.NormalizeFilePath(input));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("/raiz.png")]
        [InlineData("C:/x.png")]
        [InlineData("../fora.png")]
        [InlineData("a/../../fora.png")]
        [InlineData("a/./b.png")]
        [InlineData("a//b.png")]
        [InlineData("plugin.dll")]
        [InlineData("script.lua")]
        [InlineData("pacote.zip")]
        [InlineData("sem_extensao")]
        [InlineData("textura.png.mp-tmp")]
        [InlineData("pbsmp-instalado.json")]
        [InlineData("sub/PBSMP-INSTALADO.JSON")]
        [InlineData("CON.png")]
        [InlineData("pasta./a.png")]
        [InlineData("a/b/c/d/e/f/g/h/i/j/k/l/m/n/o/p/q.png")]
        public void DangerousPathsAreRefused(string? input)
        {
            Assert.Null(ContentPaths.NormalizeFilePath(input));
        }

        [Fact]
        public void LongPathsAreRefused()
        {
            Assert.Null(ContentPaths.NormalizeFilePath(new string('a', 237) + ".png"));
            Assert.NotNull(ContentPaths.NormalizeFilePath(new string('a', 236) + ".png"));
        }

        [Theory]
        [InlineData("..", false)]
        [InlineData(".", false)]
        [InlineData("a..b", true)]
        [InlineData(" a", false)]
        [InlineData("COM0.png", false)]
        [InlineData("lpt\u00B9.ini", false)]
        [InlineData("CONIN$", false)]
        [InlineData("conout$.txt", false)]
        [InlineData("\U000E0001tag", false)]
        [InlineData("\U000F0000", false)]
        [InlineData("\U0001F68C onibus.png", true)]
        public void SafeFileNames(string name, bool safe)
        {
            Assert.Equal(safe, TextRules.IsSafeFileName(name));
        }

        [Fact]
        public void LoneSurrogatesAreNotSafe()
        {
            // Atributo guarda texto em UTF-8 e troca surrogate solto por U+FFFD, então estes casos ficam aqui.
            Assert.False(TextRules.IsSafeFileName("x\uD800.png"));
            Assert.False(TextRules.IsSafeFileName("y\uDC00"));
            Assert.Null(TextRules.NormalizePlayerName("Ana\uD800"));
        }

        [Fact]
        public void ManifestRoundTripsAndHashIsStable()
        {
            ContentManifest manifest = Manifest(SmallFile("a.ini", Encoding.UTF8.GetBytes("[x]")), SmallFile("vazio.txt", Array.Empty<byte>()));
            byte[] json = ManifestJson.Write(manifest);
            ContentManifest read = ManifestJson.Read(json);

            Assert.Equal(manifest.Kind, read.Kind);
            Assert.Equal(manifest.Name, read.Name);
            Assert.Equal(manifest.Files.Select(f => f.Path), read.Files.Select(f => f.Path));
            Assert.Equal(manifest.Files[0].Chunks, read.Files[0].Chunks);
            Assert.Equal(json, ManifestJson.Write(read));
            Assert.Equal(ManifestJson.HashOf(manifest), ManifestJson.HashOf(read));
            Assert.Equal(3, read.TotalBytes);
        }

        [Fact]
        public void MapKindRoundTrips()
        {
            ContentManifest map = Manifest(SmallFile("mapa.txt", new byte[] { 1 })) with { Kind = ContentKind.Map };
            Assert.Equal(ContentKind.Map, ManifestJson.Read(ManifestJson.Write(map)).Kind);
        }

        public static IEnumerable<object[]> InvalidManifests()
        {
            ManifestFile ok = SmallFile("a.ini", new byte[] { 1, 2 });
            yield return new object[] { Manifest(ok) with { Kind = (ContentKind)9 } };
            yield return new object[] { Manifest(ok) with { Name = "../x" } };
            yield return new object[] { Manifest(ok) with { ChunkSize = 4096 } };
            yield return new object[] { Manifest(ok with { Path = "../a.ini" }) };
            yield return new object[] { Manifest(ok with { Path = "a\\b.ini" }) };
            yield return new object[] { Manifest(ok with { Path = null! }) };
            yield return new object[] { Manifest(ok, ok with { Path = "A.INI" }) };
            yield return new object[] { Manifest(ok with { Size = -1 }) };
            yield return new object[] { Manifest(ok with { Size = ContentManifest.MaxFileBytes + 1 }) };
            yield return new object[] { Manifest(ok with { Sha256 = "ABC" }) };
            yield return new object[] { Manifest(ok with { Sha256 = Hash('G') }) };
            yield return new object[] { Manifest(ok with { Chunks = Array.Empty<ManifestChunk>() }) };
            yield return new object[] { Manifest(ok with { Chunks = new[] { ok.Chunks[0] with { Size = 1 } } }) };
            yield return new object[] { Manifest(ok with { Chunks = new[] { ok.Chunks[0] with { Sha256 = "x" } } }) };
            yield return new object[] { Manifest(ok with { Chunks = new[] { ok.Chunks[0] with { StoredSize = 0 } } }) };
            yield return new object[] { Manifest(ok with { Chunks = new[] { ok.Chunks[0] with { StoredSize = 4 } } }) };
            yield return new object[] { Manifest(SmallFile("a", new byte[] { 1 }) with { Path = "pasta.txt" }, SmallFile("pasta.txt/b.ini", new byte[] { 1 })) };
        }

        [Theory]
        [MemberData(nameof(InvalidManifests))]
        public void InvalidManifestsAreRejected(ContentManifest manifest)
        {
            Assert.Throws<ContentRejectedException>(() => ManifestRules.Validate(manifest));
            Assert.Throws<ContentRejectedException>(() => ManifestJson.Write(manifest));
        }

        [Fact]
        public void TooManyOrTooBigFilesAreRejected()
        {
            var many = Enumerable.Range(0, ContentManifest.MaxFiles + 1).Select(i => SmallFile($"f{i}.txt", Array.Empty<byte>())).ToArray();
            Assert.Throws<ContentRejectedException>(() => ManifestRules.Validate(Manifest(many)));

            ManifestFile huge = Huge("a.png");
            var tooBig = Enumerable.Range(0, 17).Select(i => huge with { Path = $"f{i}.png" }).ToArray();
            Assert.Throws<ContentRejectedException>(() => ManifestRules.Validate(Manifest(tooBig)));
        }

        [Fact]
        public void MultiChunkFileNeedsFullChunksExceptTheLast()
        {
            ManifestFile huge = Huge("a.png");
            ManifestRules.Validate(Manifest(huge));
            var shortMiddle = huge.Chunks.ToArray();
            shortMiddle[0] = shortMiddle[0] with { Size = 10, StoredSize = 11 };
            Assert.Throws<ContentRejectedException>(() => ManifestRules.Validate(Manifest(huge with { Chunks = shortMiddle })));
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("[]")]
        [InlineData("{\"format\":2,\"kind\":\"bus\",\"name\":\"x\",\"chunkSize\":1048576,\"files\":[]}")]
        [InlineData("{\"format\":1,\"kind\":\"trem\",\"name\":\"x\",\"chunkSize\":1048576,\"files\":[]}")]
        [InlineData("{\"format\":1,\"kind\":\"bus\",\"name\":null,\"chunkSize\":1048576,\"files\":[]}")]
        [InlineData("{\"format\":1,\"kind\":\"bus\",\"name\":\"x\",\"chunkSize\":1048576}")]
        [InlineData("{\"format\":1,\"kind\":\"bus\",\"name\":\"x\",\"chunkSize\":\"grande\",\"files\":[]}")]
        [InlineData("{\"format\":1,\"kind\":\"bus\",\"name\":\"x\",\"chunkSize\":1048576,\"files\":[{\"path\":\"a.png\",\"size\":99999999999999999999,\"sha256\":\"\",\"chunks\":[]}]}")]
        [InlineData("{\"format\":1,\"kind\":\"bus\",\"name\":\"x\",\"chunkSize\":1048576,\"files\":[[[[[[[[[[1]]]]]]]]]]}")]
        public void MalformedJsonIsRejected(string json)
        {
            Assert.Throws<ContentRejectedException>(() => ManifestJson.Read(Encoding.UTF8.GetBytes(json)));
        }

        [Fact]
        public void OversizedJsonIsRejectedBeforeParsing()
        {
            Assert.Throws<ContentRejectedException>(() => ManifestJson.Read(new byte[ManifestJson.MaxBytes + 1]));
        }

        [Fact]
        public void JsonWithTooManyFilesStopsEarly()
        {
            var json = new StringBuilder("{\"format\":1,\"kind\":\"bus\",\"name\":\"x\",\"chunkSize\":1048576,\"files\":[");
            string entry = "{\"path\":\"a.txt\",\"size\":0,\"sha256\":\"" + Hash('0') + "\",\"chunks\":[]}";
            json.Append(string.Join(",", Enumerable.Repeat(entry, ContentManifest.MaxFiles + 1)));
            json.Append("]}");
            ContentRejectedException e = Assert.Throws<ContentRejectedException>(() => ManifestJson.Read(Encoding.UTF8.GetBytes(json.ToString())));
            Assert.Equal("too many files", e.Message);
        }

        static ManifestFile Huge(string path)
        {
            long size = ContentManifest.MaxFileBytes;
            int count = (int)ContentManifest.ChunkCountFor(size, ContentManifest.DefaultChunkSize);
            var chunks = Enumerable.Repeat(new ManifestChunk(Hash('1'), ContentManifest.DefaultChunkSize, 10), count).ToArray();
            return new ManifestFile(path, size, Hash('2'), chunks);
        }
    }
}
