using System;
using System.IO;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using Xunit;
using static PBSLoaderCommonMultiplayer.Tests.Content.ContentData;

namespace PBSLoaderCommonMultiplayer.Tests.Content
{
    /// <summary>Do servidor ao disco do jogador: preparar, planejar, baixar para o preparo e instalar.</summary>
    public class InstallTests
    {
        static readonly InstallOrigin Origin = new("127.0.0.1:7777", Hash('a'), new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Utc));

        sealed class Scenario : IDisposable
        {
            public readonly TempFolder Server = new();
            public readonly TempFolder Player = new();
            public readonly MemorySink Blocks = new();
            public ContentManifest Manifest = null!;
            public LocalContentIndex Index = null!;
            public ChunkStaging Staging = null!;
            public string Root = null!;

            public Scenario()
            {
                Server.Write("onibus.ini", Repeated(2000));
                Server.Write("tex/pintura.png", Random(ContentManifest.DefaultChunkSize + 10, 5));
                Server.Write("som/motor.ogg", Random(3000, 6));
            }

            public void Prepare(params string[] localMods)
            {
                Manifest = ManifestBuilder.Build(Server.Path, ContentKind.Bus, "Onibus", Blocks).Manifest;
                Root = Player.Sub("mods/buses/[MP] Onibus");
                Index = new LocalContentIndex(localMods.Select(Player.Sub).ToList(), Player.Sub("cache/hashes.json"));
                Index.Scan();
                Staging = new ChunkStaging(Player.Sub("preparo"));
            }

            public FetchPlan Plan() => FetchPlanner.Plan(Manifest, Root, Index, Staging);

            public void Download(FetchPlan plan)
            {
                foreach (ManifestChunk chunk in plan.ChunksToDownload) Staging.Store(chunk, Blocks.Chunks[chunk.Sha256]);
            }

            public void Dispose()
            {
                Server.Dispose();
                Player.Dispose();
            }
        }

        [Fact]
        public void FreshInstallDownloadsEverythingAndVerifies()
        {
            using var s = new Scenario();
            s.Prepare();
            FetchPlan plan = s.Plan();
            Assert.Equal(3, plan.Count(FileAction.Download));
            Assert.Equal(4, plan.ChunksToDownload.Count);
            Assert.True(plan.BytesToDownload < s.Manifest.TotalBytes + 10);

            s.Download(plan);
            ContentInstaller.PrepareOwnedRoot(s.Root, s.Manifest, Origin);
            InstallReport report = ContentInstaller.Install(s.Root, plan, s.Staging);

            Assert.Equal(3, report.Written);
            Assert.Equal(s.Manifest.TotalBytes, report.BytesWritten);
            foreach (ManifestFile file in s.Manifest.Files)
                Assert.Equal(file.Sha256, ContentHash.OfFile(Path.Combine(s.Root, file.Path)));
            Assert.Empty(Directory.EnumerateFiles(s.Root, "*.mp-tmp", SearchOption.AllDirectories));
            string marker = File.ReadAllText(Path.Combine(s.Root, ContentPaths.OwnerMarkerFileName));
            Assert.Contains("127.0.0.1:7777", marker);

            FetchPlan again = s.Plan();
            Assert.Equal(3, again.Count(FileAction.Present));
            Assert.Equal(0, again.BytesToDownload);
            Assert.Equal(3, ContentInstaller.Install(s.Root, again, s.Staging).AlreadyPresent);
        }

        [Fact]
        public void FilesFromOtherLocalModsAreCopiedNotDownloaded()
        {
            using var s = new Scenario();
            s.Player.Write("mods/buses/Outro Onibus/qualquer/motor.ogg", Random(3000, 6));
            s.Player.Write("mods/buses/Outro Onibus/ruido.ogg", Random(3000, 7));
            s.Prepare("mods/buses");

            FetchPlan plan = s.Plan();
            FilePlan engine = plan.Files.Single(f => f.File.Path == "som/motor.ogg");
            Assert.Equal(FileAction.CopyLocal, engine.Action);
            Assert.Equal(3000, plan.BytesToCopy);
            Assert.Equal(2, plan.Count(FileAction.Download));
            Assert.Equal(2, s.Index.HashesComputed);

            s.Download(plan);
            ContentInstaller.PrepareOwnedRoot(s.Root, s.Manifest, Origin);
            Assert.Equal(1, ContentInstaller.Install(s.Root, plan, s.Staging).Copied);
            Assert.Equal(engine.File.Sha256, ContentHash.OfFile(Path.Combine(s.Root, "som", "motor.ogg")));
        }

