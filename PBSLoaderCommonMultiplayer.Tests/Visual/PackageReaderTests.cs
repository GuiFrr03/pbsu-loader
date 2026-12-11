using System;
using System.IO;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonMultiplayer.Tests.Content;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public class VisualPackageReaderTests
    {
        static readonly string Sha = new('c', 64);

        static string Cached(TempFolder temp, string cache = "cache") => RawPackage.Write(ContentRoots.VisualRoot(temp.Sub(cache), Sha));

        static LoadedVisualPackage Read(TempFolder temp, int lod = 0, string cache = "cache", long max = VisualPackageReader.DefaultMaxBytes) =>
            VisualPackageReader.Read(temp.Sub(cache), Sha, lod, max);

        [Fact]
        public void ReadsMeshesAndTexturesOfAWrittenPackage()
        {
            using var temp = new TempFolder();
            string folder = Cached(temp);
            LoadedVisualPackage loaded = Read(temp);
            Assert.Equal(2, loaded.Meshes.Count);
            Assert.Equal(RawPackage.Body.VertexCount, loaded.Meshes[0].VertexCount);
            Assert.Equal(TextureMips.ChainBytes(64, 64, TextureCodec.Dxt1, 7), loaded.Textures[0].LongLength);
            long onDisk = 0;
            foreach (string file in Directory.GetFiles(folder)) onDisk += new FileInfo(file).Length;
            Assert.Equal(onDisk, loaded.Bytes);
        }

        [Fact]
        public void AnotherLodIsRefused()
        {
            using var temp = new TempFolder();
            Cached(temp);
            Assert.Throws<ContentRejectedException>(() => Read(temp, lod: 2));
        }

        [Fact]
        public void MissingShortOrSwappedFilesAreRefused()
        {
            using var temp = new TempFolder();
            string folder = Cached(temp, "a");
            File.Delete(Path.Combine(folder, VisualPackageFiles.Texture(1)));
            Assert.Throws<ContentRejectedException>(() => Read(temp, cache: "a"));

            folder = Cached(temp, "b");
            File.WriteAllBytes(Path.Combine(folder, VisualPackageFiles.Texture(0)), new byte[8]);
            Assert.Throws<ContentRejectedException>(() => Read(temp, cache: "b"));

            folder = Cached(temp, "c");
            File.Copy(Path.Combine(folder, VisualPackageFiles.Mesh(1)), Path.Combine(folder, VisualPackageFiles.Mesh(0)), true);
            Assert.Throws<ContentRejectedException>(() => Read(temp, cache: "c"));

            Assert.Throws<ContentRejectedException>(() => Read(temp, cache: "vazio"));
        }

        [Fact]
        public void TextureLargerThanItsMipsIsRefusedBeforeReading()
        {
            using var temp = new TempFolder();
            string folder = Cached(temp);
            File.WriteAllBytes(Path.Combine(folder, VisualPackageFiles.Texture(1)), new byte[1 << 16]);
            Assert.Throws<ContentRejectedException>(() => Read(temp));
        }

        [Fact]
        public void PackagesAboveTheBudgetAreRefused()
        {
            using var temp = new TempFolder();
            Cached(temp);
            Assert.Throws<ContentRejectedException>(() => Read(temp, max: 1024));
        }

        [Fact]
        public void LinkedFilesAreRefused()
        {
            using var temp = new TempFolder();
            string folder = Cached(temp);
            string mesh = Path.Combine(folder, VisualPackageFiles.Mesh(1));
            string outside = temp.Write("fora.pbsmesh", File.ReadAllBytes(mesh));
            File.Delete(mesh);
            try
            {
                File.CreateSymbolicLink(mesh, outside);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;
            }
            Assert.Throws<ContentRejectedException>(() => Read(temp));
        }

        [Fact]
        public void APackageFolderThatIsAJunctionIsRefused()
        {
            using var temp = new TempFolder();
            string outside = RawPackage.Write(temp.Sub("fora"));
            string folder = ContentRoots.VisualRoot(temp.Sub("cache"), Sha);
            Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
            try
            {
                Directory.CreateSymbolicLink(folder, outside);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;
            }
            Assert.Throws<ContentRejectedException>(() => Read(temp));
        }

        [Fact]
        public void ALockedFileIsARejectionNotACrash()
        {
            using var temp = new TempFolder();
            string folder = Cached(temp);
            using var locked = new FileStream(Path.Combine(folder, VisualPackageFiles.Mesh(0)), FileMode.Open, FileAccess.Read, FileShare.None);
            Assert.Throws<ContentRejectedException>(() => Read(temp));
        }

        [Fact]
        public void VisualRootIsByHashOnly()
        {
            string sha = new('b', 64);
            Assert.Equal(Path.Combine("cache", ContentRoots.VisualFolder, sha), ContentRoots.VisualRoot("cache", sha));
            Assert.Throws<ContentRejectedException>(() => ContentRoots.VisualRoot("cache", "../x"));
        }
    }
}
