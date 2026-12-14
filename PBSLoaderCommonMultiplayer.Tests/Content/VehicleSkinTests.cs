using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Server.Content;
using PBSLoaderCommonMultiplayer.Server.Transport;
using PBSLoaderCommonMultiplayer.Tests.Server;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Content
{
    public sealed class VehicleSkinTests : IAsyncLifetime
    {
        readonly FakeMods _mods = new();
        readonly TempFolder _client = new();
        ContentHttpHost? _host;
        CatalogSnapshot? _catalog;

        public async Task InitializeAsync()
        {
            // Adiciona uma pintura .txt com dois slots (UTF-8/Latin-1) e uma pintura com imagem grande demais (bomba de dimensão).
            _mods.Folder.Write("buses/Onibus A/skins/Empresa.txt",
                Encoding.Latin1.GetBytes("[skin]\nskin001=Metrópole.png\nskin002=Placa.png\nskin003=\n"));
            _mods.Folder.Write("buses/Onibus A/skins/Metrópole.png", ContentData.PngHeader(1024, 512, 400, seed: 11));
            _mods.Folder.Write("buses/Onibus A/skins/Placa.png", ContentData.PngHeader(512, 256, 300, seed: 12));
            _mods.Folder.Write("buses/Onibus A/skins/Bomba.txt",
                Encoding.UTF8.GetBytes("[skin]\nskin001=Bomba.png\n"));
            _mods.Folder.Write("buses/Onibus A/skins/Bomba.png", ContentData.PngHeader(20000, 20000, 300, seed: 13));

            // Pintura 8K de articulado (ex.: 8192×4500) e pintura mista (um slot válido + um slot bomba).
            _mods.Folder.Write("buses/Onibus A/skins/Articulado8K.txt",
                Encoding.UTF8.GetBytes("[skin]\nskin001=Articulado8K.png\nskin002=Placa.png\n"));
            _mods.Folder.Write("buses/Onibus A/skins/Articulado8K.png", ContentData.PngHeader(8192, 4500, 400, seed: 15));
            _mods.Folder.Write("buses/Onibus A/skins/Mista.txt",
                Encoding.UTF8.GetBytes("[skin]\nskin001=Metrópole.png\nskin002=Bomba.png\n"));

            // Ônibus com pasta de pintura customizada ([folders] skins=Pinturas) e imagem solta no Onibus B.
            _mods.Folder.Write("buses/Onibus B/skins/solta.png", ContentData.PngHeader(256, 256, 300, seed: 14));

            ContentPreparer.Prepare(_mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            _catalog = new CatalogSnapshot(_mods.Prepared);
            _host = await ContentHttpHost.StartAsync(_mods.Prepared, _catalog, 0, HttpLimits.Default);
        }

        public async Task DisposeAsync()
        {
            await _host!.DisposeAsync();
            _mods.Dispose();
            _client.Dispose();
        }

        (ContentClient Client, ScriptedHandler Handler) Client()
        {
            var handler = new ScriptedHandler(ContentClient.CreateHandler(IPAddress.Loopback));
            return (new ContentClient(new Uri($"http://127.0.0.1:{_host!.Port}"), handler, _ => TimeSpan.Zero), handler);
        }

        async Task<CatalogVehicle> Vehicle(ContentClient client, string id) =>
            (await client.GetCatalogAsync(_catalog!.Current!.Digest, CancellationToken.None)).Vehicles.Single(v => v.Id == id);

        string Cache => _client.Sub("pinturas");

        string Staging => _client.Sub("pinturas/.preparo");

        [Fact]
        public async Task FindLocalResolvesTxtSlotsCustomFoldersAndLooseImages()
        {
            (ContentClient client, _) = Client();
            using (client)
            {
                CatalogVehicle busA = await Vehicle(client, "Onibus A.ini");
                string busesRoot = Path.Combine(_mods.Folder.Path, "buses");
                Dictionary<string, string>? local = VehicleSkin.FindLocal(busesRoot, busA, "Empresa.txt");
                Assert.NotNull(local);
                Assert.Equal(2, local!.Count);
                Assert.EndsWith("Metrópole.png", local["skin001"]);
                Assert.EndsWith("Placa.png", local["skin002"]);

                // Pintura solta sem .txt
                CatalogVehicle busB = await Vehicle(client, "Onibus B.ini");
                Dictionary<string, string>? loose = VehicleSkin.FindLocal(busesRoot, busB, "solta.png");
                Assert.NotNull(loose);
                Assert.Single(loose!);
                Assert.EndsWith("solta.png", loose["skin001"]);

                // Nome inválido ou inexistente devolve null
                Assert.Null(VehicleSkin.FindLocal(busesRoot, busA, "../Onibus A.ini"));
                Assert.Null(VehicleSkin.FindLocal(busesRoot, busA, "inexistente.txt"));
            }
        }

        [Fact]
        public void FindLocalRespectsCustomIniSkinsFolder()
        {
            using var folder = new TempFolder();
            folder.Write("Custom.ini", Encoding.UTF8.GetBytes("[config]\nbaseDir=CustomBus\n[folders]\nskins=textures/skins\n"));
            folder.Write("CustomBus/textures/skins/Linha1.txt", Encoding.UTF8.GetBytes("[skin]\nskin001=pintura.png\n"));
            folder.Write("CustomBus/textures/skins/pintura.png", ContentData.PngHeader(128, 128, 250, seed: 21));
            var vehicle = new CatalogVehicle("Custom.ini", "Custom", "CustomBus", ContentData.Hash('a'), 100, null, null, new[] { "Linha1.txt" });

            Dictionary<string, string>? found = VehicleSkin.FindLocal(folder.Path, vehicle, "Linha1.txt");
            Assert.NotNull(found);
            Assert.EndsWith("pintura.png", found!["skin001"]);
        }

        [Fact]
        public async Task GetAsyncDownloadsOnlySkinFilesVerifiesAndCaches()
        {
            (ContentClient client, ScriptedHandler handler) = Client();
            using (client)
            {
                CatalogVehicle busA = await Vehicle(client, "Onibus A.ini");
                Dictionary<string, string>? fetched = await VehicleSkin.GetAsync(client, busA, "Empresa.txt", Cache, Staging, CancellationToken.None);
                Assert.NotNull(fetched);
                Assert.Equal(2, fetched!.Count);
                Assert.Equal(File.ReadAllBytes(Path.Combine(_mods.Folder.Path, "buses/Onibus A/skins/Metrópole.png")),
                    File.ReadAllBytes(fetched["skin001"]));
                Assert.Equal(File.ReadAllBytes(Path.Combine(_mods.Folder.Path, "buses/Onibus A/skins/Placa.png")),
                    File.ReadAllBytes(fetched["skin002"]));
                int chunkRequests = handler.Requests.Count(r => r.AbsolutePath.Contains("/blocos/"));
                Assert.True(chunkRequests >= 2);

                // Segunda chamada reutiliza cache sem baixar os PNGs de novo (só o manifesto + .txt ou 0 imagens).
                Dictionary<string, string>? cached = await VehicleSkin.GetAsync(client, busA, "Empresa.txt", Cache, Staging, CancellationToken.None);
                Assert.Equal(fetched["skin001"], cached!["skin001"]);
                Assert.Equal(fetched["skin002"], cached["skin002"]);

                // Imagem solta sem .txt também funciona via manifesto.
                CatalogVehicle busB = await Vehicle(client, "Onibus B.ini");
                Dictionary<string, string>? loose = await VehicleSkin.GetAsync(client, busB, "solta.png", Cache, Staging, CancellationToken.None);
                Assert.NotNull(loose);
                Assert.Single(loose!);
            }
        }

        [Fact]
        public async Task GetAsyncRejectsOversizedDimensionsAndIgnoresMissingSkin()
        {
            (ContentClient client, _) = Client();
            using (client)
            {
                CatalogVehicle busA = await Vehicle(client, "Onibus A.ini");
                await Assert.ThrowsAsync<ContentRejectedException>(() =>
                    VehicleSkin.GetAsync(client, busA, "Bomba.txt", Cache, Staging, CancellationToken.None));

                // Pinturas 8K de articulados (até 16384px) são aceitas; slot inválido isolado não aborta os demais.
                Dictionary<string, string>? wide = await VehicleSkin.GetAsync(client, busA, "Articulado8K.txt", Cache, Staging, CancellationToken.None);
                Assert.NotNull(wide);
                Assert.Equal(2, wide!.Count);
                Assert.True(VehicleSkin.HasAcceptableSize(ContentData.PngHeader(8192, 4500, 400, seed: 15)));
                Assert.False(VehicleSkin.HasAcceptableSize(ContentData.PngHeader(16385, 4096, 400, seed: 16)));

                Dictionary<string, string>? mixed = await VehicleSkin.GetAsync(client, busA, "Mista.txt", Cache, Staging, CancellationToken.None);
                Assert.NotNull(mixed);
                Assert.Single(mixed!);
                Assert.True(mixed!.ContainsKey("skin001"));

                Assert.Null(await VehicleSkin.GetAsync(client, busA, "nao_existe.txt", Cache, Staging, CancellationToken.None));
                Assert.Null(await VehicleSkin.GetAsync(client, busA, "../traversal.txt", Cache, Staging, CancellationToken.None));
            }
        }
    }
}