        [Fact]
        public void InterruptedDownloadResumesFromTheStagedChunks()
        {
            using var s = new Scenario();
            s.Prepare();
            ManifestChunk first = s.Plan().ChunksToDownload[0];
            s.Staging.Store(first, s.Blocks.Chunks[first.Sha256]);

            FetchPlan resumed = s.Plan();
            Assert.Equal(3, resumed.ChunksToDownload.Count);
            Assert.DoesNotContain(resumed.ChunksToDownload, c => c.Sha256 == first.Sha256);
        }

        [Fact]
        public void CorruptChunkNeverReachesTheStaging()
        {
            using var s = new Scenario();
            s.Prepare();
            ManifestChunk chunk = s.Plan().ChunksToDownload[0];
            byte[] corrupt = (byte[])s.Blocks.Chunks[chunk.Sha256].Clone();
            corrupt[^1] ^= 0xFF;
            Assert.Throws<ContentIntegrityException>(() => s.Staging.Store(chunk, corrupt));
            Assert.False(s.Staging.Has(chunk));
        }

        [Fact]
        public void LocalCopyThatChangedAfterPlanningIsRefused()
        {
            using var s = new Scenario();
            string local = s.Player.Write("mods/buses/Outro/motor.ogg", Random(3000, 6));
            s.Prepare("mods/buses");
            FetchPlan plan = s.Plan();
            s.Download(plan);
            File.WriteAllBytes(local, Random(3000, 99));

            ContentInstaller.PrepareOwnedRoot(s.Root, s.Manifest, Origin);
            Assert.Throws<ContentIntegrityException>(() => ContentInstaller.Install(s.Root, plan, s.Staging));
            Assert.False(File.Exists(Path.Combine(s.Root, "som", "motor.ogg")));
            Assert.Empty(Directory.EnumerateFiles(s.Root, "*.mp-tmp", SearchOption.AllDirectories));
        }

        [Fact]
        public void UpdateRemovesFilesThatLeftTheManifest()
        {
            using var s = new Scenario();
            s.Prepare();
            s.Download(s.Plan());
            ContentInstaller.PrepareOwnedRoot(s.Root, s.Manifest, Origin);
            ContentInstaller.Install(s.Root, s.Plan(), s.Staging);
            s.Player.Write("mods/buses/[MP] Onibus/velho/reboque.ini", new byte[] { 1 });
            s.Player.Write("mods/buses/[MP] Onibus/sobra.png.mp-tmp", new byte[] { 1 });

            File.Delete(s.Server.Sub("som/motor.ogg"));
            s.Prepare();
            InstallReport report = ContentInstaller.Install(s.Root, s.Plan(), s.Staging);

            Assert.Equal(3, report.Removed);
            Assert.False(Directory.Exists(Path.Combine(s.Root, "velho")));
            Assert.False(Directory.Exists(Path.Combine(s.Root, "som")));
            Assert.True(File.Exists(Path.Combine(s.Root, "onibus.ini")));
            Assert.True(ContentInstaller.IsOwnedRoot(s.Root));
        }

        [Fact]
        public void SwappedContentInsideTheRootIsDownloadedNotCopied()
        {
            using var s = new Scenario();
            s.Prepare("mods/buses");
            s.Download(s.Plan());
            ContentInstaller.PrepareOwnedRoot(s.Root, s.Manifest, Origin);
            ContentInstaller.Install(s.Root, s.Plan(), s.Staging);

            File.Move(s.Root + "/onibus.ini", s.Root + "/tmp.ini");
            File.Copy(s.Root + "/som/motor.ogg", s.Root + "/onibus.ini");
            s.Prepare("mods/buses");
            FetchPlan plan = s.Plan();
            Assert.Equal(0, plan.Count(FileAction.CopyLocal));
        }

        [Fact]
        public void DamagedStagedChunkIsDroppedAndDownloadedAgain()
        {
            using var s = new Scenario();
            s.Prepare();
            s.Download(s.Plan());
            ManifestChunk chunk = s.Manifest.Files.Single(f => f.Path == "onibus.ini").Chunks[0];
            File.WriteAllBytes(Path.Combine(s.Player.Sub("preparo"), chunk.Sha256), new byte[chunk.Size]);

            ContentInstaller.PrepareOwnedRoot(s.Root, s.Manifest, Origin);
            Assert.Throws<ContentIntegrityException>(() => ContentInstaller.Install(s.Root, s.Plan(), s.Staging));
            Assert.Contains(s.Plan().ChunksToDownload, c => c.Sha256 == chunk.Sha256);
        }

