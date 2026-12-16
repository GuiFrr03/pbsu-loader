using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Server.Content;
using PBSLoaderCommonMultiplayer.Server.Transport;
using PBSLoaderCommonMultiplayer.Tests.Server;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Content
{
    internal sealed class ScriptedHandler : DelegatingHandler
    {
        public readonly List<Uri> Requests = new();
        public Func<HttpRequestMessage, HttpResponseMessage?> Override = _ => null;

        public ScriptedHandler(HttpMessageHandler inner) : base(inner)
        {
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests) Requests.Add(request.RequestUri!);
            HttpResponseMessage? replaced = Override(request);
            return replaced != null ? Task.FromResult(replaced) : base.SendAsync(request, cancellationToken);
        }
    }

    public sealed class ContentClientTests : IAsyncLifetime
    {
        readonly FakeMods _mods = new();
        ContentHttpHost? _host;
        CatalogSnapshot? _catalog;
        readonly TempFolder _client = new();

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

        Uri ServerUri => new($"http://127.0.0.1:{_host!.Port}");

        (ContentClient Client, ScriptedHandler Handler) Client()
        {
            var handler = new ScriptedHandler(ContentClient.CreateHandler(IPAddress.Loopback));
            return (new ContentClient(ServerUri, handler, _ => TimeSpan.Zero), handler);
        }

        [Fact]
        public async Task ABusIsDownloadedInstalledAndThenUpToDate()
        {
            (ContentClient client, ScriptedHandler handler) = Client();
            using (client)
            {
                ContentCatalog catalog = await client.GetCatalogAsync(_catalog!.Current!.Digest, CancellationToken.None);
                CatalogVehicle bus = catalog.Vehicles.Single(v => v.Id == "Onibus A.ini");
                string server = ContentRoots.ServerFolder("127.0.0.1", _host!.Port);
                string root = ContentRoots.ItemRoot(_client.Path, server, ContentKind.Bus, bus.Folder);
                var staging = new ChunkStaging(ContentRoots.Staging(_client.Path, server, bus.ManifestSha256));
                var index = new LocalContentIndex(Array.Empty<string>(), _client.Sub("indice.json"));

                ItemPlan plan = await ItemDownload.PlanAsync(client, bus.ManifestSha256, ContentKind.Bus, root, index, staging, CancellationToken.None);
                Assert.False(plan.UpToDate);
                Assert.True(plan.BytesNeeded > plan.BytesToWrite);
                long progress = 0;
                InstallReport report = await ItemDownload.RunAsync(client, plan, root, staging, new InstallOrigin("Teste", bus.ManifestSha256, DateTime.UtcNow),
                    ItemDownload.FreeBytes(root), new SyncProgress(b => Interlocked.Add(ref progress, b)), CancellationToken.None);

                Assert.Equal(plan.Fetch.BytesToDownload, progress);
                Assert.Equal(plan.Manifest.Files.Count, report.Written);
                Assert.Equal(File.ReadAllBytes(_mods.Folder.Sub("buses/Onibus A/modelo.3ds")), File.ReadAllBytes(Path.Combine(root, "Onibus A", "modelo.3ds")));
                Assert.True(File.Exists(Path.Combine(root, "Onibus A.ini")));
                Assert.False(Directory.Exists(ContentRoots.Staging(_client.Path, server, bus.ManifestSha256)));
                Assert.Contains(handler.Requests, u => u.AbsolutePath.StartsWith("/blocos/", StringComparison.Ordinal));

                ItemPlan again = await ItemDownload.PlanAsync(client, bus.ManifestSha256, ContentKind.Bus, root, index, staging, CancellationToken.None);
                Assert.True(again.UpToDate);
                await Assert.ThrowsAsync<ContentRejectedException>(() =>
                    ItemDownload.PlanAsync(client, catalog.Map.ManifestSha256, ContentKind.Bus, root, index, staging, CancellationToken.None));
            }
        }

        [Fact]
        public async Task APlayerFolderInTheWayIsRefusedBeforeDownloading()
        {
            (ContentClient client, ScriptedHandler handler) = Client();
            using (client)
            {
                ContentCatalog catalog = await client.GetCatalogAsync(_catalog!.Current!.Digest, CancellationToken.None);
                CatalogVehicle bus = catalog.Vehicles.Single(v => v.Id == "Onibus A.ini");
                string server = ContentRoots.ServerFolder("127.0.0.1", _host!.Port);
                string root = ContentRoots.ItemRoot(_client.Path, server, ContentKind.Bus, bus.Folder);
                var staging = new ChunkStaging(ContentRoots.Staging(_client.Path, server, bus.ManifestSha256));
                var index = new LocalContentIndex(Array.Empty<string>(), _client.Sub("indice.json"));
                ItemPlan plan = await ItemDownload.PlanAsync(client, bus.ManifestSha256, ContentKind.Bus, root, index, staging, CancellationToken.None);
                Directory.CreateDirectory(root);
                File.WriteAllBytes(Path.Combine(root, "do-jogador.txt"), new byte[] { 1 });
                handler.Requests.Clear();

                await Assert.ThrowsAsync<ContentRejectedException>(() => ItemDownload.RunAsync(client, plan, root, staging,
                    new InstallOrigin("Teste", bus.ManifestSha256, DateTime.UtcNow), long.MaxValue, null, CancellationToken.None));
                Assert.Empty(handler.Requests);
                Assert.True(File.Exists(Path.Combine(root, "do-jogador.txt")));
            }
        }

        [Fact]
        public async Task ACatalogThatDoesNotMatchTheAnnouncedDigestIsRefused()
        {
            (ContentClient client, _) = Client();
            using (client)
            {
                await Assert.ThrowsAsync<ContentIntegrityException>(() => client.GetCatalogAsync(new byte[32], CancellationToken.None));
            }
        }

        [Fact]
        public async Task BusyAnswersAreRetriedAndRefusalsAreNot()
        {
            (ContentClient client, ScriptedHandler handler) = Client();
            using (client)
            {
                int busy = 2;
                handler.Override = _ => Interlocked.Decrement(ref busy) >= 0 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : null;
                await client.GetCatalogAsync(_catalog!.Current!.Digest, CancellationToken.None);
                Assert.Equal(3, handler.Requests.Count);

                handler.Requests.Clear();
                handler.Override = _ => new HttpResponseMessage((HttpStatusCode)429);
                await Assert.ThrowsAsync<HttpRequestException>(() => client.GetCatalogAsync(_catalog.Current.Digest, CancellationToken.None));
                Assert.Equal(ContentClient.MaxAttempts, handler.Requests.Count);

                handler.Requests.Clear();
                handler.Override = _ => null;
                await Assert.ThrowsAsync<ContentRejectedException>(() => client.GetManifestAsync(new string('a', 64), CancellationToken.None));
                Assert.Single(handler.Requests);
                await Assert.ThrowsAsync<ContentRejectedException>(() => client.GetManifestAsync("nao-e-hash", CancellationToken.None));
            }
        }

        [Fact]
        public async Task ResponsesLargerThanExpectedAreRefused()
        {
            (ContentClient client, ScriptedHandler handler) = Client();
            using (client)
            {
                ContentCatalog catalog = await client.GetCatalogAsync(_catalog!.Current!.Digest, CancellationToken.None);
                ContentManifest manifest = await client.GetManifestAsync(catalog.Vehicles[0].ManifestSha256, CancellationToken.None);
                ManifestChunk chunk = manifest.Files.SelectMany(f => f.Chunks).First();
                var staging = new ChunkStaging(_client.Sub("preparo"));

                handler.Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[chunk.StoredSize + 1]) };
                await Assert.ThrowsAsync<ContentRejectedException>(() => client.DownloadChunksAsync(new[] { chunk }, staging, null, CancellationToken.None));

                handler.Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(new byte[chunk.StoredSize + 10])) };
                await Assert.ThrowsAsync<ContentRejectedException>(() => client.DownloadChunksAsync(new[] { chunk }, staging, null, CancellationToken.None));

                handler.Requests.Clear();
                handler.Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[chunk.StoredSize]) };
                await Assert.ThrowsAsync<ContentIntegrityException>(() => client.DownloadChunksAsync(new[] { chunk }, staging, null, CancellationToken.None));
                Assert.Equal(ContentClient.MaxAttempts, handler.Requests.Count);
                Assert.False(staging.Has(chunk));
            }
        }

        [Fact]
        public async Task ManifestsAndChunksComeFromTheCatalogBaseUrl()
        {
            string toml = _mods.Toml(extra: "url_base = \"https://cdn.example/pbs\"\n");
            ContentPreparer.Prepare(_mods.Config(toml), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            var catalog = new CatalogSnapshot(_mods.Prepared);
            (ContentClient client, ScriptedHandler handler) = Client();
            using (client)
            {
                handler.Override = r => r.RequestUri!.Host == "cdn.example" ? new HttpResponseMessage(HttpStatusCode.NotFound) : null;
                ContentCatalog read = await client.GetCatalogAsync(catalog.Current!.Digest, CancellationToken.None);
                await Assert.ThrowsAsync<ContentRejectedException>(() => client.GetManifestAsync(read.Vehicles[0].ManifestSha256, CancellationToken.None));
                Assert.Equal("https://cdn.example/pbs/manifestos/" + read.Vehicles[0].ManifestSha256 + ".json", handler.Requests.Last().AbsoluteUri);
            }
        }

        [Fact]
        public async Task NotEnoughSpaceStopsBeforeDownloading()
        {
            (ContentClient client, ScriptedHandler handler) = Client();
            using (client)
            {
                ContentCatalog catalog = await client.GetCatalogAsync(_catalog!.Current!.Digest, CancellationToken.None);
                string root = _client.Sub("onibus");
                var staging = new ChunkStaging(_client.Sub("preparo"));
                ItemPlan plan = await ItemDownload.PlanAsync(client, catalog.Map.ManifestSha256, ContentKind.Map, root,
                    new LocalContentIndex(Array.Empty<string>(), _client.Sub("indice.json")), staging, CancellationToken.None);
                handler.Requests.Clear();
                await Assert.ThrowsAsync<ContentRejectedException>(() => ItemDownload.RunAsync(client, plan, root, staging,
                    new InstallOrigin("Teste", plan.ManifestSha256, DateTime.UtcNow), plan.BytesNeeded - 1, null, CancellationToken.None));
                Assert.Empty(handler.Requests);
                Assert.False(Directory.Exists(root));
            }
        }

        [Fact]
        public async Task APublicServerCannotSendTheClientToTheLocalNetwork()
        {
            await Assert.ThrowsAsync<ContentRejectedException>(async () =>
                await ContentClient.ConnectAllowedAsync(new DnsEndPoint("127.0.0.1", _host!.Port), IPAddress.Parse("8.8.8.8"), CancellationToken.None));
            await using Stream stream = await ContentClient.ConnectAllowedAsync(new DnsEndPoint("localhost", _host!.Port), IPAddress.Loopback, CancellationToken.None);
            Assert.True(stream.CanRead);
        }

        [Fact]
        public async Task AnAddressRefusedByThePolicyIsNotRetried()
        {
            var handler = new ScriptedHandler(ContentClient.CreateHandler(IPAddress.Parse("8.8.8.8")));
            using var client = new ContentClient(ServerUri, handler, _ => TimeSpan.Zero);
            await Assert.ThrowsAsync<ContentRejectedException>(() => client.GetCatalogAsync(_catalog!.Current!.Digest, CancellationToken.None));
            Assert.Single(handler.Requests);
        }

        [Fact]
        public async Task ABodyThatStallsTimesOutAndIsRetried()
        {
            var handler = new ScriptedHandler(ContentClient.CreateHandler(IPAddress.Loopback))
            {
                Override = _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StallingStream()) },
            };
            using var client = new ContentClient(ServerUri, handler, _ => TimeSpan.Zero, TimeSpan.FromMilliseconds(100));
            await Assert.ThrowsAsync<TimeoutException>(() => client.GetCatalogAsync(_catalog!.Current!.Digest, CancellationToken.None));
            Assert.Equal(ContentClient.MaxAttempts, handler.Requests.Count);

            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            using var patient = new ContentClient(ServerUri, handler, _ => TimeSpan.Zero);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => patient.GetCatalogAsync(_catalog.Current.Digest, cancel.Token));
        }

        [Fact]
        public void FreeSpaceOfANetworkShareIsUnknown()
        {
            Assert.Equal(long.MaxValue, ItemDownload.FreeBytes(@"\\servidor\pasta\conteudo"));
            Assert.True(ItemDownload.FreeBytes(_client.Path) < long.MaxValue);
        }

        [Fact]
        public async Task AClosedPortEndsInARequestError()
        {
            var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int closed = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            await Assert.ThrowsAsync<HttpRequestException>(async () =>
                await ContentClient.ConnectAllowedAsync(new DnsEndPoint("127.0.0.1", closed), IPAddress.Loopback, CancellationToken.None));
        }

        [Fact]
        public async Task ThePublicConstructorReadsTheCatalog()
        {
            using var client = new ContentClient(ServerUri, IPAddress.Loopback);
            ContentCatalog catalog = await client.GetCatalogAsync(_catalog!.Current!.Digest, CancellationToken.None);
            Assert.NotEmpty(catalog.Vehicles);
        }

        sealed class StallingStream : Stream
        {
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => 0; set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return 0;
            }
        }

        sealed class SyncProgress : IProgress<long>
        {
            readonly Action<long> _report;

            public SyncProgress(Action<long> report) => _report = report;

            public void Report(long value) => _report(value);
        }
    }

    public class ContentAddressPolicyTests
    {
        [Theory]
        [InlineData("127.0.0.1", true)]
        [InlineData("10.1.2.3", true)]
        [InlineData("172.16.0.1", true)]
        [InlineData("172.32.0.1", false)]
        [InlineData("192.168.0.10", true)]
        [InlineData("169.254.1.1", true)]
        [InlineData("100.64.0.1", true)]
        [InlineData("100.128.0.1", false)]
        [InlineData("0.0.0.0", true)]
        [InlineData("224.0.0.1", true)]
        [InlineData("8.8.8.8", false)]
        [InlineData("::1", true)]
        [InlineData("fe80::1", true)]
        [InlineData("fd00::1", true)]
        [InlineData("::ffff:192.168.0.1", true)]
        [InlineData("2001:4860:4860::8888", false)]
        [InlineData("198.18.0.1", true)]
        [InlineData("198.20.0.1", false)]
        [InlineData("192.0.0.8", true)]
        [InlineData("64:ff9b::c0a8:101", true)]
        [InlineData("64:ff9b::808:808", false)]
        [InlineData("64:ff9b:1::1", true)]
        [InlineData("::c0a8:101", true)]
        [InlineData("2002:c0a8:101::1", true)]
        [InlineData("2002:808:808::1", false)]
        [InlineData("2001:0:4136:e378::1", true)]
        public void LocalAddressesAreRecognised(string address, bool local) => Assert.Equal(local, ContentAddressPolicy.IsLocal(IPAddress.Parse(address)));

        [Fact]
        public void OnlyALocalServerMayPointToLocalAddresses()
        {
            Assert.True(ContentAddressPolicy.IsAllowed(IPAddress.Parse("192.168.0.2"), IPAddress.Parse("192.168.0.1")));
            Assert.False(ContentAddressPolicy.IsAllowed(IPAddress.Parse("192.168.0.2"), IPAddress.Parse("8.8.8.8")));
            Assert.True(ContentAddressPolicy.IsAllowed(IPAddress.Parse("1.1.1.1"), IPAddress.Parse("8.8.8.8")));
        }

        [Theory]
        [InlineData("https://cdn.example/pbs", true)]
        [InlineData("https://cdn.example/pbs?v=2", false)]
        [InlineData("https://cdn.example/pbs#x", false)]
        [InlineData("https://eu:senha@cdn.example/pbs", false)]
        [InlineData("ftp://cdn.example/pbs", false)]
        public void ContentBaseUrlsHaveNoQueryFragmentOrUser(string url, bool valid) => Assert.Equal(valid, CatalogJson.IsContentBaseUrl(url));
    }

    public class ContentRootsTests
    {
        [Fact]
        public void RootsAreSeparatedByServerKindAndItem()
        {
            Assert.Equal(Path.Combine("c", "s_1", "onibus", "Onibus A"), ContentRoots.ItemRoot("c", "s_1", ContentKind.Bus, "Onibus A"));
            Assert.Equal(Path.Combine("c", "s_1", "mapas", "Mapa"), ContentRoots.ItemRoot("c", "s_1", ContentKind.Map, "Mapa"));
            Assert.Throws<ContentRejectedException>(() => ContentRoots.ItemRoot("c", "s_1", ContentKind.Visual, "LOD0"));
            Assert.Throws<ContentRejectedException>(() => ContentRoots.ItemRoot("c", "s_1", ContentKind.Bus, ".."));
            Assert.Throws<ContentRejectedException>(() => ContentRoots.Staging("c", "s_1", "x"));
        }

        [Theory]
        [InlineData("mp-ccs.pbs-loader.tech", 7777)]
        [InlineData("::1", 7777)]
        [InlineData("/../x\\c", 1)]
        [InlineData("...", 0)]
        public void ServerFoldersAreEightHexDigitsWhateverTheHost(string host, int port)
        {
            string folder = ContentRoots.ServerFolder(host, port);

            Assert.Matches("^[0-9a-f]{8}$", folder);
        }

        [Fact]
        public void ServerFolderIgnoresCaseAndSpacesButNotThePort()
        {
            Assert.Equal(ContentRoots.ServerFolder("Meu.Servidor.com", 7777), ContentRoots.ServerFolder(" meu.servidor.com ", 7777));
            Assert.NotEqual(ContentRoots.ServerFolder("meu.servidor.com", 7777), ContentRoots.ServerFolder("meu.servidor.com", 7778));
        }

        [Fact]
        public void InstallLogAppendsOneJsonLinePerItem()
        {
            using var folder = new TempFolder();
            var record = new InstallRecord(new DateTime(2026, 12, 11, 0, 0, 0, DateTimeKind.Utc), "Teste", ContentKind.Bus, "Onibus A", new string('a', 64),
                10, 2, 1, "installed", null);
            InstallLog.Append(folder.Path, record);
            InstallLog.Append(folder.Path, record with { Outcome = "failed", Reason = "disk" });
            string[] lines = File.ReadAllLines(Path.Combine(folder.Path, InstallLog.FileName));
            Assert.Equal(2, lines.Length);
            Assert.Contains("\"kind\":\"bus\"", lines[0]);
            Assert.DoesNotContain("reason", lines[0]);
            Assert.Contains("\"reason\":\"disk\"", lines[1]);
        }
    }
}
