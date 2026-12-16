using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonMultiplayer.Server.Visual;
using PBSLoaderCommonMultiplayer.Tests.Content;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public class LodAndCacheTests
    {
        [Fact]
        public void SliceToMaxSizeCapsPowerOfTwoAndNonPowerOfTwoTextures()
        {
            byte[] pot = new byte[TextureMips.ChainBytes(512, 512, TextureCodec.Dxt1, 10)];
            (byte[] d1, int w1, int h1, int m1) = TextureMips.SliceToMaxSize(pot, 512, 512, TextureCodec.Dxt1, 10, 1, 128);
            Assert.Equal((128, 128, 8), (w1, h1, m1));
            Assert.Equal(TextureMips.ChainBytes(w1, h1, TextureCodec.Dxt1, m1), d1.LongLength);

            // Caso Caio: 2048x2044 (12 mips) -> mip 4 é 128x127, cujos blocos batem em toda a cauda de 128x128 (8 mips).
            byte[] caio = new byte[TextureMips.ChainBytes(2048, 2044, TextureCodec.Dxt5, 12)];
            (byte[] d2, int w2, int h2, int m2) = TextureMips.SliceToMaxSize(caio, 2048, 2044, TextureCodec.Dxt5, 12, 3, 128);
            Assert.Equal((128, 128, 8), (w2, h2, m2));
            Assert.Equal(TextureMips.ChainBytes(w2, h2, TextureCodec.Dxt5, m2), d2.LongLength);

            // Caso Neobus: 1300x1320 (11 mips) -> mip 4 é 81x82, arredondado para 84x84 com 1 mip porque a cauda diverge.
            byte[] neobus = new byte[TextureMips.ChainBytes(1300, 1320, TextureCodec.Dxt1, 11)];
            (byte[] d3, int w3, int h3, int m3) = TextureMips.SliceToMaxSize(neobus, 1300, 1320, TextureCodec.Dxt1, 11, 3, 128);
            Assert.Equal((84, 84, 1), (w3, h3, m3));
            Assert.Equal(TextureMips.ChainBytes(w3, h3, TextureCodec.Dxt1, m3), d3.LongLength);

            // Já pequena com 1 mip devolve cópia intacta; nunca desce abaixo de 4 px.
            byte[] tiny = new byte[TextureMips.ChainBytes(16, 8, TextureCodec.Dxt1, 1)];
            (byte[] d4, int w4, int h4, int m4) = TextureMips.SliceToMaxSize(tiny, 16, 8, TextureCodec.Dxt1, 1, 3, 128);
            Assert.Equal((16, 8, 1), (w4, h4, m4));
            Assert.NotSame(tiny, d4);

            byte[] rect = new byte[TextureMips.ChainBytes(16, 8, TextureCodec.Dxt1, 5)];
            (_, int w5, int h5, int m5) = TextureMips.SliceToMaxSize(rect, 16, 8, TextureCodec.Dxt1, 5, 5, 4);
            Assert.Equal((8, 4, 4), (w5, h5, m5));
        }

        [Fact]
        public void MeshMergerCombinesTransformsAndFlipsMirroredWindingAndNormals()
        {
            var tri = new MeshData(
                new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 },
                new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 },
                new float[] { 0, 0, 1, 0, 0, 1 },
                new[] { new[] { 0, 1, 2 } });

            float[] translated = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 10, 0, 0, 1 };
            float[] mirrored = { -1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };

            IReadOnlyList<MeshData> merged = MeshMerger.Merge(new[]
            {
                new SubMeshPiece(tri, 0, translated),
                new SubMeshPiece(tri, 0, mirrored),
            });

            MeshData one = Assert.Single(merged);
            MeshBinary.Validate(one);
            Assert.Equal(6, one.VertexCount);
            Assert.Equal(2, one.TriangleCount);
            // Primeiro triângulo manteve ordem (0,1,2) e normal +Z; segundo espelhado em X inverteu para (3,5,4) e normal +Z.
            Assert.Equal(new[] { 0, 1, 2, 3, 5, 4 }, one.SubMeshes[0]);
            Assert.Equal(10f, one.Positions[0]);
            Assert.Equal(-1f, one.Positions[4 * 3]);
            Assert.Equal(1f, one.Normals![3 * 3 + 2], 4);
            Assert.Equal(1f, one.Normals[4 * 3 + 2], 4);
        }

        [Fact]
        public void MeshMergerDropsNormalsOrUvsWhenAnyPieceLacksThemAndSkipsEmptySubmeshes()
        {
            var full = new MeshData(new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, new float[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 },
                new float[] { 0, 0, 1, 0, 0, 1 }, new[] { new[] { 0, 1, 2 }, Array.Empty<int>() });
            var bare = new MeshData(new float[] { 2, 0, 0, 3, 0, 0, 2, 1, 0 }, null, null, new[] { new[] { 0, 1, 2 } });

            MeshData merged = Assert.Single(MeshMerger.Merge(new[]
            {
                new SubMeshPiece(full, 1, MeshMerger.Identity),
                new SubMeshPiece(full, 0, MeshMerger.Identity),
                new SubMeshPiece(bare, 0, MeshMerger.Identity),
            }));
            Assert.Null(merged.Normals);
            Assert.Null(merged.Uvs);
            Assert.Equal(2, merged.TriangleCount);
        }

        [Fact]
        public void MeshMergerStartsANewBatchWhenVerticesWouldOverflow()
        {
            int vertices = MeshBinary.MaxVertices / 2 + 3;
            vertices -= vertices % 3;
            var big = new MeshData(new float[vertices * 3], null, null, new[] { Enumerable.Range(0, vertices).ToArray() });

            IReadOnlyList<MeshData> merged = MeshMerger.Merge(new[]
            {
                new SubMeshPiece(big, 0, MeshMerger.Identity),
                new SubMeshPiece(big, 0, MeshMerger.Identity),
            });

            Assert.Equal(2, merged.Count);
            Assert.All(merged, m => Assert.Equal(vertices, m.VertexCount));
        }

        [Fact]
        public void MeshMergerStartsANewBatchWhenIndicesWouldOverflow()
        {
            int indices = MeshBinary.MaxIndicesPerMesh / 2 + 3;
            indices -= indices % 3;
            var dense = new MeshData(new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, null, null,
                new[] { Enumerable.Range(0, indices).Select(i => i % 3).ToArray() });

            IReadOnlyList<MeshData> merged = MeshMerger.Merge(new[]
            {
                new SubMeshPiece(dense, 0, MeshMerger.Identity),
                new SubMeshPiece(dense, 0, MeshMerger.Identity),
            });

            Assert.Equal(2, merged.Count);
            Assert.All(merged, m => Assert.Equal(3, m.VertexCount));
        }

        [Fact]
        public void MeshMergerReplacesADegenerateNormalWithUp()
        {
            var flat = new MeshData(new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, new float[9], null, new[] { new[] { 0, 1, 2 } });

            MeshData merged = Assert.Single(MeshMerger.Merge(new[] { new SubMeshPiece(flat, 0, MeshMerger.Identity) }));

            Assert.Equal(new float[] { 0, 1, 0, 0, 1, 0, 0, 1, 0 }, merged.Normals);
        }

        [Fact]
        public void Lod2MergesPartsBySectionMaterialAndLightAndDropsUnusedResources()
        {
            using var folder = new TempFolder();
            VisualPackage basePkg = RawPackage.Package();
            VisualMaterial unusedMat = basePkg.Materials[0] with { RenderQueue = 2500 };
            VisualPackage pkg = basePkg with
            {
                Parts = new[]
                {
                    new VisualPart("carroceria_a", 0, 0, new[] { 0 }, RawPackage.Scaled(6f, 0), null),
                    new VisualPart("carroceria_b", 0, 0, new[] { 0 }, RawPackage.Scaled(6f, 20), null),
                    new VisualPart("_tex_brake_", 0, 1, new[] { 1 }, RawPackage.Scaled(0.2f, 5), "brake"),
                    new VisualPart("parafuso_inutil", 0, 1, new[] { 2 }, RawPackage.Scaled(0.01f, 0), null),
                },
                Materials = new[] { basePkg.Materials[0], basePkg.Materials[1], unusedMat },
            };
            string raw = RawPackage.Write(folder.Sub("bruto"), pkg);
            VisualLodBuilder.WriteLevel(VisualLodBuilder.ReadRaw(raw), raw, 2, folder.Sub("lod2"));
            VisualPackage lod2 = VisualLodBuilder.ReadLevel(folder.Sub("lod2"));

            // carroceria_a e carroceria_b viraram uma única peça mesclada; a luz ficou separada; material 2 sem uso saiu.
            Assert.Equal(2, lod2.Parts.Count);
            Assert.Equal("s0_m0", lod2.Parts[0].Name);
            Assert.Equal(MeshMerger.Identity, lod2.Parts[0].Matrix);
            Assert.Equal("_tex_brake_", lod2.Parts[1].Name);
            Assert.Equal("brake", lod2.Parts[1].Light);
            Assert.Equal(2, lod2.Materials.Count);
        }

        [Fact]
        public void LodPolicyAppliesHysteresisAcrossEveryDistanceBand()
        {
            // Entrando de longe -> só sobe abaixo do limite de entrada.
            Assert.Equal(DisplayLod.Hidden, EvalOne(420f, DisplayLod.Hidden).DesiredDisplay);
            Assert.Equal(DisplayLod.Lod2, EvalOne(390f, DisplayLod.Hidden).DesiredDisplay);
            Assert.Equal(DisplayLod.Lod2, EvalOne(165f, DisplayLod.Lod2).DesiredDisplay);
            Assert.Equal(DisplayLod.Lod1, EvalOne(140f, DisplayLod.Lod2).DesiredDisplay);
            Assert.Equal(DisplayLod.Lod1, EvalOne(48f, DisplayLod.Lod1).DesiredDisplay);
            Assert.Equal(DisplayLod.Lod0, EvalOne(35f, DisplayLod.Lod1).DesiredDisplay);

            // Afastando -> segura até passar do limite de saída.
            Assert.Equal(DisplayLod.Lod0, EvalOne(50f, DisplayLod.Lod0).DesiredDisplay);
            Assert.Equal(DisplayLod.Lod1, EvalOne(60f, DisplayLod.Lod0).DesiredDisplay);
            Assert.Equal(DisplayLod.Lod1, EvalOne(170f, DisplayLod.Lod1).DesiredDisplay);
            Assert.Equal(DisplayLod.Lod2, EvalOne(190f, DisplayLod.Lod1).DesiredDisplay);
            Assert.Equal(DisplayLod.Lod2, EvalOne(430f, DisplayLod.Lod2).DesiredDisplay);
            Assert.Equal(DisplayLod.Hidden, EvalOne(450f, DisplayLod.Lod2).DesiredDisplay);

            // Sem distância ou valor inválido -> oculto e sem pré-busca de LOD0/LOD1.
            Assert.Equal(DisplayLod.Hidden, EvalOne(null, DisplayLod.Lod2).DesiredDisplay);
            Assert.Equal(DisplayLod.Hidden, EvalOne(float.NaN, DisplayLod.Lod2).DesiredDisplay);
            LodDecision neg = EvalOne(-1f, DisplayLod.Lod2);
            Assert.Equal(DisplayLod.Hidden, neg.DesiredDisplay);
            Assert.False(neg.PrefetchLod0);
            Assert.False(neg.PrefetchLod1);
        }

        [Fact]
        public void LodPolicyCapsSimultaneousLod0AndPrefersCurrentHoldersOnCloseTies()
        {
            var players = new List<LodPlayerInput>();
            for (ushort id = 1; id <= 10; id++)
            {
                bool alreadyLod0 = id == 7;
                float distance = id * 3f; // 3..30 m; jogador 7 (21 m) tem bônus de 5 m -> score 16, entra antes do 6 (18 m).
                players.Add(new LodPlayerInput(id, distance, alreadyLod0 ? DisplayLod.Lod0 : DisplayLod.Lod1, true, true, true));
            }
            IReadOnlyList<LodDecision> decisions = LodPolicy.Evaluate(players, LodSettings.Default with { MaxLod0 = 6 });
            ushort[] lod0Ids = decisions.Where(d => d.DesiredDisplay == DisplayLod.Lod0).Select(d => d.PlayerId).OrderBy(id => id).ToArray();
            Assert.Equal(new ushort[] { 1, 2, 3, 4, 5, 7 }, lod0Ids);
            Assert.All(decisions.Where(d => !lod0Ids.Contains(d.PlayerId)), d =>
            {
                Assert.Equal(DisplayLod.Lod1, d.DesiredDisplay);
                Assert.False(d.PrefetchLod0);
                Assert.True(d.PrefetchLod1);
                Assert.True(d.PrefetchLod2);
            });
            // Com MaxLod0 = 0, ninguém sobe para LOD0.
            Assert.All(LodPolicy.Evaluate(players, LodSettings.Default with { MaxLod0 = 0 }), d => Assert.NotEqual(DisplayLod.Lod0, d.DesiredDisplay));
        }

        [Fact]
        public void LodPolicyFallsBackToBestAvailableLevelAndReportsPrefetch()
        {
            LodDecision want0Only2 = LodPolicy.Evaluate(new[] { new LodPlayerInput(1, 20f, DisplayLod.Placeholder, false, false, true) })[0];
            Assert.Equal(DisplayLod.Lod0, want0Only2.DesiredDisplay);
            Assert.Equal(DisplayLod.Lod2, want0Only2.EffectiveDisplay);
            Assert.True(want0Only2.WantsLod(0) && want0Only2.WantsLod(1) && want0Only2.WantsLod(2));
            Assert.False(want0Only2.WantsLod(9));

            LodDecision want1Only0 = LodPolicy.Evaluate(new[] { new LodPlayerInput(1, 100f, DisplayLod.Lod0, true, false, true) })[0];
            Assert.Equal(DisplayLod.Lod1, want1Only0.DesiredDisplay);
            Assert.Equal(DisplayLod.Lod0, want1Only0.EffectiveDisplay);

            LodDecision want2Nothing = LodPolicy.Evaluate(new[] { new LodPlayerInput(1, 300f, DisplayLod.Placeholder, false, false, false) })[0];
            Assert.Equal(DisplayLod.Lod2, want2Nothing.DesiredDisplay);
            Assert.Equal(DisplayLod.Placeholder, want2Nothing.EffectiveDisplay);
            Assert.False(want2Nothing.PrefetchLod0);
            Assert.True(want2Nothing.PrefetchLod1);

            LodDecision far = LodPolicy.Evaluate(new[] { new LodPlayerInput(1, 700f, DisplayLod.Hidden, true, true, true) })[0];
            Assert.Equal(DisplayLod.Hidden, far.EffectiveDisplay);
            Assert.False(far.PrefetchLod0);
            Assert.False(far.PrefetchLod1);
            Assert.True(far.PrefetchLod2);
        }

        [Fact]
        public void VisualCacheEvictsLeastRecentlyUsedRespectingPinnedAndIgnoringNonHashFolders()
        {
            using var temp = new TempFolder();
            DateTime now = new(2026, 12, 11, 20, 0, 0, DateTimeKind.Utc);
            var cache = new VisualCache(temp.Path, () => now);

            string shaA = new('a', 64);
            string shaB = new('b', 64);
            string shaC = new('c', 64);
            string shaStale = new('d', 64);

            WritePackageBytes(temp, shaA, 1000);
            WritePackageBytes(temp, shaB, 1000);
            WritePackageBytes(temp, shaC, 1000);
            temp.Write($"{ContentRoots.VisualFolder}/.preparo/tmp.bin", new byte[5000]);

            cache.Touch(shaA);
            now = now.AddMinutes(1);
            cache.Touch(shaB);
            now = now.AddMinutes(1);
            cache.Touch(shaC);
            now = now.AddMinutes(1);
            cache.Touch(shaStale);
            // Re-toca A para que B vire o mais antigo.
            now = now.AddMinutes(1);
            cache.Touch(shaA);

            // Recria a instância para testar leitura do acessos.json no disco.
            var reloaded = new VisualCache(temp.Path, () => now);
            CacheTrimReport report = reloaded.EnforceQuota(1500, pinnedSha256: new[] { shaB });

            // B estava pinado; C era o próximo mais antigo e sai; A (1000) + B (1000) = 2000 > 1500, então A também sai? Não: A é o último não-pinado, logo sai para chegar a 1000 <= 1500!
            Assert.Equal(3000, report.BytesBefore);
            Assert.Equal(1000, report.BytesAfter);
            Assert.Equal(2, report.EvictedCount);
            Assert.Equal(2000, report.FreedBytes);
            Assert.True(Directory.Exists(ContentRoots.VisualRoot(temp.Path, shaB)));
            Assert.False(Directory.Exists(ContentRoots.VisualRoot(temp.Path, shaC)));
            Assert.False(Directory.Exists(ContentRoots.VisualRoot(temp.Path, shaA)));
            Assert.True(File.Exists(temp.Sub($"{ContentRoots.VisualFolder}/.preparo/tmp.bin")));
        }

        [Fact]
        public void VisualCacheHandlesMissingCorruptIndexNegativeQuotaAndJunctions()
        {
            using var temp = new TempFolder();
            using var outside = new TempFolder();
            outside.Write("segredo.txt", new byte[2000]);

            var cache = new VisualCache(temp.Path);
            Assert.Equal(new CacheTrimReport(0, 0, 0, 0), cache.EnforceQuota(1000));
            Assert.Throws<ArgumentOutOfRangeException>(() => cache.EnforceQuota(-1));
            Assert.Throws<ContentRejectedException>(() => cache.Touch("curto"));

            string shaA = new('1', 64);
            string shaB = new('2', 64);
            string shaLink = new('3', 64);
            WritePackageBytes(temp, shaA, 1000);
            WritePackageBytes(temp, shaB, 1000);
            Directory.SetLastWriteTimeUtc(ContentRoots.VisualRoot(temp.Path, shaA), new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            Directory.SetLastWriteTimeUtc(ContentRoots.VisualRoot(temp.Path, shaB), new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));

            // Índice corrompido cai para a data da pasta.
            temp.Write($"{ContentRoots.VisualFolder}/{VisualCache.IndexFileName}", System.Text.Encoding.UTF8.GetBytes("{quebrado"));
            ContentData.TryCreateJunction(ContentRoots.VisualRoot(temp.Path, shaLink), outside.Path);

            var fresh = new VisualCache(temp.Path);
            CacheTrimReport report = fresh.EnforceQuota(1200);
            Assert.Equal(1, report.EvictedCount);
            Assert.False(Directory.Exists(ContentRoots.VisualRoot(temp.Path, shaA)));
            Assert.True(Directory.Exists(ContentRoots.VisualRoot(temp.Path, shaB)));
            Assert.True(File.Exists(outside.Sub("segredo.txt")));
        }

        [Fact]
        public void VisualDownloadReturnsLimitsForEachLodAndRejectsInvalidLod()
        {
            Assert.Equal(VisualDownload.MaxLod0Bytes, VisualDownload.MaxBytesForLod(0));
            Assert.Equal(VisualDownload.MaxLod1Bytes, VisualDownload.MaxBytesForLod(1));
            Assert.Equal(VisualDownload.MaxLod2Bytes, VisualDownload.MaxBytesForLod(2));
            Assert.Throws<ArgumentOutOfRangeException>(() => VisualDownload.MaxBytesForLod(3));
            Assert.Throws<ArgumentOutOfRangeException>(() => VisualDownload.MaxBytesForLod(-1));
        }

        static LodDecision EvalOne(float? distance, DisplayLod current) =>
            LodPolicy.Evaluate(new[] { new LodPlayerInput(1, distance, current, true, true, true) })[0];

        static void WritePackageBytes(TempFolder temp, string sha, int size) =>
            temp.Write($"{ContentRoots.VisualFolder}/{sha}/dados.bin", new byte[size]);
    }
}