        [Fact]
        public void PathsTooLongForTheGameAreRefused()
        {
            using var root = new TempFolder();
            int room = 259 - root.Path.Length - 1 - ContentPaths.TemporarySuffix.Length;
            string fits = new string('a', room - 4) + ".png";
            Assert.EndsWith(".png", ContentPaths.ResolveInside(root.Path, fits));
            Assert.Throws<ContentRejectedException>(() => ContentPaths.ResolveInside(root.Path, "b" + fits));
        }

        [Fact]
        public void MissingChunkStopsTheInstall()
        {
            using var s = new Scenario();
            s.Prepare();
            ContentInstaller.PrepareOwnedRoot(s.Root, s.Manifest, Origin);
            Assert.Throws<InvalidOperationException>(() => ContentInstaller.Install(s.Root, s.Plan(), s.Staging));
        }

        [Fact]
        public void PlayersOwnFolderIsNeverTouched()
        {
            using var s = new Scenario();
            s.Prepare();
            s.Player.Write("mods/buses/[MP] Onibus/meu.ini", new byte[] { 1 });

            Assert.Throws<ContentRejectedException>(() => ContentInstaller.PrepareOwnedRoot(s.Root, s.Manifest, Origin));
            Assert.Throws<ContentRejectedException>(() => ContentInstaller.Install(s.Root, s.Plan(), s.Staging));
            Assert.False(ContentInstaller.IsOwnedRoot(s.Root));
        }

        [Fact]
        public void EmptyExistingFolderCanBecomeARoot()
        {
            using var s = new Scenario();
            s.Prepare();
            Directory.CreateDirectory(s.Root);
            ContentInstaller.PrepareOwnedRoot(s.Root, s.Manifest, Origin);
            ContentInstaller.PrepareOwnedRoot(s.Root, s.Manifest, Origin);
            Assert.True(ContentInstaller.IsOwnedRoot(s.Root));
        }

        [Fact]
        public void StagingCanBeCleared()
        {
            using var s = new Scenario();
            s.Prepare();
            s.Download(s.Plan());
            s.Staging.Clear();
            s.Staging.Clear();
            Assert.Equal(4, s.Plan().ChunksToDownload.Count);
            Assert.Throws<ContentRejectedException>(() => s.Staging.Has(new ManifestChunk("..", 1, 2)));
        }

        [Fact]
        public void PathsCannotLeaveTheRootOrFollowJunctions()
        {
            using var root = new TempFolder();
            using var outside = new TempFolder();
            Assert.Throws<ContentRejectedException>(() => ContentPaths.ResolveInside(root.Path, "../x.png"));
            Assert.Throws<ContentRejectedException>(() => ContentPaths.ResolveInside(root.Path, "a\\x.png"));
            Assert.StartsWith(root.Path, ContentPaths.ResolveInside(root.Path, "a/x.png"));
            if (!TryCreateJunction(root.Sub("link"), outside.Path)) return;
            Assert.Throws<ContentRejectedException>(() => ContentPaths.ResolveInside(root.Path, "link/x.png"));
        }

