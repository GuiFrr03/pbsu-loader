using System;
using System.IO;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonMultiplayer.Tests.Content;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public class ClassicBusLightsTests
    {
        [Theory]
        [InlineData("_tex_brake_", "brake")]
        [InlineData("_t1_tex_left_blinker_", "left_blinker")]
        [InlineData("lanterna_TEX_Brake2_x", "brake2")]
        [InlineData("_tex_light_12_", "light_12")]
        [InlineData("_tex_electric_", "electric")]
        [InlineData("_tex_foo_ _tex_reverse_", "reverse")]
        [InlineData("_tex_stop_request_", "stop_request")]
        [InlineData("_tex_light_1234_", null)]
        [InlineData("_tex_light__", null)]
        [InlineData("_tex_light_3", null)]
        [InlineData("_tex_brake", null)]
        [InlineData("_tex_", null)]
        [InlineData("carroceria", null)]
        public void MarksComeFromTheObjectName(string name, string? mark)
        {
            Assert.Equal(mark, ClassicBusLights.MarkOf(name));
            if (mark != null) Assert.True(VisualPackageJson.IsLightMark(mark));
        }

        [Fact]
        public void StopRequestHasItsOwnLitTexture()
        {
            Assert.Equal("stopRequestLightsOn", ClassicBusLights.LitTextureKey("stop_request"));
            Assert.Equal("externalLightsOn", ClassicBusLights.LitTextureKey("brake"));
        }

        [Fact]
        public void LitTextureIsFoundInsideTheBusFolder()
        {
            using var buses = new TempFolder();
            string lit = buses.Write("Onibus A/textures/Lanternas_N.png", new byte[] { 1 });
            buses.Write("Onibus A/tex/Outra.png", new byte[] { 1 });
            buses.Write("Fora.png", new byte[] { 1 });

            ClassicModIni ini = ClassicModIni.Parse("[config]\nbaseDir=Onibus A\n[specialTextures]\nexternalLightsOn=Lanternas_N.png\n");
            Assert.Equal(Path.GetFullPath(lit), ClassicBusLights.LitTexturePath(buses.Path, ini, "brake"));
            Assert.Null(ClassicBusLights.LitTexturePath(buses.Path, ini, "stop_request"));

            ClassicModIni custom = ClassicModIni.Parse("[config]\nbaseDir=Onibus A\n[folders]\ntextures=tex\n[specialTextures]\nexternalLightsOn=Outra.png\n");
            Assert.NotNull(ClassicBusLights.LitTexturePath(buses.Path, custom, "brake"));

            Assert.Null(ClassicBusLights.LitTexturePath(buses.Path,
                ClassicModIni.Parse("[config]\nbaseDir=Onibus A\n[specialTextures]\nexternalLightsOn=Falta.png\n"), "brake"));
            Assert.Null(ClassicBusLights.LitTexturePath(buses.Path,
                ClassicModIni.Parse("[config]\nbaseDir=Onibus A\n[specialTextures]\nexternalLightsOn=../../Fora.png\n"), "brake"));
            Assert.Null(ClassicBusLights.LitTexturePath(buses.Path,
                ClassicModIni.Parse("[specialTextures]\nexternalLightsOn=Lanternas_N.png\n"), "brake"));
        }

        [Fact]
        public void LitTextureThroughALinkIsRefused()
        {
            using var buses = new TempFolder();
            using var outside = new TempFolder();
            outside.Write("textures/Lanternas_N.png", new byte[] { 1 });
            try
            {
                Directory.CreateSymbolicLink(buses.Sub("Onibus A"), outside.Path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;
            }
            ClassicModIni ini = ClassicModIni.Parse("[config]\nbaseDir=Onibus A\n[specialTextures]\nexternalLightsOn=Lanternas_N.png\n");
            Assert.Null(ClassicBusLights.LitTexturePath(buses.Path, ini, "brake"));
        }
    }

    public class RawVisualExportTests
    {
        static readonly string Sha = new('a', 64);

        [Fact]
        public void RawFolderIsShaAndIdWithoutIni()
        {
            string folder = VisualPackageFiles.RawFolder("prep", Sha, "Onibus A.ini");
            Assert.Equal(Path.Combine(Path.GetFullPath("prep"), VisualPackageFiles.RawRoot, Sha, "Onibus A"), folder);
            Assert.Throws<ContentRejectedException>(() => VisualPackageFiles.RawFolder("prep", "xyz", "Onibus A.ini"));
            Assert.Throws<ContentRejectedException>(() => VisualPackageFiles.RawFolder("prep", Sha, "../Onibus.ini"));
            Assert.Throws<ContentRejectedException>(() => VisualPackageFiles.RawFolder("prep", Sha, "a/b.ini"));
            Assert.Throws<ContentRejectedException>(() => VisualPackageFiles.RawFolder("prep", Sha, ".ini"));
            Assert.Throws<ContentRejectedException>(() => VisualPackageFiles.RawFolder("prep", Sha, "Bus..ini"));
            Assert.Throws<ContentRejectedException>(() => VisualPackageFiles.RawFolder("prep", Sha, "Onibus A.txt"));
            Assert.EndsWith("Onibus B", VisualPackageFiles.RawFolder("prep", Sha, "Onibus B.INI"));
        }

        [Fact]
        public void RawFolderThroughALinkIsRefused()
        {
            using var prepared = new TempFolder();
            using var outside = new TempFolder();
            Directory.CreateDirectory(prepared.Sub(VisualPackageFiles.RawRoot));
            try
            {
                Directory.CreateSymbolicLink(prepared.Sub(Path.Combine(VisualPackageFiles.RawRoot, Sha)), outside.Path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return;
            }
            Assert.Throws<ContentRejectedException>(() => VisualPackageFiles.RawFolder(prepared.Path, Sha, "Onibus A.ini"));
        }

        [Theory]
        [InlineData("carroceria", true)]
        [InlineData("", false)]
        [InlineData(null, false)]
        [InlineData("a​b", false)]
        public void NamesMustBeVisibleText(string? name, bool valid) => Assert.Equal(valid, VisualPackageJson.IsValidName(name));

        [Fact]
        public void LongNamesAreInvalid() => Assert.False(VisualPackageJson.IsValidName(new string('x', VisualPackageJson.MaxNameBytes + 1)));

        static int AddTexture(RawVisualExport export, int size, TextureCodec codec, int mips) =>
            export.AddTexture(size, size, codec, mips, new byte[TextureMips.ChainBytes(size, size, codec, mips)]);

        [Fact]
        public void CommitWritesAPackageThatReadsBackAndReplacesTheOldOne()
        {
            using var temp = new TempFolder();
            string target = temp.Sub("Onibus A");
            temp.Write("Onibus A/sobra.txt", new byte[] { 1 });

            VisualPackage expected = RawPackage.Package();
            using (var export = new RawVisualExport(target))
            {
                Assert.Equal(0, export.AddMesh(RawPackage.Body));
                Assert.Equal(1, export.AddMesh(RawPackage.Detail));
                Assert.Equal(0, AddTexture(export, 64, TextureCodec.Dxt1, 7));
                Assert.Equal(1, export.AddTexture(16, 8, TextureCodec.Dxt5, 1, new byte[TextureMips.ChainBytes(16, 8, TextureCodec.Dxt5, 1)]));
                Assert.Equal(2, export.Meshes.Count);
                Assert.Equal(2, export.Textures.Count);
                export.Commit(expected.Sections, expected.Parts, expected.Materials);
                Assert.Throws<InvalidOperationException>(() => export.Commit(expected.Sections, expected.Parts, expected.Materials));
            }

            Assert.False(Directory.Exists(target + ".parcial"));
            Assert.False(File.Exists(Path.Combine(target, "sobra.txt")));
            VisualPackage read = VisualPackageJson.Read(File.ReadAllBytes(Path.Combine(target, VisualPackageFiles.Description)));
            Assert.Equal(expected.Meshes, read.Meshes);
            Assert.Equal(expected.Textures, read.Textures);
            Assert.Equal(expected.Parts.Select(p => p.Light), read.Parts.Select(p => p.Light));
            Assert.Equal(MeshBinary.Write(RawPackage.Body), File.ReadAllBytes(Path.Combine(target, VisualPackageFiles.Mesh(0))));
            Assert.Equal(VisualPackageFiles.All(read).OrderBy(f => f), Directory.GetFiles(target).Select(Path.GetFileName).OrderBy(f => f));
        }

        [Fact]
        public void AnExportThatIsNotCommittedLeavesTheOldPackageAlone()
        {
            using var temp = new TempFolder();
            string target = temp.Sub("Onibus A");
            temp.Write("Onibus A/antigo.txt", new byte[] { 1 });
            temp.Write("Onibus A.parcial/sobra.txt", new byte[] { 1 });

            VisualPackage package = RawPackage.Package();
            using (var export = new RawVisualExport(target))
            {
                Assert.False(File.Exists(target + ".parcial/sobra.txt"));
                export.AddMesh(RawPackage.Body);
                Assert.Throws<ContentRejectedException>(() => export.Commit(package.Sections, package.Parts, package.Materials));
            }

            Assert.False(Directory.Exists(target + ".parcial"));
            Assert.True(File.Exists(Path.Combine(target, "antigo.txt")));
        }

        [Fact]
        public void AFailedSwapPutsTheOldPackageBack()
        {
            using var temp = new TempFolder();
            string target = temp.Sub("Onibus A");
            temp.Write("Onibus A/antigo.txt", new byte[] { 1 });
            temp.Write("Onibus A.anterior/sobra.txt", new byte[] { 1 });

            VisualPackage package = RawPackage.Package();
            using (var export = new RawVisualExport(target))
            {
                export.AddMesh(RawPackage.Body);
                export.AddMesh(RawPackage.Detail);
                AddTexture(export, 64, TextureCodec.Dxt1, 7);
                export.AddTexture(16, 8, TextureCodec.Dxt5, 1, new byte[TextureMips.ChainBytes(16, 8, TextureCodec.Dxt5, 1)]);
                using (File.Open(Path.Combine(target + ".parcial", VisualPackageFiles.Mesh(0)), FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Assert.ThrowsAny<IOException>(() => export.Commit(package.Sections, package.Parts, package.Materials));
                }
            }

            Assert.True(File.Exists(Path.Combine(target, "antigo.txt")));
            Assert.False(Directory.Exists(target + ".parcial"));
        }

        [Fact]
        public void BadMeshesAndTexturesAreRefusedOnArrival()
        {
            using var temp = new TempFolder();
            using var export = new RawVisualExport(temp.Sub("Onibus A"));
            Assert.Throws<ContentRejectedException>(() => export.AddMesh(new MeshData(new float[] { 0, 0, 0 }, null, null, new[] { new[] { 0, 0, 5 } })));
            Assert.Throws<ContentRejectedException>(() => export.AddTexture(64, 64, TextureCodec.Dxt1, 7, new byte[10]));
            Assert.Throws<ContentRejectedException>(() => AddTexture(export, 6, TextureCodec.Dxt1, 1));
            Assert.Empty(export.Meshes);
            Assert.Empty(export.Textures);
        }
    }
}
