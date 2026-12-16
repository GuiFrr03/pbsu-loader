using System;
using System.IO;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonMultiplayer.Server.Content;
using PBSLoaderCommonMultiplayer.Server.Visual;
using PBSLoaderCommonMultiplayer.Tests.Content;
using PBSLoaderCommonMultiplayer.Tests.Server;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public class VisualLodTests
    {
        [Fact]
        public void LevelsShrinkMeshesTexturesAndSmallParts()
        {
            using var folder = new TempFolder();
            string raw = RawPackage.Write(folder.Sub("bruto"));
            VisualPackage package = VisualLodBuilder.ReadRaw(raw);

            VisualLodBuilder.WriteLevel(package, raw, 1, folder.Sub("lod1"));
            VisualPackage lod1 = VisualLodBuilder.ReadLevel(folder.Sub("lod1"));
            Assert.Equal(1, lod1.Lod);
            Assert.Equal(new[] { "carroceria", "_tex_brake_" }, lod1.Parts.Select(p => p.Name));
            Assert.True(lod1.Meshes[0].Triangles <= RawPackage.Body.TriangleCount * 0.3 + 2);
            Assert.Equal((32, 32, 6), (lod1.Textures[0].Width, lod1.Textures[0].Height, lod1.Textures[0].Mips));
            Assert.Equal((16, 8, 1), (lod1.Textures[1].Width, lod1.Textures[1].Height, lod1.Textures[1].Mips));

            VisualLodBuilder.WriteLevel(package, raw, 2, folder.Sub("lod2"));
            VisualPackage lod2 = VisualLodBuilder.ReadLevel(folder.Sub("lod2"));
            Assert.Equal(new[] { "carroceria", "_tex_brake_" }, lod2.Parts.Select(p => p.Name));
            Assert.Equal(new[] { 0, 1 }, lod2.Parts.Select(p => p.Mesh));
            Assert.Equal(8, lod2.Textures[0].Width);
            Assert.True(lod2.Meshes[0].Triangles < lod1.Meshes[0].Triangles);
            Assert.Equal(package.Materials.Count, lod2.Materials.Count);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public void AnimatedPartsStayAloneWithTheirMatrixWhileTheRestMerges(int lod)
        {
            using var folder = new TempFolder();
            VisualPackage basePkg = RawPackage.Package();
            float[] wheelMatrix = RawPackage.Scaled(3f, 4);
            VisualPackage pkg = basePkg with
            {
                Parts = new[]
                {
                    new VisualPart("chapa_a", 0, 0, new[] { 0 }, RawPackage.Scaled(6f, 0), null),
                    new VisualPart("chapa_b", 0, 0, new[] { 0 }, RawPackage.Scaled(6f, 20), null),
                    new VisualPart("_wheel_fl_", 0, 1, new[] { 0 }, wheelMatrix, null),
                    new VisualPart("_rdoor_1x1_", 0, 1, new[] { 0 }, RawPackage.Scaled(3f, 8), null),
                    new VisualPart("_display_front_", 0, 1, new[] { 0 }, RawPackage.Scaled(3f, 12), null),
                },
            };
            string raw = RawPackage.Write(folder.Sub("bruto"), pkg);
            VisualLodBuilder.WriteLevel(VisualLodBuilder.ReadRaw(raw), raw, lod, folder.Sub("nivel"));
            VisualPackage level = VisualLodBuilder.ReadLevel(folder.Sub("nivel"));

            Assert.Equal(new[] { "_wheel_fl_", "_rdoor_1x1_", "_display_front_", "s0_m0" }, level.Parts.Select(p => p.Name));
            Assert.Equal(wheelMatrix, level.Parts[0].Matrix);
            Assert.Equal(MeshMerger.Identity, level.Parts[3].Matrix);
            Assert.Equal(new[] { 0, 0, 0, 1 }, level.Parts.Select(p => p.Mesh));
            Assert.Equal(2, level.Meshes.Count);
        }

        [Theory]
        [InlineData("_wheel_fl_", true)]
        [InlineData("_wheel_suspension_rr_", true)]
        [InlineData("_wheel_caliper_x", true)]
        [InlineData("_ldoor_2x2_", true)]
        [InlineData("_display_back_", true)]
        [InlineData("_scroll_panel1_", true)]
        [InlineData("steering_wheel", false)]
        [InlineData("_doorbutton_rdoor_1x1_", false)]
        [InlineData("carroceria", false)]
        [InlineData(null, false)]
        public void AnimatedPartsAreRecognisedByName(string? name, bool expected) =>
            Assert.Equal(expected, ClassicBusParts.IsAnimatedOnPuppet(name));

        [Fact]
        public void PartWithAnEmptyMeshIsDroppedFromTheFarLevel()
        {
            using var folder = new TempFolder();
            var empty = new MeshData(Array.Empty<float>(), null, null, new[] { Array.Empty<int>() });
            VisualPackage package = RawPackage.Package() with
            {
                Parts = new[] { RawPackage.Package().Parts[0], RawPackage.Package().Parts[0] with { Name = "vazio", Mesh = 1 } },
                Meshes = new[] { RawPackage.Package().Meshes[0], new VisualMeshInfo(0, 0) },
            };
            string raw = RawPackage.Write(folder.Sub("bruto"), package);
            File.WriteAllBytes(Path.Combine(raw, VisualPackageFiles.Mesh(1)), MeshBinary.Write(empty));

            VisualLodBuilder.WriteLevel(VisualLodBuilder.ReadRaw(raw), raw, 2, folder.Sub("lod2"));
            Assert.Equal(new[] { "carroceria" }, VisualLodBuilder.ReadLevel(folder.Sub("lod2")).Parts.Select(p => p.Name));
        }

        [Fact]
        public void WritingALevelReplacesTheOldFolder()
        {
            using var folder = new TempFolder();
            string raw = RawPackage.Write(folder.Sub("bruto"));
            folder.Write("lod1/sobra.txt", new byte[] { 1 });
            VisualLodBuilder.WriteLevel(VisualLodBuilder.ReadRaw(raw), raw, 1, folder.Sub("lod1"));
            Assert.False(File.Exists(folder.Sub("lod1/sobra.txt")));
            Assert.Throws<ArgumentOutOfRangeException>(() => VisualLodBuilder.WriteLevel(VisualLodBuilder.ReadRaw(raw), raw, 0, folder.Sub("x")));
        }

        [Theory]
        [InlineData("lod")]
        [InlineData("vertices")]
        [InlineData("materials")]
        [InlineData("texture")]
        [InlineData("mesh")]
        public void RawPackagesThatDoNotMatchTheirFilesAreRejected(string problem)
        {
            using var folder = new TempFolder();
            VisualPackage package = RawPackage.Package();
            string raw = RawPackage.Write(folder.Sub("bruto"));
            switch (problem)
            {
                case "lod":
                    File.WriteAllBytes(Path.Combine(raw, VisualPackageFiles.Description), VisualPackageJson.Write(package with { Lod = 1 }));
                    break;
                case "vertices":
                    File.WriteAllBytes(Path.Combine(raw, VisualPackageFiles.Description), VisualPackageJson.Write(package with
                    {
                        Meshes = new[] { new VisualMeshInfo(1, 1), package.Meshes[1] },
                    }));
                    break;
                case "materials":
                    File.WriteAllBytes(Path.Combine(raw, VisualPackageFiles.Description), VisualPackageJson.Write(package with
                    {
                        Parts = new[] { package.Parts[0] with { Materials = new[] { 0, 1 } } },
                    }));
                    break;
                case "texture":
                    File.WriteAllBytes(Path.Combine(raw, VisualPackageFiles.Texture(0)), new byte[10]);
                    break;
                case "mesh":
                    File.WriteAllBytes(Path.Combine(raw, VisualPackageFiles.Mesh(1)), new byte[20]);
                    break;
            }
            Assert.Throws<ContentRejectedException>(() => VisualLodBuilder.ReadRaw(raw));
        }

        [Fact]
        public void PrepareTurnsTheRawExportIntoThreeLevels()
        {
            using var mods = new FakeMods();
            ContentCatalog first = ContentPreparer.Prepare(mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow).Catalog!;
            Assert.All(first.Vehicles, v => Assert.Null(v.Visual));
            string busSha = first.Vehicles[0].ManifestSha256;
            RawPackage.Write(Path.Combine(mods.Prepared, VisualPackageFiles.RawRoot, busSha, "Onibus A"));

            var report = new StringWriter();
            ContentCatalog catalog = ContentPreparer.Prepare(mods.Config(), new MemoryLog(), report, () => DateTime.UtcNow).Catalog!;
            CatalogVehicle a = catalog.Vehicles[0];
            Assert.NotNull(a.Visual);
            Assert.Equal(3, a.Visual!.Count);
            Assert.True(a.Visual[2].TotalBytes < a.Visual[1].TotalBytes && a.Visual[1].TotalBytes < a.Visual[0].TotalBytes);
            foreach (CatalogItem level in a.Visual)
            {
                ContentManifest manifest = ManifestJson.Read(File.ReadAllBytes(Path.Combine(mods.Prepared, "manifestos", level.ManifestSha256 + ".json")));
                Assert.Equal(ContentKind.Visual, manifest.Kind);
                Assert.Contains(VisualPackageFiles.Description, manifest.Files.Select(f => f.Path));
            }
            Assert.Null(catalog.Vehicles[1].Visual);
            Assert.Contains("Sem pacote de visualização: Onibus A Sul.ini, Onibus B.ini", report.ToString());
            Assert.Contains("--pbsloadercommonmultiplayer-exportar=", report.ToString());
            Assert.Equal(a.Visual, CatalogJson.Read(File.ReadAllBytes(Path.Combine(mods.Prepared, "catalogo.json"))).Vehicles[0].Visual);
        }

        [Theory]
        [InlineData("malha corrompida")]
        [InlineData("textura faltando")]
        public void BrokenRawExportIsReportedAndLeftOut(string problem)
        {
            using var mods = new FakeMods();
            string busSha = ContentPreparer.Prepare(mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow).Catalog!.Vehicles[0].ManifestSha256;
            string raw = RawPackage.Write(Path.Combine(mods.Prepared, VisualPackageFiles.RawRoot, busSha, "Onibus A"));
            if (problem == "malha corrompida") File.WriteAllBytes(Path.Combine(raw, VisualPackageFiles.Mesh(0)), new byte[3]);
            else File.Delete(Path.Combine(raw, VisualPackageFiles.Texture(1)));

            var report = new StringWriter();
            PrepareResult result = ContentPreparer.Prepare(mods.Config(), new MemoryLog(), report, () => DateTime.UtcNow);
            Assert.NotNull(result.Catalog);
            Assert.Null(result.Catalog!.Vehicles[0].Visual);
            Assert.Contains("Onibus A.ini: pacote de visualização recusado", report.ToString());
            Assert.Contains("Sem pacote de visualização: Onibus A.ini,", report.ToString());
        }

        [Fact]
        public void LeftoverFilesInTheExportAreNotShipped()
        {
            using var mods = new FakeMods();
            string busSha = ContentPreparer.Prepare(mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow).Catalog!.Vehicles[0].ManifestSha256;
            string raw = RawPackage.Write(Path.Combine(mods.Prepared, VisualPackageFiles.RawRoot, busSha, "Onibus A"));
            File.WriteAllBytes(Path.Combine(raw, VisualPackageFiles.Mesh(57)), new byte[] { 1 });

            CatalogItem lod0 = ContentPreparer.Prepare(mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow).Catalog!.Vehicles[0].Visual![0];
            ContentManifest manifest = ManifestJson.Read(File.ReadAllBytes(Path.Combine(mods.Prepared, "manifestos", lod0.ManifestSha256 + ".json")));
            Assert.Equal(VisualPackageFiles.All(RawPackage.Package()).OrderBy(p => p, StringComparer.Ordinal), manifest.Files.Select(f => f.Path));
            Assert.Equal("LOD0", manifest.Name);
        }

        [Fact]
        public void PackageWithoutPartsMakesAnEmptyFarLevel()
        {
            using var folder = new TempFolder();
            string raw = RawPackage.Write(folder.Sub("bruto"), RawPackage.Package() with { Parts = Array.Empty<VisualPart>() });
            VisualLodBuilder.WriteLevel(VisualLodBuilder.ReadRaw(raw), raw, 2, folder.Sub("lod2"));
            Assert.Empty(VisualLodBuilder.ReadLevel(folder.Sub("lod2")).Parts);
        }

        [Fact]
        public void LevelFolderBehindAJunctionIsRefusedWithoutTouchingTheTarget()
        {
            using var mods = new FakeMods();
            using var outside = new TempFolder();
            outside.Write("Onibus A/lod1/segredo.txt", new byte[] { 1 });
            string busSha = ContentPreparer.Prepare(mods.Config(), new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow).Catalog!.Vehicles[0].ManifestSha256;
            RawPackage.Write(Path.Combine(mods.Prepared, VisualPackageFiles.RawRoot, busSha, "Onibus A"));
            Directory.CreateDirectory(Path.Combine(mods.Prepared, ContentPreparer.VisualFolder));
            if (!ContentData.TryCreateJunction(Path.Combine(mods.Prepared, ContentPreparer.VisualFolder, busSha), outside.Path)) return;

            var report = new StringWriter();
            PrepareResult result = ContentPreparer.Prepare(mods.Config(), new MemoryLog(), report, () => DateTime.UtcNow);
            Assert.Null(result.Catalog!.Vehicles[0].Visual);
            Assert.True(File.Exists(outside.Sub("Onibus A/lod1/segredo.txt")));
            Assert.Contains("Onibus A.ini: pacote de visualização recusado", report.ToString());
        }

        [Fact]
        public void ModelMadeOnlyOfSmallPartsKeepsItsLargestPart()
        {
            using var folder = new TempFolder();
            VisualPackage package = RawPackage.Package() with
            {
                Parts = new[]
                {
                    new VisualPart("painel 1", 0, 1, new[] { 0 }, RawPackage.Scaled(0.01f, -100), null),
                    new VisualPart("painel 2", 0, 1, new[] { 0 }, RawPackage.Scaled(0.02f, 100), null),
                    new VisualPart("carroceria", 0, 0, new[] { 0 }, RawPackage.Scaled(0.001f), null),
                },
            };
            string raw = RawPackage.Write(folder.Sub("bruto"), package);
            VisualLodBuilder.WriteLevel(VisualLodBuilder.ReadRaw(raw), raw, 2, folder.Sub("lod2"));
            Assert.Equal(new[] { "painel 2" }, VisualLodBuilder.ReadLevel(folder.Sub("lod2")).Parts.Select(p => p.Name));
        }

        [Fact]
        public void LevelsStripRainAndExtraWipersAndPreserveSkinSlotsInLod2()
        {
            using var folder = new TempFolder();
            VisualPackage package = RawPackage.Package() with
            {
                Parts = new[]
                {
                    new VisualPart("_skin001_frente", 0, 0, new[] { 0 }, RawPackage.Scaled(1f, 0f), null),
                    new VisualPart("_skin001_lateral", 0, 0, new[] { 0 }, RawPackage.Scaled(1f, 3f), null),
                    new VisualPart("_skin002_placa", 0, 0, new[] { 0 }, RawPackage.Scaled(1f, 6f), null),
                    new VisualPart("_transparent__windows_wet_", 0, 0, new[] { 0 }, RawPackage.Scaled(1f, 1f), null),
                    new VisualPart("_wipers2_00_.001", 0, 0, new[] { 0 }, RawPackage.Scaled(1f, 2f), null),
                    new VisualPart("_wipers2_01_.001", 0, 0, new[] { 0 }, RawPackage.Scaled(1f, 2f), null),
                },
            };
            string raw = RawPackage.Write(folder.Sub("bruto"), package);

            VisualLodBuilder.WriteLevel(VisualLodBuilder.ReadRaw(raw), raw, 1, folder.Sub("lod1"));
            VisualPackage lod1 = VisualLodBuilder.ReadLevel(folder.Sub("lod1"));
            Assert.DoesNotContain(lod1.Parts, p => p.Name.Contains("windows_wet"));
            Assert.DoesNotContain(lod1.Parts, p => p.Name.Contains("_wipers2_01_"));
            Assert.Contains(lod1.Parts, p => p.Name == "_wipers2_00_.001");

            VisualLodBuilder.WriteLevel(VisualLodBuilder.ReadRaw(raw), raw, 2, folder.Sub("lod2"));
            VisualPackage lod2 = VisualLodBuilder.ReadLevel(folder.Sub("lod2"));
            Assert.Contains(lod2.Parts, p => ClassicBusParts.SkinSlotOf(p.Name) == "skin001");
            Assert.Contains(lod2.Parts, p => ClassicBusParts.SkinSlotOf(p.Name) == "skin002");
            Assert.Contains(lod2.Parts, p => ClassicBusParts.SkinSlotOf(p.Name) == null);
        }

        [Fact]
        public void Lod2KeepsArticulationPartsSeparateFromRigidBody()
        {
            using var folder = new TempFolder();
            VisualPackage package = RawPackage.Package() with
            {
                Parts = new[]
                {
                    new VisualPart("carroceria", 0, 0, new[] { 0 }, RawPackage.Scaled(1f, 0f), null),
                    new VisualPart("_articulation1_ext", 0, 0, new[] { 0 }, RawPackage.Scaled(1f, 2f), null),
                    new VisualPart("_articulation1_int", 0, 0, new[] { 0 }, RawPackage.Scaled(1f, 2.5f), null),
                    new VisualPart("_articulation1_middle_a", 0, 0, new[] { 0 }, RawPackage.Scaled(1f, 3f), null),
                    new VisualPart("_articulation1_middle_b", 0, 0, new[] { 0 }, RawPackage.Scaled(1f, 3.5f), null),
                },
            };
            string raw = RawPackage.Write(folder.Sub("bruto"), package);
            VisualLodBuilder.WriteLevel(VisualLodBuilder.ReadRaw(raw), raw, 2, folder.Sub("lod2"));
            VisualPackage lod2 = VisualLodBuilder.ReadLevel(folder.Sub("lod2"));
            Assert.Contains(lod2.Parts, p => ClassicBusParts.ArticulationOf(p.Name) == null);
            Assert.Contains(lod2.Parts, p => ClassicBusParts.ArticulationOf(p.Name) == new ArticulationPart(0, 1, false));
            Assert.Contains(lod2.Parts, p => ClassicBusParts.ArticulationOf(p.Name) == new ArticulationPart(0, 1, true));
        }

        [Fact]
        public void VisualKindHasItsOwnName()
        {
            Assert.Equal("visual", ManifestJson.KindName(ContentKind.Visual));
            Assert.Equal("bus", ManifestJson.KindName(ContentKind.Bus));
            Assert.Equal("map", ManifestJson.KindName(ContentKind.Map));
        }
    }
}
