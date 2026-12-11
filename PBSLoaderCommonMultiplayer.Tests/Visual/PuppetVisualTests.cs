using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonMultiplayer.Server.Content;
using PBSLoaderCommonMultiplayer.Server.Transport;
using PBSLoaderCommonMultiplayer.Tests.Content;
using PBSLoaderCommonMultiplayer.Tests.Server;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public sealed class VisualDownloadTests : IAsyncLifetime
    {
        readonly FakeMods _mods = new();
        readonly TempFolder _client = new();
        ContentHttpHost? _host;
        CatalogSnapshot? _catalog;

        public async Task InitializeAsync()
        {
            ContentCatalog first = ContentPreparer.Prepare(_mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow).Catalog!;
            RawPackage.Write(Path.Combine(_mods.Prepared, VisualPackageFiles.RawRoot, first.Vehicles[0].ManifestSha256, "Onibus A"));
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

        string Cache => _client.Sub("cache");

        sealed class Counter : IProgress<long>
        {
            long _total;

            public long Total => Interlocked.Read(ref _total);

            public void Report(long value) => Interlocked.Add(ref _total, value);
        }

        [Fact]
        public async Task Lod2IsDownloadedOnceIntoTheCacheAndReadable()
        {
            (ContentClient client, ScriptedHandler handler) = Client();
            using (client)
            {
                CatalogItem lod2 = (await BusA(client)).Visual![2];
                var progress = new Counter();
                long planned = -1;
                string root = await VisualDownload.EnsureAsync(client, lod2, Cache, "teste", VisualDownload.MaxLod2Bytes, b => planned = b, progress, CancellationToken.None);
                Assert.Equal(ContentRoots.VisualRoot(Cache, lod2.ManifestSha256), root);
                Assert.True(progress.Total > 0);
                Assert.Equal(planned, progress.Total);
                LoadedVisualPackage loaded = VisualPackageReader.Read(Cache, lod2.ManifestSha256, 2);
                Assert.Equal(2, loaded.Package.Lod);

                int chunks = handler.Requests.Count(r => r.AbsolutePath.Contains("/blocos/"));
                Assert.Equal(root, await VisualDownload.EnsureAsync(client, lod2, Cache, "teste", VisualDownload.MaxLod2Bytes, b => planned = b, null, CancellationToken.None));
                Assert.Equal(0, planned);
                Assert.Equal(chunks, handler.Requests.Count(r => r.AbsolutePath.Contains("/blocos/")));
            }
        }

        [Fact]
        public async Task TwoPlayersWithTheSameBusShareOneDownload()
        {
            (ContentClient client, _) = Client();
            using (client)
            {
                CatalogItem lod2 = (await BusA(client)).Visual![2];
                string[] roots = await Task.WhenAll(
                    VisualDownload.EnsureAsync(client, lod2, Cache, "teste", VisualDownload.MaxLod2Bytes, null, null, CancellationToken.None),
                    VisualDownload.EnsureAsync(client, lod2, Cache, "teste", VisualDownload.MaxLod2Bytes, null, null, CancellationToken.None));
                Assert.Equal(roots[0], roots[1]);
                Assert.Equal(2, VisualPackageReader.Read(Cache, lod2.ManifestSha256, 2).Package.Lod);
            }
        }

        [Fact]
        public async Task CatalogAboveTheLimitIsRefusedWithoutAnyRequest()
        {
            (ContentClient client, ScriptedHandler handler) = Client();
            using (client)
            {
                CatalogItem lod2 = (await BusA(client)).Visual![2];
                int before = handler.Requests.Count;
                await Assert.ThrowsAsync<ContentRejectedException>(() =>
                    VisualDownload.EnsureAsync(client, lod2 with { TotalBytes = 2048 }, Cache, "teste", 1024, null, null, CancellationToken.None));
                await Assert.ThrowsAsync<ContentRejectedException>(() =>
                    VisualDownload.EnsureAsync(client, lod2 with { TotalBytes = -1 }, Cache, "teste", 1024, null, null, CancellationToken.None));
                Assert.Equal(before, handler.Requests.Count);
            }
        }

        [Fact]
        public async Task ManifestLargerThanTheCatalogSaidIsRefused()
        {
            (ContentClient client, ScriptedHandler handler) = Client();
            using (client)
            {
                CatalogItem lod2 = (await BusA(client)).Visual![2];
                await Assert.ThrowsAsync<ContentRejectedException>(() =>
                    VisualDownload.EnsureAsync(client, lod2 with { TotalBytes = 10 }, Cache, "teste", 64, null, null, CancellationToken.None));
                Assert.DoesNotContain(handler.Requests, r => r.AbsolutePath.Contains("/blocos/"));
                Assert.False(Directory.Exists(ContentRoots.VisualRoot(Cache, lod2.ManifestSha256)));
            }
        }

        [Fact]
        public async Task AFullBusIsNotAcceptedAsAVisualPackage()
        {
            (ContentClient client, _) = Client();
            using (client)
            {
                CatalogVehicle bus = await BusA(client);
                await Assert.ThrowsAsync<ContentRejectedException>(() =>
                    VisualDownload.EnsureAsync(client, new CatalogItem(bus.ManifestSha256, 1), Cache, "teste", long.MaxValue, null, null, CancellationToken.None));
            }
        }
    }

    public class PuppetBoundsTests
    {
        [Fact]
        public void BoxCoversEveryVertexOfTheSectionThroughThePartMatrices()
        {
            using var temp = new TempFolder();
            const string sha = "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd";
            RawPackage.Write(ContentRoots.VisualRoot(temp.Path, sha));
            LoadedVisualPackage loaded = VisualPackageReader.Read(temp.Path, sha, 0);

            SectionBox box = Assert.Single(PuppetBounds.OfSections(loaded));
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (VisualPart part in loaded.Package.Parts)
            {
                float[] p = loaded.Meshes[part.Mesh].Positions;
                for (int i = 0; i < p.Length; i += 3)
                {
                    Vector3 v = PuppetBounds.Transform(part.Matrix, p[i], p[i + 1], p[i + 2]);
                    min = Vector3.Min(min, v);
                    max = Vector3.Max(max, v);
                }
            }
            Assert.Equal(min, box.Min);
            Assert.Equal(max, box.Max);
            Assert.True(box.Size.X > 5f, "a carroceria é escalada por 6");
        }

        [Fact]
        public void SectionWithoutPartsGetsTheDefaultBox()
        {
            VisualPackage package = RawPackage.Package() with
            {
                Sections = new[] { new VisualSection("T1", RawPackage.Identity), new VisualSection("T2", RawPackage.Identity) },
            };
            var loaded = new LoadedVisualPackage(package, new[] { RawPackage.Body, RawPackage.Detail }, Array.Empty<byte[]>());
            IReadOnlyList<SectionBox> boxes = PuppetBounds.OfSections(loaded);
            Assert.Equal(2, boxes.Count);
            Assert.Equal(PuppetBounds.Default, boxes[1]);
            Assert.NotEqual(PuppetBounds.Default, boxes[0]);
        }

        [Fact]
        public void TransformAppliesRotationScaleAndTranslation()
        {
            float[] m = { 0, 0, -2, 0, 0, 2, 0, 0, 2, 0, 0, 0, 10, 20, 30, 1 };
            Assert.Equal(new Vector3(10 + 2 * 3, 20 + 2 * 2, 30 - 2 * 1), PuppetBounds.Transform(m, 1, 2, 3));
        }

        [Fact]
        public void DefaultBoxIsABusStandingOnTheGround()
        {
            SectionBox box = PuppetBounds.Default;
            Assert.Equal(0f, box.Min.Y);
            Assert.Equal(new Vector3(0, 1.6f, 0), box.Center);
            Assert.Equal(12f, box.Size.Z);
        }
    }

    public class HologramShapeTests
    {
        static bool Inside(SectionBox box, Vector3 p, float slack = 1e-3f) =>
            p.X >= box.Min.X - slack && p.Y >= box.Min.Y - slack && p.Z >= box.Min.Z - slack
            && p.X <= box.Max.X + slack && p.Y <= box.Max.Y + slack && p.Z <= box.Max.Z + slack;

        [Fact]
        public void OutlineStaysInsideTheBoxAndIsSymmetricAcrossTheWidth()
        {
            SectionBox box = PuppetBounds.Default;
            IReadOnlyList<WireSegment> segments = HologramShape.Bus(box);
            Assert.All(segments, s => Assert.True(Inside(box, s.From) && Inside(box, s.To)));
            static bool On(float value, float side) => MathF.Abs(value - side) < 1e-4f;
            int left = segments.Count(s => On(s.From.X, box.Min.X) && On(s.To.X, box.Min.X));
            int right = segments.Count(s => On(s.From.X, box.Max.X) && On(s.To.X, box.Max.X));
            Assert.Equal(left, right);
            Assert.True(left >= 6 + 1 + 2 * 10, "perfil, linha das janelas e duas rodas de cada lado");
            Assert.Contains(segments, s => s.From.Y == box.Max.Y && s.To.Y == box.Max.Y);
        }

        [Fact]
        public void LengthFollowsTheLongerHorizontalSide()
        {
            var alongX = new SectionBox(new Vector3(-6, 0, -1.2f), new Vector3(6, 3, 1.2f));
            IReadOnlyList<WireSegment> segments = HologramShape.Bus(alongX);
            Assert.All(segments, s => Assert.True(Inside(alongX, s.From) && Inside(alongX, s.To)));
            Assert.Contains(segments, s => s.From.Z == alongX.Min.Z && s.To.Z == alongX.Min.Z && MathF.Abs(s.To.X - s.From.X) > 10);
        }

        [Fact]
        public void FlatOrEmptyBoxStillGivesFiniteSegments()
        {
            var flat = new SectionBox(Vector3.Zero, Vector3.Zero);
            IReadOnlyList<WireSegment> segments = HologramShape.Bus(flat);
            Assert.NotEmpty(segments);
            Assert.All(segments, s => Assert.True(float.IsFinite(s.From.Length()) && float.IsFinite(s.To.Length())));
        }

        [Fact]
        public void RingIsTheFootprintAtTheBottom()
        {
            SectionBox box = PuppetBounds.Default;
            IReadOnlyList<WireSegment> ring = HologramShape.Ring(box);
            Assert.Equal(4, ring.Count);
            Assert.All(ring, s => Assert.True(s.From.Y == box.Min.Y && s.To.Y == box.Min.Y));
            Assert.Equal(2 * (box.Size.X + box.Size.Z), ring.Sum(s => Vector3.Distance(s.From, s.To)), 3);
        }

        [Fact]
        public void FillBoxHasUnitHeightAndTheFootprint()
        {
            SectionBox box = PuppetBounds.Default;
            WireMeshData fill = HologramShape.FillBox(box);
            Assert.Equal(8 * 3, fill.Positions.Length);
            Assert.Equal(36, fill.Triangles.Length);
            Assert.Empty(fill.Lines);
            for (int i = 0; i < 8; i++)
            {
                Assert.Contains(fill.Positions[i * 3 + 1], new[] { 0f, 1f });
                Assert.Contains(fill.Positions[i * 3], new[] { box.Min.X, box.Max.X });
                Assert.Contains(fill.Positions[i * 3 + 2], new[] { box.Min.Z, box.Max.Z });
            }
            Assert.All(fill.Triangles, i => Assert.InRange(i, 0, 7));
        }

        [Fact]
        public void BeamsWrapEachSegmentAtHalfTheThickness()
        {
            var segments = new[]
            {
                new WireSegment(Vector3.Zero, new Vector3(4, 0, 0)),
                new WireSegment(Vector3.Zero, new Vector3(0, 3, 0)),
                new WireSegment(Vector3.One, Vector3.One),
            };
            WireMeshData beams = HologramShape.Beams(segments, 0.1f);
            Assert.Equal(segments.Length * 8 * 3, beams.Positions.Length);
            Assert.Equal(segments.Length * 24, beams.Triangles.Length);
            Assert.Equal(segments.Length * 2, beams.Lines.Length);
            Assert.All(beams.Positions, v => Assert.True(float.IsFinite(v)));
            Assert.All(beams.Triangles.Concat(beams.Lines), i => Assert.InRange(i, 0, segments.Length * 8 - 1));
            for (int s = 0; s < segments.Length; s++)
            {
                for (int c = 0; c < 8; c++)
                {
                    int v = (s * 8 + c) * 3;
                    Vector3 corner = new(beams.Positions[v], beams.Positions[v + 1], beams.Positions[v + 2]);
                    Vector3 end = c < 4 ? segments[s].From : segments[s].To;
                    Assert.Equal(0.05f * MathF.Sqrt(2), Vector3.Distance(corner, end), 4);
                }
            }
        }
    }

    public class LightAndBudgetTests
    {
        [Theory]
        [InlineData("_tex_brake_lanterna", LightFlags.Brake)]
        [InlineData("_t1_tex_brake2_x", LightFlags.Brake2)]
        [InlineData("_tex_reverse_a", LightFlags.Reverse)]
        [InlineData("_tex_left_blinker_a", LightFlags.LeftBlinker)]
        [InlineData("_tex_right_blinker_a", LightFlags.RightBlinker)]
        [InlineData("_tex_low_beam_a", LightFlags.LowBeam)]
        [InlineData("_tex_high_beam_a", LightFlags.HighBeam)]
        [InlineData("_tex_stop_request_a", LightFlags.StopRequest)]
        [InlineData("_tex_electric_a", LightFlags.Electric)]
        [InlineData("_tex_light_1_a", LightFlags.Light1)]
        [InlineData("_tex_light_2_a", LightFlags.Light2)]
        [InlineData("_tex_light_3_a", LightFlags.Light3)]
        [InlineData("_tex_light_4_a", LightFlags.Light4)]
        [InlineData("_tex_light_5_a", LightFlags.None)]
        public void EveryMarkTurnsOnWithItsSnapshotBit(string objectName, LightFlags flag)
        {
            string mark = ClassicBusLights.MarkOf(objectName)!;
            Assert.Equal(flag, ClassicBusLights.FlagOf(mark));
        }

        [Fact]
        public void UnknownMarkHasNoBit() => Assert.Equal(LightFlags.None, ClassicBusLights.FlagOf("fog"));

        sealed class FakeClock
        {
            public long Now;

            public long Read() => Now;
        }

        [Fact]
        public void RunDoesAtLeastOneStepAndStopsAtTheBudget()
        {
            var clock = new FakeClock();
            var queue = new FrameBudgetQueue(clock.Read, 1000, (_, _) => { });
            int done = 0;
            queue.Add(() =>
            {
                done++;
                clock.Now += 2;
                return done < 10;
            });
            Assert.Equal(1, queue.Run(0));
            Assert.Equal(3, queue.Run(5));
            Assert.Equal(4, done);
            Assert.Equal(6, queue.WorstRunMs);
            while (queue.Count > 0) queue.Run(100);
            Assert.Equal(10, done);
        }

        [Fact]
        public void JobsRunInArrivalOrderAndCanBeRemoved()
        {
            var clock = new FakeClock();
            var queue = new FrameBudgetQueue(clock.Read, 1000, (_, _) => { });
            var order = new List<string>();
            Func<bool> first = () => { order.Add("a"); return false; };
            Func<bool> removed = () => { order.Add("x"); return false; };
            Func<bool> last = () => { order.Add("b"); return false; };
            queue.Add(first);
            queue.Add(removed);
            queue.Add(last);
            Assert.True(queue.Remove(removed));
            Assert.False(queue.Remove(removed));
            queue.Run(10);
            Assert.Equal(new[] { "a", "b" }, order);
            Assert.Equal(0, queue.Count);
        }

        [Fact]
        public void AFailingJobLeavesTheQueueAndTheOthersGoOn()
        {
            var clock = new FakeClock();
            Func<bool>? failedJob = null;
            Exception? failure = null;
            var queue = new FrameBudgetQueue(clock.Read, 1000, (job, e) => { failedJob = job; failure = e; });
            Func<bool> bad = () => throw new InvalidOperationException("quebrou");
            bool ranGood = false;
            queue.Add(bad);
            queue.Add(() => { ranGood = true; return false; });
            Assert.Equal(2, queue.Run(10));
            Assert.Same(bad, failedJob);
            Assert.IsType<InvalidOperationException>(failure);
            Assert.True(ranGood);
            Assert.Equal(0, queue.Count);
        }

        [Fact]
        public void EmptyQueueDoesNothing()
        {
            var queue = new FrameBudgetQueue(() => 0, 1000, (_, _) => { });
            Assert.Equal(0, queue.Run(4));
        }
    }
}
