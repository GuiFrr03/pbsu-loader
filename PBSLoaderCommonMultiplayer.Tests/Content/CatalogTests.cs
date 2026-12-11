using System;
using System.IO;
using System.Linq;
using System.Text;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using Xunit;
using static PBSLoaderCommonMultiplayer.Tests.Content.ContentData;

namespace PBSLoaderCommonMultiplayer.Tests.Content
{
    public class CatalogTests
    {
        static readonly CatalogVehicle Bus = new("Onibus A.ini", "Ônibus A", "Onibus A", Hash('b'), 1000, "Onibus A/preview.png",
            "https://autor.example/x", new[] { "p1.png" });

        static readonly ContentCatalog Catalog = new("Servidor", "https://cdn.example/pbs", new DateTime(2026, 12, 11, 3, 0, 0, DateTimeKind.Utc),
            new CatalogMap("Mapa.map.txt", "Mapa", Hash('a'), 5000), new[] { Bus });

        [Fact]
        public void CatalogRoundTrips()
        {
            ContentCatalog read = CatalogJson.Read(CatalogJson.Write(Catalog));
            Assert.Equal(Catalog.ServerName, read.ServerName);
            Assert.Equal(Catalog.ContentBaseUrl, read.ContentBaseUrl);
            Assert.Equal(Catalog.PreparedUtc, read.PreparedUtc);
            Assert.Equal(Catalog.Map, read.Map);
            Assert.Equal(Bus with { Skins = null! }, read.Vehicles[0] with { Skins = null! });
            Assert.Equal(Bus.Skins, read.Vehicles[0].Skins);
        }

        [Fact]
        public void OptionalFieldsCanBeMissing()
        {
            ContentCatalog bare = Catalog with { ContentBaseUrl = null, Vehicles = new[] { Bus with { Preview = null, AuthorUrl = null } } };
            ContentCatalog read = CatalogJson.Read(CatalogJson.Write(bare));
            Assert.Null(read.ContentBaseUrl);
            Assert.Null(read.Vehicles[0].Preview);
            Assert.Null(read.Vehicles[0].AuthorUrl);
        }

        public static TheoryData<ContentCatalog> InvalidCatalogs() => new()
        {
            Catalog with { ServerName = "a\u0001" },
            Catalog with { ContentBaseUrl = "file:///C:/x" },
            Catalog with { ContentBaseUrl = "ftp://x" },
            Catalog with { ContentBaseUrl = "/relativo" },
            Catalog with { Map = Catalog.Map with { MapFile = "Mapa.txt" } },
            Catalog with { Map = Catalog.Map with { MapFile = "../Mapa.map.txt" } },
            Catalog with { Map = Catalog.Map with { Name = null! } },
            Catalog with { Map = Catalog.Map with { ManifestSha256 = "x" } },
            Catalog with { Map = Catalog.Map with { TotalBytes = -1 } },
            Catalog with { Map = null! },
            Catalog with { Vehicles = new[] { Bus with { Id = "Onibus.dll" } } },
            Catalog with { Vehicles = new[] { Bus with { Id = "../Onibus.ini" } } },
            Catalog with { Vehicles = new[] { Bus with { DisplayName = new string('x', 97) } } },
            Catalog with { Vehicles = new[] { Bus with { Folder = "../fora" } } },
            Catalog with { Vehicles = new[] { Bus with { Folder = null! } } },
            Catalog with { Vehicles = new[] { Bus with { Preview = "Onibus A/../../x.png" } } },
            Catalog with { Vehicles = new[] { Bus with { AuthorUrl = "javascript:alert(1)" } } },
            Catalog with { Vehicles = new[] { Bus with { Skins = new[] { "../p.png" } } } },
            Catalog with { Vehicles = new[] { Bus with { Skins = Enumerable.Repeat("p.png", CatalogJson.MaxSkinsPerVehicle + 1).ToArray() } } },
            Catalog with { Vehicles = new[] { Bus, Bus with { Id = "ONIBUS A.INI" } } },
            Catalog with { Vehicles = Enumerable.Range(0, CatalogJson.MaxVehicles + 1).Select(i => Bus with { Id = $"b{i}.ini" }).ToArray() },
            Catalog with { Vehicles = new[] { Bus with { Visual = new[] { new CatalogItem(Hash('c'), 1), new CatalogItem(Hash('d'), 1) } } } },
            Catalog with { Vehicles = new[] { Bus with { Visual = new[] { new CatalogItem(Hash('c'), 1), new CatalogItem("x", 1), new CatalogItem(Hash('e'), 1) } } } },
            Catalog with { Vehicles = new[] { Bus with { Visual = new[] { new CatalogItem(Hash('c'), 1), new CatalogItem(Hash('d'), -1), null! } } } },
        };

