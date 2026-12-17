using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonMultiplayer.Tests.Content;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public class SignFolderTests
    {
        [Fact]
        public void ReadImagesKeepsOnlyKnownNamesWithReadableSize()
        {
            using var folder = new TempFolder();
            folder.Write("1.png", ContentData.PngHeader(256, 64));
            folder.Write("lona.png", ContentData.PngHeader(512, 128, seed: 2));
            folder.Write("placa3.png", ContentData.PngHeader(128, 32, seed: 3));
            folder.Write("scrollPanel1.png", ContentData.PngHeader(128, 32, seed: 4));
            folder.Write("fundo.png", ContentData.PngHeader(128, 32, seed: 7));
            folder.Write("2.png", ContentData.Random(300, 5));
            folder.Write("3.png", ContentData.PngHeader(9000, 64, seed: 6));

            Dictionary<string, byte[]>? images = SignFolder.ReadImages(folder.Path, CancellationToken.None);

            Assert.NotNull(images);
            Assert.Equal(new[] { "1.png", "lona.png", "placa3.png", "scrollPanel1.png" }, Sorted(images!.Keys));
        }

        [Fact]
        public void ReadImagesSkipsFilesAboveThePackageLimit()
        {
            using var folder = new TempFolder();
            byte[] huge = new byte[SignPackage.MaxImageBytes + 1];
            ContentData.PngHeader(64, 64).CopyTo(huge, 0);
            folder.Write("1.png", huge);

            Assert.Null(SignFolder.ReadImages(folder.Path, CancellationToken.None));
        }

        [Fact]
        public void ReadImagesReturnsNullForAFolderWithoutImages()
        {
            using var folder = new TempFolder();
            folder.Write("intercity.txt", new byte[] { 1 });

            Assert.Null(SignFolder.ReadImages(folder.Path, CancellationToken.None));
        }

        [Fact]
        public void ReadImagesStopsWhenCancelled()
        {
            using var folder = new TempFolder();
            folder.Write("1.png", ContentData.PngHeader(64, 64));
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();

            Assert.Throws<OperationCanceledException>(() => SignFolder.ReadImages(folder.Path, cancelled.Token));
        }

        [Fact]
        public void FingerprintChangesWhenAnImageIsReplacedAndIgnoresOtherFiles()
        {
            using var folder = new TempFolder();
            Assert.Equal("", SignFolder.Fingerprint(folder.Path));

            string image = folder.Write("1.png", ContentData.PngHeader(64, 64));
            string first = SignFolder.Fingerprint(folder.Path);
            folder.Write("notas.txt", new byte[] { 1, 2 });
            Assert.Equal(first, SignFolder.Fingerprint(folder.Path));

            folder.Write("1.png", ContentData.PngHeader(64, 64, size: 400));
            File.SetLastWriteTimeUtc(image, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            Assert.NotEqual(first, SignFolder.Fingerprint(folder.Path));
            Assert.StartsWith("1.png:400:", SignFolder.Fingerprint(folder.Path));
        }

        [Fact]
        public void CustomSignNameIsAValidSignTakenFromTheHash()
        {
            byte[] sha = SHA256.HashData(new byte[] { 1, 2, 3 });

            string name = SignFolder.CustomSignName(sha);

            Assert.Equal(SignFolder.CustomSignPrefix + Convert.ToHexString(sha)[..12].ToLowerInvariant(), name);
            Assert.True(TextRules.IsSafeFileName(name));
            Assert.True(TextRules.IsValidSign(name));
        }

        [Fact]
        public void CustomSignNameRejectsAShortHash()
        {
            Assert.Throws<ArgumentException>(() => SignFolder.CustomSignName(new byte[] { 1, 2 }));
        }

        [Fact]
        public void PackageAcceptsTheGameCustomSignNames()
        {
            var files = new Dictionary<string, byte[]> { ["lona.png"] = new byte[] { 1 }, ["placa3.png"] = new byte[] { 2 } };

            Dictionary<string, byte[]>? unpacked = SignPackage.Unpack(SignPackage.Pack(files));

            Assert.Equal(new[] { "lona.png", "placa3.png" }, Sorted(unpacked!.Keys));
        }

        static string[] Sorted(IEnumerable<string> names)
        {
            var list = new List<string>(names);
            list.Sort(StringComparer.OrdinalIgnoreCase);
            return list.ToArray();
        }
    }
}
