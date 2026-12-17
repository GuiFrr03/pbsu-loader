using System;
using System.Collections.Generic;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonMultiplayer.Protocol.Wire;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public class SignPackageTests
    {
        static Dictionary<string, byte[]> SampleFiles() => new(StringComparer.OrdinalIgnoreCase)
        {
            ["2.png"] = new byte[] { 9, 8, 7 },
            ["1.png"] = new byte[] { 1, 2, 3, 4 },
            ["placa1.png"] = new byte[] { 5 },
        };

        [Fact]
        public void PackAndUnpackRoundTripsAllowedImages()
        {
            byte[]? package = SignPackage.Pack(SampleFiles());

            Dictionary<string, byte[]>? files = SignPackage.Unpack(package);

            Assert.NotNull(files);
            Assert.Equal(3, files!.Count);
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, files["1.png"]);
            Assert.Equal(new byte[] { 9, 8, 7 }, files["2.png"]);
            Assert.Equal(new byte[] { 5 }, files["placa1.png"]);
        }

        [Fact]
        public void PackIsIndependentOfInsertionOrder()
        {
            var reversed = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, byte[]> file in SampleFiles().Reverse()) reversed[file.Key] = file.Value;

            Assert.Equal(SignPackage.Pack(SampleFiles()), SignPackage.Pack(reversed));
        }

        [Theory]
        [InlineData(DisplaySlot.BackDigital, "capelinhaDigital.png")]
        [InlineData(DisplaySlot.RouteCloth, "lonaLinha.png")]
        [InlineData(DisplaySlot.DestinationCloth, "lonaDestino.png")]
        [InlineData(DisplaySlot.RoutePlate, "capelinhaPVC.png")]
        [InlineData(DisplaySlot.SidePlate, "placa1.png")]
        [InlineData(DisplaySlot.FrontPlate1, "placa2.png")]
        [InlineData(DisplaySlot.FrontPlate2, "placa3.png")]
        [InlineData(DisplaySlot.Scroll1, "scrollPanel1.png")]
        [InlineData(DisplaySlot.Scroll3, "scrollPanel3.png")]
        public void EachSignKindReadsTheGamesImage(DisplaySlot slot, string expected) =>
            Assert.Equal(expected, SignPackage.FileFor(slot));

        [Fact]
        public void LedFramesNeverFallBackToClothImages()
        {
            Assert.Null(SignPackage.FileFor(DisplaySlot.FrontDigital));
            Assert.DoesNotContain(SignPackage.FrontFiles, name => name.StartsWith("lona", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void WireNamesStayTheOnesOlderClientsAccept()
        {
            // Um nome a mais aqui faz a 0.10.2 recusar o pacote inteiro numa sala com versões misturadas.
            string[] olderClients =
            {
                "1.png", "2.png", "3.png", "lonaDestino.png", "lona.png", "1.jpg", "2.jpg", "3.jpg",
                "capelinhaDigital.png", "lonaLinha.png", "capelinhaPVC.png", "placa1.png", "placa2.png", "placa3.png",
            };

            Assert.True(SignPackage.AllowedFiles.All(olderClients.Contains));
            Assert.Contains("scrollPanel2.png", SignPackage.LocalFiles);
            Assert.DoesNotContain("scrollPanel2.png", SignPackage.AllowedFiles);
        }

        [Fact]
        public void PackLeavesLocalOnlyImagesOut()
        {
            var files = new Dictionary<string, byte[]> { ["1.png"] = new byte[] { 1 }, ["scrollPanel1.png"] = new byte[] { 2 } };

            Assert.Equal(new[] { "1.png" }, SignPackage.Unpack(SignPackage.Pack(files))!.Keys);
        }

        [Fact]
        public void PackDropsUnknownEmptyAndOversizedFiles()
        {
            var files = new Dictionary<string, byte[]>
            {
                ["1.png"] = new byte[] { 1 },
                ["script.dll"] = new byte[] { 1 },
                ["../1.png"] = new byte[] { 1 },
                ["2.png"] = Array.Empty<byte>(),
                ["3.png"] = new byte[SignPackage.MaxImageBytes + 1],
            };

            Dictionary<string, byte[]>? unpacked = SignPackage.Unpack(SignPackage.Pack(files));

            Assert.Equal(new[] { "1.png" }, unpacked!.Keys);
        }

        [Fact]
        public void PackReturnsNullWithoutUsableImagesOrAboveThePackageLimit()
        {
            Assert.Null(SignPackage.Pack(new Dictionary<string, byte[]> { ["readme.txt"] = new byte[] { 1 } }));

            var huge = new Dictionary<string, byte[]>
            {
                ["1.png"] = new byte[SignPackage.MaxImageBytes],
                ["2.png"] = new byte[SignPackage.MaxImageBytes],
                ["3.png"] = new byte[SignPackage.MaxImageBytes],
                ["placa1.png"] = new byte[1],
            };
            Assert.Null(SignPackage.Pack(huge));
        }

        [Fact]
        public void UnpackRejectsMalformedPackages()
        {
            byte[] valid = SignPackage.Pack(SampleFiles())!;

            Assert.Null(SignPackage.Unpack(ReadOnlySpan<byte>.Empty));
            Assert.Null(SignPackage.Unpack(valid.AsSpan(0, valid.Length - 1)));
            Assert.Null(SignPackage.Unpack(valid.Concat(new byte[] { 0 }).ToArray()));

            byte[] wrongVersion = (byte[])valid.Clone();
            wrongVersion[0] = SignPackage.FormatVersion + 1;
            Assert.Null(SignPackage.Unpack(wrongVersion));

            Assert.Null(SignPackage.Unpack(new byte[] { SignPackage.FormatVersion, 0 }));
            Assert.Null(SignPackage.Unpack(new byte[] { SignPackage.FormatVersion, 200 }));
        }

        [Fact]
        public void UnpackRejectsForbiddenDuplicateAndEmptyEntries()
        {
            Assert.Null(SignPackage.Unpack(Handmade(("evil.dll", new byte[] { 1 }))));
            Assert.Null(SignPackage.Unpack(Handmade(("1.png", new byte[] { 1 }), ("1.PNG", new byte[] { 2 }))));
            Assert.Null(SignPackage.Unpack(Handmade(("1.png", Array.Empty<byte>()))));
        }

        [Fact]
        public void SignOfferRoundTripsAndValidatesOnDecode()
        {
            byte[] sha = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

            SignOffer offer = SignOffer.Decode(new SignOffer(5, "Linha 101", sha, 4096).Encode());

            Assert.Equal(5, offer.PlayerId);
            Assert.Equal("Linha 101", offer.Sign);
            Assert.Equal(sha, offer.PackageSha256);
            Assert.Equal(4096u, offer.TotalBytes);

            Assert.Throws<ArgumentException>(() => new SignOffer(0, "x", new byte[5], 1).Encode());
            Assert.Throws<MalformedPacketException>(() => SignOffer.Decode(new SignOffer(0, "ok", sha, 0).Encode()));
            Assert.Throws<MalformedPacketException>(() => SignOffer.Decode(new SignOffer(0, "ok", sha, (uint)SignPackage.MaxPackageBytes + 1).Encode()));
            Assert.Throws<MalformedPacketException>(() => SignOffer.Decode(new SignOffer(0, "../fora", sha, 10).Encode()));
            Assert.Throws<MalformedPacketException>(() => SignOffer.Decode(new SignOffer(0, "", sha, 10).Encode()));
        }

        static byte[] Handmade(params (string Name, byte[] Data)[] files)
        {
            var writer = new PacketWriter().WriteByte(SignPackage.FormatVersion).WriteByte((byte)files.Length);
            foreach ((string name, byte[] data) in files)
                writer.WriteString(name, 32).WriteUInt32((uint)data.Length).WriteBytes(data);
            return writer.ToArray();
        }
    }
}
