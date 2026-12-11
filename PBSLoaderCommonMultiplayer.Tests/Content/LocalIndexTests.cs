using System;
using System.IO;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using Xunit;
using static PBSLoaderCommonMultiplayer.Tests.Content.ContentData;

namespace PBSLoaderCommonMultiplayer.Tests.Content
{
    public class LocalIndexTests
    {
        [Fact]
        public void FindHashesOnlyFilesOfTheRightSize()
        {
            using var folder = new TempFolder();
            byte[] wanted = Random(500, 1);
            folder.Write("mods/a/igual.png", wanted);
            folder.Write("mods/a/outro.png", Random(500, 2));
            folder.Write("mods/a/maior.png", Random(900, 3));
            folder.Write("mods/a/ignorado.dll", wanted);
            var index = new LocalContentIndex(new[] { folder.Sub("mods"), folder.Sub("nao-existe") }, folder.Sub("cache.json"));
            index.Scan();

            Assert.Equal(3, index.FileCount);
            Assert.EndsWith("igual.png", index.Find(500, ContentHash.Of(wanted)));
            Assert.Null(index.Find(500, Hash('0')));
            Assert.Null(index.Find(123, ContentHash.Of(wanted)));
            Assert.Equal(2, index.HashesComputed);
        }

        [Fact]
        public void CacheAvoidsRehashingUntilTheFileChanges()
        {
            using var folder = new TempFolder();
            string file = folder.Write("mods/a.png", Random(500, 1));
            string cache = folder.Sub("cache/hashes.json");
            var first = new LocalContentIndex(new[] { folder.Sub("mods") }, cache);
            first.Scan();
            first.HashOf(file);
            first.Save();

            var second = new LocalContentIndex(new[] { folder.Sub("mods") }, cache);
            second.Scan();
            Assert.NotNull(second.HashOf(file));
            Assert.Equal(0, second.HashesComputed);

            File.WriteAllBytes(file, Random(500, 2));
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(1));
            Assert.Equal(ContentHash.OfFile(file), second.HashOf(file));
            Assert.Equal(1, second.HashesComputed);
        }

        [Fact]
        public void RescanKeepsHashesNotSavedYet()
        {
            using var folder = new TempFolder();
            string file = folder.Write("mods/a.png", Random(10, 1));
            var index = new LocalContentIndex(new[] { folder.Sub("mods") }, folder.Sub("cache.json"));
            index.Scan();
            index.HashOf(file);
            index.Scan();
            index.HashOf(file);
            Assert.Equal(1, index.HashesComputed);
        }

        [Fact]
        public void LockedFilesAreSkipped()
        {
            using var folder = new TempFolder();
            byte[] content = Random(10, 1);
            string file = folder.Write("mods/a.png", content);
            var index = new LocalContentIndex(new[] { folder.Sub("mods") }, folder.Sub("cache.json"));
            index.Scan();
            using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Null(index.Find(10, ContentHash.Of(content)));
            }
            Assert.NotNull(index.Find(10, ContentHash.Of(content)));
        }

        [Fact]
        public void FilesInsideTheExcludedFolderAreNotCandidates()
        {
            using var folder = new TempFolder();
            byte[] content = Random(10, 1);
            folder.Write("mods/[MP] X/a.png", content);
            var index = new LocalContentIndex(new[] { folder.Sub("mods") }, folder.Sub("cache.json"));
            index.Scan();
            Assert.Null(index.Find(10, ContentHash.Of(content), excludeFolder: folder.Sub("mods/[MP] X")));
            Assert.NotNull(index.Find(10, ContentHash.Of(content), excludeFolder: folder.Sub("mods/[MP] Y")));
        }

        [Fact]
        public void VanishedFilesLeaveTheCache()
        {
            using var folder = new TempFolder();
            string file = folder.Write("mods/a.png", Random(10, 1));
            string cache = folder.Sub("cache.json");
            var index = new LocalContentIndex(new[] { folder.Sub("mods") }, cache);
            index.HashOf(file);
            File.Delete(file);
            Assert.Null(index.HashOf(file));
            index.Save();
            Assert.DoesNotContain("a.png", File.ReadAllText(cache));
        }

        [Theory]
        [InlineData("isto não é json")]
        [InlineData("{\"format\":2,\"entries\":[]}")]
        [InlineData("{\"format\":1,\"entries\":[{\"path\":\"x\",\"size\":1,\"ticks\":1,\"sha256\":\"ruim\"}]}")]
        [InlineData("{\"format\":1,\"entries\":[{\"path\":\"x\"}]}")]
        public void BrokenCacheIsIgnored(string content)
        {
            using var folder = new TempFolder();
            string file = folder.Write("mods/a.png", Random(10, 1));
            File.WriteAllText(folder.Sub("cache.json"), content);
            var index = new LocalContentIndex(new[] { folder.Sub("mods") }, folder.Sub("cache.json"));
            index.Scan();
            Assert.Equal(ContentHash.OfFile(file), index.HashOf(file));
            Assert.Equal(1, index.HashesComputed);
        }
    }
}
