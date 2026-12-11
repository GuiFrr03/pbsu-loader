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

        [Fact]
        public async Task PreviewDeclaringHugeDimensionsIsRejectedAndNotCached()
        {
            _mods.Folder.Write("buses/Onibus A/bomba.png", ContentData.PngHeader(20000, 20000, seed: 4));
            ContentPreparer.Prepare(_mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            (ContentClient client, _) = Client();
            using (client)
            {
                CatalogVehicle bus = await BusA(client) with { Preview = "Onibus A/bomba.png" };
                await Assert.ThrowsAsync<ContentRejectedException>(() => VehiclePreview.GetAsync(client, bus, Cache, Staging, CancellationToken.None));
                Assert.Empty(Directory.Exists(Cache) ? Directory.GetFiles(Cache) : Array.Empty<string>());
            }
        }

        [Theory]
        [InlineData(640u, 360u, true)]
        [InlineData(4096u, 4096u, true)]
        [InlineData(4097u, 10u, false)]
        [InlineData(10u, 4097u, false)]
        [InlineData(0u, 10u, false)]
        [InlineData(uint.MaxValue, 10u, false)]
        public void PngSizeIsReadFromTheHeader(uint width, uint height, bool accepted)
        {
            Assert.Equal(accepted, VehiclePreview.HasAcceptableSize(ContentData.PngHeader(width, height)));
        }

        [Fact]
        public void PngWithoutIhdrIsNotRead()
        {
            byte[] png = ContentData.PngHeader(10, 10);
            png[12] = (byte)'X';
            Assert.False(VehiclePreview.TryReadSize(png, out _, out _));
            Assert.False(VehiclePreview.TryReadSize(png.AsSpan(0, 20), out _, out _));
        }

        static byte[] Jpeg(params byte[][] segments)
        {
            var bytes = new System.Collections.Generic.List<byte> { 0xFF, 0xD8 };
            foreach (byte[] segment in segments) bytes.AddRange(segment);
            return bytes.ToArray();
        }

        static byte[] Segment(byte marker, params byte[] body) =>
            new byte[] { 0xFF, marker, (byte)((body.Length + 2) >> 8), (byte)(body.Length + 2) }.Concat(body).ToArray();

        static byte[] Frame(byte marker, int width, int height) =>
            Segment(marker, 8, (byte)(height >> 8), (byte)height, (byte)(width >> 8), (byte)width, 3, 0, 0, 0);

        [Fact]
        public void JpegSizeIsReadFromTheFrameAfterOtherSegments()
        {
            byte[] jpeg = Jpeg(Segment(0xE0, new byte[14]), Segment(0xC4, new byte[20]), new byte[] { 0xFF, 0xFF, 0xD0 }, Frame(0xC2, 1280, 720));
            Assert.True(VehiclePreview.TryReadSize(jpeg, out int width, out int height));
            Assert.Equal((1280, 720), (width, height));
            Assert.True(VehiclePreview.HasAcceptableSize(jpeg));
            Assert.False(VehiclePreview.HasAcceptableSize(Jpeg(Frame(0xC0, 5000, 100))));
        }

        public static TheoryData<byte[]> UnreadableImages() => new()
        {
            Array.Empty<byte>(),
            new byte[] { 1, 2, 3, 4 },
            Jpeg(Segment(0xDA, new byte[4]), Frame(0xC0, 10, 10)),
            Jpeg(new byte[] { 0xFF, 0xD9, 0, 0 }),
            Jpeg(new byte[] { 0x12, 0x34, 0, 0 }),
            Jpeg(new byte[] { 0xFF, 0xE0, 0, 1 }),
            Jpeg(new byte[] { 0xFF, 0xC0, 0, 5, 8, 0, 10 }),
            Jpeg(Segment(0xE0, new byte[40]).Take(10).ToArray()),
        };

        [Theory]
        [MemberData(nameof(UnreadableImages))]
        public void UnreadableHeadersAreNotAccepted(byte[] image)
        {
            Assert.False(VehiclePreview.TryReadSize(image, out _, out _));
            Assert.False(VehiclePreview.HasAcceptableSize(image));
        }
    }
}