        [Theory]
        [MemberData(nameof(InvalidCatalogs))]
        public void InvalidCatalogsAreRejected(ContentCatalog catalog)
        {
            Assert.Throws<ContentRejectedException>(() => CatalogJson.Validate(catalog));
        }

        [Theory]
        [InlineData("nada")]
        [InlineData("{\"format\":2}")]
        [InlineData("{\"format\":1,\"serverName\":\"s\",\"preparedUtc\":\"ontem\",\"map\":{},\"vehicles\":[]}")]
        [InlineData("{\"format\":1,\"serverName\":\"s\",\"preparedUtc\":null,\"map\":{},\"vehicles\":[]}")]
        [InlineData("{\"format\":1,\"serverName\":\"s\",\"preparedUtc\":\"2026-12-11T00:00:00Z\",\"map\":{\"mapFile\":\"m.map.txt\",\"name\":\"m\",\"manifestSha256\":\"x\",\"totalBytes\":1},\"vehicles\":[{\"skins\":[1]}]}")]
        public void MalformedCatalogJsonIsRejected(string json)
        {
            Assert.Throws<ContentRejectedException>(() => CatalogJson.Read(Encoding.UTF8.GetBytes(json)));
        }

        [Fact]
        public void VisualLevelsRoundTripAndAreCapped()
        {
            var visual = new[] { new CatalogItem(Hash('c'), 10), new CatalogItem(Hash('d'), 5), new CatalogItem(Hash('e'), 1) };
            ContentCatalog withVisual = Catalog with { Vehicles = new[] { Bus with { Visual = visual } } };
            Assert.Equal(visual, CatalogJson.Read(CatalogJson.Write(withVisual)).Vehicles[0].Visual);

            string json = Encoding.UTF8.GetString(CatalogJson.Write(withVisual));
            string level = "{\"manifestSha256\":\"" + Hash('f') + "\",\"totalBytes\":1}";
            string four = json.Replace("\"visual\": [", "\"visual\": [" + level + ",");
            Assert.NotEqual(json, four);
            Assert.Equal("invalid visual levels", Assert.Throws<ContentRejectedException>(() => CatalogJson.Read(Encoding.UTF8.GetBytes(four))).Message);
        }

        [Fact]
        public void HugeCatalogIsRejectedBeforeParsing()
        {
            Assert.Throws<ContentRejectedException>(() => CatalogJson.Read(new byte[CatalogJson.MaxBytes + 1]));
        }

