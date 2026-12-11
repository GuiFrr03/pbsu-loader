using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Server.Content;
using PBSLoaderCommonMultiplayer.Tests.Content;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Server
{
    public class CatalogSnapshotTests
    {
        [Fact]
        public void SnapshotFollowsTheFileAtMostOncePerRecheck()
        {
            using var folder = new TempFolder();
            long now = 0;
            var snapshot = new CatalogSnapshot(folder.Path, () => now);
            Assert.Null(snapshot.Current);

            byte[] first = { 1, 2, 3 };
            string path = folder.Write(CatalogJson.FileName, first);
            Assert.Null(snapshot.Current);
            now += CatalogSnapshot.RecheckMs;
            CatalogVersion? version = snapshot.Current;
            Assert.Equal(first, version!.Bytes);
            Assert.Equal(SHA256.HashData(first), version.Digest);
            Assert.Same(version, snapshot.Latest);

            byte[] second = { 4, 5, 6, 7 };
            File.WriteAllBytes(path, second);
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(1));
            Assert.Same(version, snapshot.Current);
            now += CatalogSnapshot.RecheckMs;
            Assert.Equal(second, snapshot.Current!.Bytes);
            Assert.Same(snapshot.Current, snapshot.Current);

            now += CatalogSnapshot.RecheckMs;
            File.Delete(path);
            Assert.Null(snapshot.Current);
        }

        [Fact]
        public void ALockedCatalogKeepsThePreviousCopy()
        {
            using var folder = new TempFolder();
            long now = 0;
            string path = folder.Write(CatalogJson.FileName, new byte[] { 1 });
            var snapshot = new CatalogSnapshot(folder.Path, () => now);
            CatalogVersion? first = snapshot.Current;

            File.WriteAllBytes(path, new byte[] { 2, 3 });
            now += CatalogSnapshot.RecheckMs;
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Same(first, snapshot.Current);
            }
            now += CatalogSnapshot.RecheckMs;
            Assert.Equal(new byte[] { 2, 3 }, snapshot.Current!.Bytes);
        }

        [Fact]
        public void OversizedCatalogIsNotServed()
        {
            using var folder = new TempFolder();
            folder.Write(CatalogJson.FileName, new byte[CatalogJson.MaxBytes + 1]);
            Assert.Null(new CatalogSnapshot(folder.Path).Current);
        }

        [Fact]
        public void SessionAnnouncesTheDigestInInfoAndChallenge()
        {
            var h = new SessionHarness();
            byte[] digest = Enumerable.Repeat((byte)7, 32).ToArray();
            Assert.Null(InfoResponse.Decode(h.Session.AnswerInfoRequest(SessionHarness.Address(9), new InfoRequest(1).Encode(), h.Now)).CatalogSha256);

            h.Session.CatalogDigest = () => digest;
            Assert.Equal(digest, InfoResponse.Decode(h.Session.AnswerInfoRequest(SessionHarness.Address(8), new InfoRequest(1).Encode(), h.Now)).CatalogSha256);
            int peer = h.Connect();
            Assert.Equal(digest, Challenge.Decode(h.Transport.To(peer, MessageType.Challenge).Single()).CatalogSha256);
        }
    }
}
