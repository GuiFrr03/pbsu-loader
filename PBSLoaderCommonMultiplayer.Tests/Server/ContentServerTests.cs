using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Content;
using PBSLoaderCommonMultiplayer.Server.Transport;
using PBSLoaderCommonMultiplayer.Tests.Content;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Server
{
    /// <summary>Pastas de mods de mentira, no formato do jogo, e a config que aponta para elas.</summary>
    internal sealed class FakeMods : IDisposable
    {
        public readonly TempFolder Folder = new();

        public FakeMods()
        {
            Folder.Write("buses/Onibus A.ini", Latin1("; comentário com acento\n[mod]\nname=Ônibus A\npreview=preview.png\nurl=https://autor.example/a\n[config]\nbaseDir=Onibus A\n[folders]\nskins=pinturas\n"));
            Folder.Write("buses/Onibus A Sul.ini", Latin1("[mod]\nname=Sul\u0007\npreview=nao-existe.png\nurl=javascript:alert(1)\n[config]\nbaseDir=Onibus A\n"));
            Folder.Write("buses/Onibus A/preview.png", ContentData.PngHeader(640, 360));
            Folder.Write("buses/Onibus A/modelo.3ds", ContentData.Random(2000, 2));
            Folder.Write("buses/Onibus A/pinturas/p1.png", ContentData.Random(50, 3));
            Folder.Write("buses/Onibus A/pinturas/p2.txt", Latin1("[skin]\nskin001=p1.png\n"));
            Folder.Write("buses/Onibus A/pinturas/leiame.txt", Latin1("[skin]\nskin001=nao-existe.png\n"));
            Folder.Write("buses/Onibus A/pinturas/virus.dll", new byte[] { 1 });
            Folder.Write("buses/Onibus A/plugin.dll", new byte[] { 1 });
            Folder.Write("buses/Onibus B.ini", Latin1("[config]\nbaseDir=Onibus B\n"));
            Folder.Write("buses/Onibus B/modelo.3ds", ContentData.Random(100, 4));
            Folder.Write("buses/Onibus B/skins/b1.png", ContentData.Random(40, 7));
            Folder.Write("buses/Onibus B/skins/notas.txt", Latin1("sem pinturas aqui\n"));
            Folder.Write("buses/Inseguro.ini", Latin1("[config]\nbaseDir=../maps\n"));
            Folder.Write("buses/Sem Pasta.ini", Latin1("[config]\nbaseDir=Nao Existe\n"));
            Folder.Write("maps/Mapa.map.txt", Latin1("[map]\nbaseDir=Pacote/Mapa\nmodelsDir=tiles\n"));
            Folder.Write("maps/Pacote/Mapa/tiles/a.3ds", ContentData.Random(3000, 5));
            Folder.Write("maps/Pacote/Outro/b.3ds", ContentData.Random(10, 6));
            Folder.Write("maps/Quebrado.map.txt", Latin1("[map]\nmodelsDir=x\n"));
        }

        public string Toml(string buses = "\"Onibus A.ini\", \"Onibus A Sul.ini\", \"Onibus B.ini\"", string map = "Mapa", string extra = "") =>
            $"[servidor]\nnome = \"Teste\"\nporta = 7777\n[mapa]\nnome = \"{map}\"\n[conteudo]\npasta_onibus = \"buses\"\npasta_mapas = \"maps\"\nonibus = [{buses}]\n{extra}";

        public ServerConfig Config(string? toml = null)
        {
            ServerConfigLoader.Result result = ServerConfigLoader.Parse(toml ?? Toml(), Folder.Path);
            Assert.Empty(result.Errors);
            return result.Config!;
        }

        public string Prepared => Folder.Sub("conteudo");

        static byte[] Latin1(string text) => System.Text.Encoding.Latin1.GetBytes(text);

        public void Dispose() => Folder.Dispose();
    }

    public class ClassicModIniTests
    {
        [Fact]
        public void SectionsKeysAndCommentsAreRead()
        {
            ClassicModIni ini = ClassicModIni.Parse("chave=sem secao\n; nota\n# outra\n[Config]\r\n baseDir = Pasta X \r\nvazio=\nsem_igual\n[config]\nextra=1\n");
            Assert.Equal("Pasta X", ini.Get("config", "BASEDIR"));
            Assert.Equal("1", ini.Get("CONFIG", "extra"));
            Assert.Null(ini.Get("config", "vazio"));
            Assert.Null(ini.Get("config", "sem_igual"));
            Assert.Null(ini.Get("mod", "name"));
            Assert.Null(ini.Get("", "chave"));
        }

        [Fact]
        public void HugeFilesAreRefused()
        {
            using var folder = new TempFolder();
            string path = folder.Write("grande.ini", new byte[(1 << 20) + 1]);
            Assert.Throws<InvalidDataException>(() => ClassicModIni.Load(path));
        }
    }

    public class ContentConfigTests
    {
        [Fact]
        public void ContentSectionIsRead()
        {
            ServerConfigLoader.Result r = ServerConfigLoader.Parse(
                "[mapa]\nnome = \"M\"\n[conteudo]\npasta_onibus = \"b\"\npasta_mapas = \"C:/abs/maps\"\nonibus = [\" A.ini \", \"B.ini\"]\nurl_base = \"https://cdn.example/pbs/\"", "L:\\base");
            Assert.Empty(r.Errors);
            ContentConfig c = r.Config!.Content;
            Assert.Equal(Path.Combine("L:\\base", "b"), c.BusFolder);
            Assert.Equal("C:/abs/maps", c.MapFolder);
            Assert.Equal(new[] { "A.ini", "B.ini" }, c.Buses);
            Assert.Equal(Path.Combine("L:\\base", "conteudo"), c.PreparedFolder);
            Assert.Equal("https://cdn.example/pbs", c.BaseUrl);
        }

        [Fact]
        public void BaseUrlLongerThanTheCatalogAllowsIsReported()
        {
            string url = "https://cdn.example/" + new string('a', CatalogJson.MaxUrlChars);
            ServerConfigLoader.Result r = ServerConfigLoader.Parse($"[mapa]\nnome = \"M\"\n[conteudo]\nurl_base = \"{url}\"", "L:\\base");
            Assert.Null(r.Config);
            Assert.Contains(r.Errors, e => e.Contains("conteudo.url_base", StringComparison.Ordinal));
        }

        [Fact]
        public void MissingContentSectionMeansNothingToPrepare()
        {
            ServerConfig config = ServerConfigLoader.Parse("[mapa]\nnome = \"M\"", "L:\\base").Config!;
            Assert.Empty(config.Content.Buses);
            Assert.Equal("", config.Content.BusFolder);
            Assert.Null(config.Content.BaseUrl);
        }

        [Theory]
        [InlineData("onibus = \"A.ini\"")]
        [InlineData("onibus = [1, 2]")]
        [InlineData("url_base = \"file:///C:/x\"")]
        [InlineData("url_base = \"cdn.example\"")]
        [InlineData("pasta_onibus = 3")]
        [InlineData("url_base = \"https://cdn.example/a\u200Bb\"")]
        public void BadContentSettingsAreReported(string line)
        {
            ServerConfigLoader.Result r = ServerConfigLoader.Parse("[mapa]\nnome = \"M\"\n[conteudo]\n" + line, "L:\\base");
            Assert.Null(r.Config);
            Assert.Single(r.Errors);
        }
    }

    public class PreparerTests
    {
        [Fact]
        public void PrepareWritesBlocksManifestsAndCatalog()
        {
            using var mods = new FakeMods();
            var log = new MemoryLog();
            var report = new StringWriter();
            PrepareResult result = ContentPreparer.Prepare(mods.Config(), log, report, () => new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc));

            Assert.Empty(result.Errors);
            ContentCatalog catalog = CatalogJson.Read(File.ReadAllBytes(Path.Combine(mods.Prepared, "catalogo.json")));
            Assert.Equal("Mapa.map.txt", catalog.Map.MapFile);
            Assert.Equal(new[] { "Onibus A.ini", "Onibus A Sul.ini", "Onibus B.ini" }, catalog.Vehicles.Select(v => v.Id));

            CatalogVehicle a = catalog.Vehicles[0], sul = catalog.Vehicles[1], b = catalog.Vehicles[2];
            Assert.Equal("Ônibus A", a.DisplayName);
            Assert.Equal("Onibus A/preview.png", a.Preview);
            Assert.Equal("https://autor.example/a", a.AuthorUrl);
            Assert.Equal(new[] { "p2.txt" }, a.Skins);
            Assert.Equal("Onibus A Sul", sul.DisplayName);
            Assert.Null(sul.Preview);
            Assert.Null(sul.AuthorUrl);
            Assert.Equal(a.ManifestSha256, sul.ManifestSha256);
            Assert.Equal("Onibus B", b.DisplayName);
            Assert.Equal(new[] { "b1.png" }, b.Skins);

            ContentManifest busA = ReadManifest(mods, a.ManifestSha256);
            Assert.Contains("Onibus A.ini", busA.Files.Select(f => f.Path));
            Assert.Contains("Onibus A Sul.ini", busA.Files.Select(f => f.Path));
            Assert.DoesNotContain(busA.Files, f => f.Path.EndsWith(".dll", StringComparison.Ordinal));
            Assert.Equal(busA.TotalBytes, a.TotalBytes);
            ContentManifest map = ReadManifest(mods, catalog.Map.ManifestSha256);
            Assert.Equal(new[] { "Mapa.map.txt", "Pacote/Mapa/tiles/a.3ds" }, map.Files.Select(f => f.Path));

            foreach (ManifestChunk chunk in busA.Files.Concat(map.Files).SelectMany(f => f.Chunks))
                Assert.True(File.Exists(Path.Combine(mods.Prepared, "blocos", chunk.Sha256.Substring(0, 2), chunk.Sha256)));
            Assert.Contains("pulado: Onibus A/plugin.dll", report.ToString());
            Assert.Contains(a.ManifestSha256, log.Events.Single(e => e.Operation == "content_prepared").Reason);
        }

        [Fact]
        public void PreparingTwiceRewritesNothingButTheCatalog()
        {
            using var mods = new FakeMods();
            ContentPreparer.Prepare(mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            var before = Directory.EnumerateFiles(Path.Combine(mods.Prepared, "blocos"), "*", SearchOption.AllDirectories)
                .Concat(Directory.EnumerateFiles(Path.Combine(mods.Prepared, "manifestos")))
                .ToDictionary(f => f, File.GetLastWriteTimeUtc);

            PrepareResult again = ContentPreparer.Prepare(mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            Assert.NotNull(again.Catalog);
            foreach ((string file, DateTime written) in before) Assert.Equal(written, File.GetLastWriteTimeUtc(file));
        }

        [Theory]
        [InlineData("\"Onibus A.ini\"", "Nao Existe", "mapa não encontrado")]
        [InlineData("\"Onibus A.ini\"", "Quebrado", "[map] baseDir")]
        [InlineData("\"Nao Existe.ini\"", "Mapa", "ônibus não encontrado: Nao Existe.ini")]
        [InlineData("\"../Onibus A.ini\"", "Mapa", "ônibus não encontrado")]
        [InlineData("\"Inseguro.ini\"", "Mapa", "Inseguro.ini: [config] baseDir")]
        [InlineData("\"Sem Pasta.ini\"", "Mapa", "Sem Pasta.ini: [config] baseDir")]
        [InlineData("", "Mapa", "conteudo.onibus")]
        public void ProblemsAreListedAndNothingIsWritten(string buses, string map, string expected)
        {
            using var mods = new FakeMods();
            PrepareResult result = ContentPreparer.Prepare(mods.Config(mods.Toml(buses, map)), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            Assert.Null(result.Catalog);
            Assert.Contains(result.Errors, e => e.Contains(expected, StringComparison.Ordinal));
            Assert.False(File.Exists(Path.Combine(mods.Prepared, "catalogo.json")));
        }

        [Fact]
        public void MissingFoldersAreReported()
        {
            ServerConfig config = ServerConfigLoader.Parse("[mapa]\nnome = \"M\"", "L:\\base").Config!;
            PrepareResult result = ContentPreparer.Prepare(config, new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            Assert.Equal(3, result.Errors.Count);
        }

        [Fact]
        public void InvalidMapNameBecomesAnError()
        {
            using var mods = new FakeMods();
            mods.Folder.Write("maps/Mapa..map.txt", System.Text.Encoding.Latin1.GetBytes("[map]\nbaseDir=Pacote/Mapa\n"));
            PrepareResult result = ContentPreparer.Prepare(mods.Config(mods.Toml(map: "Mapa.")), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            Assert.Null(result.Catalog);
            Assert.Contains("invalid item name", result.Errors);
        }

        [Fact]
        public void UnreadableIniBecomesAnError()
        {
            using var mods = new FakeMods();
            mods.Folder.Write("buses/Onibus B.ini", new byte[(1 << 20) + 1]);
            PrepareResult result = ContentPreparer.Prepare(mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            Assert.Null(result.Catalog);
            Assert.Single(result.Errors);
        }

        [Fact]
        public void MapFolderThroughALinkIsRefused()
        {
            using var mods = new FakeMods();
            using var outside = new TempFolder();
            outside.Write("Mapa/segredo.txt", new byte[] { 1 });
            Directory.Delete(mods.Folder.Sub("maps/Pacote"), true);
            if (!ContentData.TryCreateJunction(mods.Folder.Sub("maps/Pacote"), outside.Path)) return;
            PrepareResult result = ContentPreparer.Prepare(mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            Assert.Null(result.Catalog);
            Assert.Contains(result.Errors, e => e.Contains("link", StringComparison.Ordinal));
        }

        [Fact]
        public async Task CatalogCanBeReplacedWhileItIsBeingRead()
        {
            using var mods = new FakeMods();
            ContentPreparer.Prepare(mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            var reader = new FileStream(Path.Combine(mods.Prepared, "catalogo.json"), FileMode.Open, FileAccess.Read, FileShare.Read);
            Task release = Task.Delay(300).ContinueWith(_ => reader.Dispose());
            PrepareResult again = ContentPreparer.Prepare(mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            await release;
            Assert.Empty(again.Errors);
        }

        static ContentManifest ReadManifest(FakeMods mods, string sha) =>
            ManifestJson.Read(File.ReadAllBytes(Path.Combine(mods.Prepared, "manifestos", sha + ".json")));
    }

    public class ContentHttpTests
    {
        static async Task<(FakeMods Mods, ContentHttpHost Host, HttpClient Client)> StartAsync(HttpLimits? limits = null)
        {
            var mods = new FakeMods();
            ContentPreparer.Prepare(mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            ContentHttpHost host = await ContentHttpHost.StartAsync(mods.Prepared, new CatalogSnapshot(mods.Prepared), 0, limits ?? HttpLimits.Default);
            return (mods, host, new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{host.Port}"), Timeout = TimeSpan.FromSeconds(5) });
        }

        [Fact]
        public async Task ContentIsServedWithTheRightCaching()
        {
            (FakeMods mods, ContentHttpHost host, HttpClient client) = await StartAsync();
            await using (host)
            using (mods)
            using (client)
            {
                HttpResponseMessage catalogResponse = await client.GetAsync("/catalogo.json");
                Assert.Equal(HttpStatusCode.OK, catalogResponse.StatusCode);
                Assert.True(catalogResponse.Headers.CacheControl!.NoCache);
                ContentCatalog catalog = CatalogJson.Read(await catalogResponse.Content.ReadAsByteArrayAsync());

                HttpResponseMessage manifestResponse = await client.GetAsync($"/manifestos/{catalog.Map.ManifestSha256}.json");
                Assert.Equal(HttpStatusCode.OK, manifestResponse.StatusCode);
                Assert.Contains("immutable", manifestResponse.Headers.CacheControl!.ToString());
                ContentManifest map = ManifestJson.Read(await manifestResponse.Content.ReadAsByteArrayAsync());

                ManifestChunk chunk = map.Files[1].Chunks[0];
                byte[] stored = await client.GetByteArrayAsync($"/blocos/{chunk.Sha256.Substring(0, 2)}/{chunk.Sha256}");
                Assert.Equal(chunk.Size, ChunkCodec.Decode(stored, chunk).Length);

                var head = new HttpRequestMessage(HttpMethod.Head, $"/blocos/{chunk.Sha256.Substring(0, 2)}/{chunk.Sha256}");
                HttpResponseMessage headResponse = await client.SendAsync(head);
                Assert.Equal(chunk.StoredSize, headResponse.Content.Headers.ContentLength);
                Assert.Empty(await headResponse.Content.ReadAsByteArrayAsync());
                Assert.Equal(4, host.Stats.Requests);
            }
        }

        [Theory]
        [InlineData("/servidor.toml")]
        [InlineData("/conteudo/catalogo.json")]
        [InlineData("/blocos/..%2Fcatalogo.json")]
        [InlineData("/manifestos/..%2F..%2Fservidor.toml.json")]
        [InlineData("/manifestos/ABCDEF.json")]
        [InlineData("/blocos/aa/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
        [InlineData("/blocos/bb/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
        [InlineData("/blocos/aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
        [InlineData("/")]
        public async Task AnythingElseIsNotFound(string path)
        {
            (FakeMods mods, ContentHttpHost host, HttpClient client) = await StartAsync();
            await using (host)
            using (mods)
            using (client)
            {
                Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
                Assert.Equal(1, host.Stats.NotFound);
            }
        }

        [Fact]
        public async Task OnlyGetAndHeadAreAllowed()
        {
            (FakeMods mods, ContentHttpHost host, HttpClient client) = await StartAsync();
            await using (host)
            using (mods)
            using (client)
            {
                Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.PostAsync("/catalogo.json", new StringContent(""))).StatusCode);
                Assert.Equal(HttpStatusCode.MethodNotAllowed, (await client.DeleteAsync("/catalogo.json")).StatusCode);
            }
        }

        [Fact]
        public async Task IdleConnectionsFromOneAddressCannotTakeEverySlot()
        {
            (FakeMods mods, ContentHttpHost host, HttpClient client) = await StartAsync(new HttpLimits(200, 400, 8, 256, 2));
            await using (host)
            using (mods)
            using (client)
            {
                using var first = new System.Net.Sockets.TcpClient();
                using var second = new System.Net.Sockets.TcpClient();
                await first.ConnectAsync(IPAddress.Loopback, host.Port);
                await second.ConnectAsync(IPAddress.Loopback, host.Port);
                await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("/catalogo.json"));
                Assert.True(host.Stats.RefusedConnections >= 1);

                first.Close();
                second.Close();
                for (int i = 0; i < 50 && (await TryGetAsync(client)) != HttpStatusCode.OK; i++) await Task.Delay(20);
                Assert.Equal(HttpStatusCode.OK, await TryGetAsync(client));
            }
        }

        static async Task<HttpStatusCode?> TryGetAsync(HttpClient client)
        {
            try
            {
                return (await client.GetAsync("/catalogo.json")).StatusCode;
            }
            catch (HttpRequestException)
            {
                return null;
            }
        }

        [Fact]
        public async Task TooManyRequestsFromOneAddressAreThrottled()
        {
            (FakeMods mods, ContentHttpHost host, HttpClient client) = await StartAsync(new HttpLimits(1, 3, 8, 16, 16));
            await using (host)
            using (mods)
            using (client)
            {
                var codes = new System.Collections.Generic.List<HttpStatusCode>();
                for (int i = 0; i < 6; i++) codes.Add((await client.GetAsync("/catalogo.json")).StatusCode);
                Assert.Equal(3, codes.Count(c => c == HttpStatusCode.OK));
                Assert.Contains(HttpStatusCode.TooManyRequests, codes);
                Assert.True(host.Stats.Throttled >= 3);
                Assert.Contains("429", host.Stats.ToString());
            }
        }
    }
}