        [Fact]
        public void NestedFilesTooLongForWindowsAreSkippedGracefullyWhile64CharTexturesInstall()
        {
            using var server = new TempFolder();
            // Simula uma pasta real do jogo no Windows (~35 chars de base) em vez de bin/Release/net8.0/tmp-content/<guid>.
            string playerBase = Path.Combine(Path.GetTempPath(), "pbsmp-" + Guid.NewGuid().ToString("N").Substring(0, 6));
            Directory.CreateDirectory(playerBase);
            try
            {
                string mapDir = "2026 LITE Mapa Conexao Guarulhos Remake";
                string tex64 = new string('g', 60) + ".png"; // 64 caracteres no nome da textura
                string texGiant = new string('k', 135) + ".png";

                server.Write(mapDir + ".map.txt", Repeated(128));
                server.Write(mapDir + "/textures/" + tex64, Random(512, 11));

                string giantRel = mapDir + "/textures/" + texGiant;
                var blocks = new MemorySink();
                BuildResult built = ManifestBuilder.Build(server.Path, ContentKind.Map, mapDir, blocks);
                Assert.Contains(built.Manifest.Files, f => f.Path == mapDir + "/textures/" + tex64);

                // Mesmo se um servidor antigo enviar um arquivo aninhado longo demais para o MAX_PATH do jogador,
                // o cliente pula só aquele arquivo em vez de abortar o download do mapa inteiro.
                ManifestFile oversized = new(giantRel, 16, Hash('f'), new[] { new ManifestChunk(Hash('e'), 16, 16) });
                var legacyManifest = built.Manifest with { Files = built.Manifest.Files.Append(oversized).ToList() };

                string contentBase = Path.Combine(playerBase, "UserData", "PBSLoaderCommonMultiplayer", "conteudo");
                string deepRoot = ContentRoots.ItemRoot(contentBase, "189.11.176.98_7777", ContentKind.Map, mapDir);
                Assert.True(Path.GetFileName(deepRoot).Length <= 20);
                Assert.Equal(deepRoot, ContentRoots.ItemRoot(contentBase, "189.11.176.98_7777", ContentKind.Map, mapDir));

                var index = new LocalContentIndex(Array.Empty<string>(), Path.Combine(playerBase, "hashes.json"));
                var staging = new ChunkStaging(Path.Combine(playerBase, "preparo"));
                FetchPlan plan = FetchPlanner.Plan(legacyManifest, deepRoot, index, staging);

                Assert.Equal(1, plan.Count(FileAction.SkipTooLong));
                Assert.Equal(2, plan.Count(FileAction.Download));
                Assert.DoesNotContain(plan.ChunksToDownload, c => c.Sha256 == Hash('e'));

                foreach (ManifestChunk chunk in plan.ChunksToDownload) staging.Store(chunk, blocks.Chunks[chunk.Sha256]);
                ContentInstaller.PrepareOwnedRoot(deepRoot, legacyManifest, Origin);
                InstallReport report = ContentInstaller.Install(deepRoot, plan, staging);

                Assert.Equal(2, report.Written);
                Assert.Equal(1, report.SkippedTooLong);
                Assert.True(File.Exists(Path.Combine(deepRoot, mapDir, "textures", tex64)));

                // Depois da instalação, o item consta como atualizado mesmo tendo pulado o arquivo longo.
                FetchPlan after = FetchPlanner.Plan(legacyManifest, deepRoot, index, staging);
                Assert.True(new ItemPlan(legacyManifest, Hash('a'), after, 0).UpToDate);
            }
            finally
            {
                if (Directory.Exists(playerBase)) Directory.Delete(playerBase, recursive: true);
            }
        }

        static FetchPlan PlanWith(params (string Path, FileAction Action)[] files) => new(files
            .Select(f => new FilePlan(new ManifestFile(f.Path, 1, Hash('c'), Array.Empty<ManifestChunk>()), f.Action, null, Array.Empty<ManifestChunk>()))
            .ToList());

        [Fact]
        public void AMapMissingFilesByPathLengthIsRefusedBeforeDownloading()
        {
            FetchPlan plan = PlanWith(("Mapa.map.txt", FileAction.Present), ("Mapa/tiles/a.3ds", FileAction.SkipTooLong),
                ("Mapa/dest/b.txt", FileAction.SkipTooLong));

            var error = Assert.Throws<ContentPathTooLongException>(() => ItemDownload.RejectIncompleteMap(ContentKind.Map, plan));

            Assert.Equal(2, error.SkippedFiles);
            Assert.Contains("Mapa/tiles/a.3ds", error.Message);
        }

        [Fact]
        public void ABusMissingFilesByPathLengthIsStillAccepted()
        {
            FetchPlan plan = PlanWith(("Onibus.ini", FileAction.Download), ("Onibus/texturas/x.png", FileAction.SkipTooLong));

            ItemDownload.RejectIncompleteMap(ContentKind.Bus, plan);
        }

        [Fact]
        public void ACompleteMapIsAccepted()
        {
            FetchPlan plan = PlanWith(("Mapa.map.txt", FileAction.Present), ("Mapa/tiles/a.3ds", FileAction.Download));

            ItemDownload.RejectIncompleteMap(ContentKind.Map, plan);
        }

        [Fact]
        public void ManifestBuilderSkipsFilesAbovePortableRelativeLimit()
        {
            using var folder = new TempFolder();
            folder.Write("mapa.map.txt", Repeated(64));
            string longRel = "pasta_longa/subpasta/" + new string('x', 130) + ".png";
            folder.Write(longRel, new byte[] { 1, 2, 3 });

            BuildResult built = ManifestBuilder.Build(folder.Path, ContentKind.Map, "mapa", new MemorySink());
            Assert.Single(built.Manifest.Files);
            Assert.Contains(built.Skipped, s => s.Contains(longRel));
        }
    }
}
