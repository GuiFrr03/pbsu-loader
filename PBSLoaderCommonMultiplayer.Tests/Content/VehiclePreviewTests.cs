using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Server.Content;
using PBSLoaderCommonMultiplayer.Server.Transport;
using PBSLoaderCommonMultiplayer.Tests.Server;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Content
{
    public sealed class VehiclePreviewTests : IAsyncLifetime
    {
        readonly FakeMods _mods = new();
        readonly TempFolder _client = new();
        ContentHttpHost? _host;
        CatalogSnapshot? _catalog;

        public async Task InitializeAsync()
        {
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

        async Task<CatalogVehicle> BusA(ContentClient client) =>
            (await client.GetCatalogAsync(_catalog!.Current!.Digest, CancellationToken.None)).Vehicles.Single(v => v.Id == "Onibus A.ini");

        string Cache => _client.Sub("previas");

        string Staging => _client.Sub("previas/.preparo");

        [Fact]
        public async Task PreviewIsDownloadedAloneVerifiedAndCached()
        {
            (ContentClient client, ScriptedHandler handler) = Client();
            using (client)
            {
                CatalogVehicle bus = await BusA(client);
                string? path = await VehiclePreview.GetAsync(client, bus, Cache, Staging, CancellationToken.None);
                Assert.NotNull(path);
                Assert.Equal(File.ReadAllBytes(Path.Combine(_mods.Folder.Path, "buses", bus.Preview!)), File.ReadAllBytes(path!));
                Assert.Equal(ContentHash.OfFile(path!) + ".png", Path.GetFileName(path));
                Assert.Empty(Directory.Exists(Staging) ? Directory.GetFiles(Staging) : Array.Empty<string>());
                int chunkRequests = handler.Requests.Count(r => r.AbsolutePath.Contains("/blocos/"));
                Assert.True(chunkRequests >= 1);

                Assert.Equal(path, await VehiclePreview.GetAsync(client, bus, Cache, Staging, CancellationToken.None));
                Assert.Equal(chunkRequests, handler.Requests.Count(r => r.AbsolutePath.Contains("/blocos/")));
            }
        }

        [Fact]
        public async Task PreviewsCanBeFetchedAtTheSameTime()
        {
            (ContentClient client, _) = Client();
            using (client)
            {
                CatalogVehicle bus = await BusA(client);
                string?[] paths = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
                    VehiclePreview.GetAsync(client, bus, Cache, Staging, CancellationToken.None)));
                Assert.All(paths, p => Assert.Equal(paths[0], p));
                Assert.Empty(Directory.Exists(Staging) ? Directory.GetFileSystemEntries(Staging) : Array.Empty<string>());
            }
        }

        [Fact]
        public async Task DamagedCacheHeldOpenElsewhereIsNotReturned()
        {
            (ContentClient client, _) = Client();
            using (client)
            {
                CatalogVehicle bus = await BusA(client);
                string path = (await VehiclePreview.GetAsync(client, bus, Cache, Staging, CancellationToken.None))!;
                File.WriteAllBytes(path, new byte[] { 1 });
                using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    await Assert.ThrowsAnyAsync<Exception>(() => VehiclePreview.GetAsync(client, bus, Cache, Staging, CancellationToken.None));
                }
                Assert.Single(Directory.GetFiles(Cache));
            }
        }

        [Fact]
        public async Task DamagedCacheIsReplaced()
        {
            (ContentClient client, _) = Client();
            using (client)
            {
                CatalogVehicle bus = await BusA(client);
                string path = (await VehiclePreview.GetAsync(client, bus, Cache, Staging, CancellationToken.None))!;
                File.WriteAllBytes(path, new byte[] { 1 });
                Assert.Equal(path, await VehiclePreview.GetAsync(client, bus, Cache, Staging, CancellationToken.None));
                Assert.Equal(ContentHash.OfFile(path) + ".png", Path.GetFileName(path));
            }
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Onibus A/preview.bmp")]
        public async Task NoImagePreviewGivesNull(string? preview)
        {
            (ContentClient client, ScriptedHandler handler) = Client();
            using (client)
            {
                CatalogVehicle bus = await BusA(client) with { Preview = preview };
                handler.Requests.Clear();
                Assert.Null(await VehiclePreview.GetAsync(client, bus, Cache, Staging, CancellationToken.None));
                Assert.Empty(handler.Requests);
            }
        }

        [Fact]
        public async Task PreviewMissingFromTheManifestIsRejected()
        {
            (ContentClient client, _) = Client();
            using (client)
            {
                CatalogVehicle bus = await BusA(client) with { Preview = "Onibus A/outra.png" };
                await Assert.ThrowsAsync<ContentRejectedException>(() => VehiclePreview.GetAsync(client, bus, Cache, Staging, CancellationToken.None));
            }
        }

        [Fact]
        public async Task OversizedPreviewIsRejectedBeforeDownloading()
        {
            _mods.Folder.Write("buses/Onibus A/grande.png", ContentData.Random((int)VehiclePreview.MaxBytes + 1, 3));
            ContentPreparer.Prepare(_mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            (ContentClient client, ScriptedHandler handler) = Client();
            using (client)
            {
                CatalogVehicle bus = await BusA(client) with { Preview = "Onibus A/grande.png" };
                handler.Requests.Clear();
                await Assert.ThrowsAsync<ContentRejectedException>(() => VehiclePreview.GetAsync(client, bus, Cache, Staging, CancellationToken.None));
                Assert.DoesNotContain(handler.Requests, r => r.AbsolutePath.Contains("/blocos/"));
            }
        }
    }
}