        [Fact]
        public void CatalogJsonStopsAtTheLimits()
        {
            string head = "{\"format\":1,\"serverName\":\"s\",\"preparedUtc\":\"2026-12-11T00:00:00Z\",\"map\":{\"mapFile\":\"m.map.txt\",\"name\":\"m\",\"manifestSha256\":\"" + Hash('a') + "\",\"totalBytes\":1},\"vehicles\":[";
            string vehicle = "{\"id\":\"a.ini\",\"displayName\":\"a\",\"folder\":\"a\",\"manifestSha256\":\"" + Hash('a') + "\",\"totalBytes\":1,\"skins\":[]}";
            string many = head + string.Join(",", Enumerable.Repeat(vehicle, CatalogJson.MaxVehicles + 1)) + "]}";
            Assert.Equal("too many vehicles", Assert.Throws<ContentRejectedException>(() => CatalogJson.Read(Encoding.UTF8.GetBytes(many))).Message);

            string skins = "{\"id\":\"a.ini\",\"displayName\":\"a\",\"folder\":\"a\",\"manifestSha256\":\"" + Hash('a') + "\",\"totalBytes\":1,\"skins\":["
                + string.Join(",", Enumerable.Repeat("\"p.png\"", CatalogJson.MaxSkinsPerVehicle + 1)) + "]}";
            Assert.Equal("too many skins", Assert.Throws<ContentRejectedException>(() => CatalogJson.Read(Encoding.UTF8.GetBytes(head + skins + "]}"))).Message);
        }

        [Theory]
        [InlineData("Pacote/Mapa", "Pacote/Mapa")]
        [InlineData("Pacote\\Mapa", "Pacote/Mapa")]
        [InlineData("sem extensao", "sem extensao")]
        [InlineData("../fora", null)]
        [InlineData("", null)]
        [InlineData(null, null)]
        public void FolderPathsAreNormalized(string? input, string? expected)
        {
            Assert.Equal(expected, ContentPaths.NormalizeFolderPath(input));
        }

        [Fact]
        public void DisplayTextAllowsAccentsButNotHiddenCharacters()
        {
            Assert.True(TextRules.IsDisplayText("Ônibus São Paulo", 96));
            Assert.False(TextRules.IsDisplayText("a\u202e", 96));
            Assert.False(TextRules.IsDisplayText("aaa", 2));
            Assert.False(TextRules.IsDisplayText(null, 96));
        }

        [Fact]
        public void EntriesBuildOnlyTheListedFilesAndFolders()
        {
            using var mods = new TempFolder();
            mods.Write("Onibus.ini", new byte[] { 1 });
            mods.Write("Onibus Sul.ini", new byte[] { 2 });
            mods.Write("Outro.ini", new byte[] { 3 });
            mods.Write("Onibus/modelo.3ds", new byte[] { 4 });
            mods.Write("Onibus/sub/pintura.png", new byte[] { 5 });
            mods.Write("Pacote/Mapa/a.3ds", new byte[] { 6 });
            mods.Write("Pacote/Outro/b.3ds", new byte[] { 7 });

            BuildResult bus = ManifestBuilder.BuildFromEntries(mods.Path, new[] { "Onibus.ini", "Onibus Sul.ini", "Onibus" }, ContentKind.Bus, "Onibus", new MemorySink());
            Assert.Equal(new[] { "Onibus Sul.ini", "Onibus.ini", "Onibus/modelo.3ds", "Onibus/sub/pintura.png" }, bus.Manifest.Files.Select(f => f.Path));

            BuildResult map = ManifestBuilder.BuildFromEntries(mods.Path, new[] { "Pacote\\Mapa" }, ContentKind.Map, "Mapa", new MemorySink());
            Assert.Equal(new[] { "Pacote/Mapa/a.3ds" }, map.Manifest.Files.Select(f => f.Path));
        }

        [Theory]
        [InlineData("../fora")]
        [InlineData("nao-existe")]
        [InlineData("link")]
        [InlineData("link/sub")]
        public void BadEntriesAreRejected(string entry)
        {
            using var mods = new TempFolder();
            using var outside = new TempFolder();
            outside.Write("x.png", new byte[] { 1 });
            outside.Write("sub/x.png", new byte[] { 1 });
            if (entry.StartsWith("link", StringComparison.Ordinal) && !TryCreateJunction(mods.Sub("link"), outside.Path)) return;
            Assert.Throws<ContentRejectedException>(() => ManifestBuilder.BuildFromEntries(mods.Path, new[] { entry }, ContentKind.Bus, "X", new MemorySink()));
            Assert.False(File.Exists(mods.Sub("x.png")));
        }
    }
}
