using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Content;
using PBSLoaderCommonMultiplayer.Server.Visual;
using PBSLoaderCommonMultiplayer.Tests.Content;
using PBSLoaderCommonMultiplayer.Tests.Server;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public class HeadlessBusExporterTests
    {
        // Constrói um arquivo .3ds binário mínimo e válido com materiais, objetos, vértices, faces, UVs e grupos de material.
        static byte[] BuildSynthetic3ds(
            IEnumerable<(string Name, byte R, byte G, byte B, ushort TransparencyPercent, string? Texture)> materials,
            IEnumerable<(string Name, float[] VerticesXyz, ushort[] FacesAbc, float[] Uvs, (string Material, ushort[] FaceIndices)[] Groups)> objects)
        {
            byte[] Chunk(ushort id, byte[] payload)
            {
                using var ms = new MemoryStream();
                using var w = new BinaryWriter(ms, Encoding.Latin1, leaveOpen: true);
                w.Write(id);
                w.Write((uint)(6 + payload.Length));
                w.Write(payload);
                return ms.ToArray();
            }

            byte[] Concat(params byte[][] parts)
            {
                int total = parts.Sum(p => p.Length);
                var result = new byte[total];
                int offset = 0;
                foreach (byte[] part in parts)
                {
                    Buffer.BlockCopy(part, 0, result, offset, part.Length);
                    offset += part.Length;
                }
                return result;
            }

            byte[] NullStr(string s) => Encoding.Latin1.GetBytes(s + "\0");

            var editorParts = new List<byte[]>();
            foreach (var mat in materials)
            {
                var matParts = new List<byte[]>
                {
                    Chunk(0xA000, NullStr(mat.Name)),
                    Chunk(0xA020, Chunk(0x0011, new[] { mat.R, mat.G, mat.B })),
                    Chunk(0xA050, Chunk(0x0030, BitConverter.GetBytes(mat.TransparencyPercent))),
                };
                if (mat.Texture != null)
                    matParts.Add(Chunk(0xA200, Chunk(0xA300, NullStr(mat.Texture))));
                editorParts.Add(Chunk(0xAFFF, Concat(matParts.ToArray())));
            }

            foreach (var obj in objects)
            {
                int vCount = obj.VerticesXyz.Length / 3;
                byte[] vertsPayload;
                using (var ms = new MemoryStream())
                using (var w = new BinaryWriter(ms))
                {
                    w.Write((ushort)vCount);
                    foreach (float f in obj.VerticesXyz) w.Write(f);
                    vertsPayload = ms.ToArray();
                }

                var subChunks = new List<byte[]> { Chunk(0x4110, vertsPayload) };

                if (obj.Uvs != null)
                {
                    using var ms = new MemoryStream();
                    using (var w = new BinaryWriter(ms))
                    {
                        w.Write((ushort)(obj.Uvs.Length / 2));
                        foreach (float f in obj.Uvs) w.Write(f);
                    }
                    subChunks.Add(Chunk(0x4140, ms.ToArray()));
                }

                int fCount = obj.FacesAbc.Length / 3;
                var groupChunks = new List<byte[]>();
                foreach (var g in obj.Groups)
                {
                    using var ms = new MemoryStream();
                    using (var w = new BinaryWriter(ms, Encoding.Latin1))
                    {
                        w.Write(NullStr(g.Material));
                        w.Write((ushort)g.FaceIndices.Length);
                        foreach (ushort fi in g.FaceIndices) w.Write(fi);
                    }
                    groupChunks.Add(Chunk(0x4130, ms.ToArray()));
                }

                byte[] facesHeader;
                using (var ms = new MemoryStream())
                using (var w = new BinaryWriter(ms))
                {
                    w.Write((ushort)fCount);
                    for (int i = 0; i < fCount; i++)
                    {
                        w.Write(obj.FacesAbc[i * 3]);
                        w.Write(obj.FacesAbc[i * 3 + 1]);
                        w.Write(obj.FacesAbc[i * 3 + 2]);
                        w.Write((ushort)7); // flags
                    }
                    facesHeader = ms.ToArray();
                }

                subChunks.Add(Chunk(0x4120, Concat(new[] { facesHeader }.Concat(groupChunks).ToArray())));
                byte[] triMesh = Chunk(0x4100, Concat(subChunks.ToArray()));
                editorParts.Add(Chunk(0x4000, Concat(NullStr(obj.Name), triMesh)));
            }

            byte[] editor = Chunk(0x3D3D, Concat(editorParts.ToArray()));
            return Chunk(0x4D4D, editor);
        }

        // Gera um BMP RGBA 32-bit sem compressão (lido pelo StbImageSharp) com cores distintas no topo e embaixo.
        static byte[] BuildBmp32(int width, int height, byte topR, byte topG, byte topB, byte topA, byte botR, byte botG, byte botB, byte botA)
        {
            int pixelBytes = width * height * 4;
            int fileSize = 54 + pixelBytes;
            using var ms = new MemoryStream(fileSize);
            using var w = new BinaryWriter(ms);
            // BITMAPFILEHEADER (14 bytes)
            w.Write((byte)'B'); w.Write((byte)'M');
            w.Write(fileSize);
            w.Write(0);
            w.Write(54);
            // BITMAPINFOHEADER (40 bytes) — height positivo = bottom-up
            w.Write(40);
            w.Write(width);
            w.Write(height);
            w.Write((ushort)1);
            w.Write((ushort)32);
            w.Write(0);
            w.Write(pixelBytes);
            w.Write(2835); w.Write(2835);
            w.Write(0); w.Write(0);
            for (int y = 0; y < height; y++)
            {
                bool isTopHalf = y >= height / 2;
                byte r = isTopHalf ? topR : botR;
                byte g = isTopHalf ? topG : botG;
                byte b = isTopHalf ? topB : botB;
                byte a = isTopHalf ? topA : botA;
                for (int x = 0; x < width; x++)
                {
                    w.Write(b); w.Write(g); w.Write(r); w.Write(a);
                }
            }
            return ms.ToArray();
        }

        [Fact]
        public void ThreeDsReaderReorientatesVerticesReversesWindingAndReadsMaterials()
        {
            byte[] data = BuildSynthetic3ds(
                new[]
                {
                    ("MatBody", (byte)200, (byte)100, (byte)50, (ushort)0, (string?)"body.bmp"),
                    ("MatGlass", (byte)128, (byte)192, (byte)255, (ushort)60, (string?)null),
                },
                new[]
                {
                    (
                        "Carroceria",
                        new[] { 1f, 2f, 3f, 4f, 5f, 6f, 7f, 8f, 9f },
                        new ushort[] { 0, 1, 2 },
                        new[] { 0f, 0f, 1f, 0f, 0.5f, 1f },
                        new[] { ("MatBody", new ushort[] { 0 }) }
                    ),
                });

            ThreeDsScene scene = ThreeDsReader.Read(data);
            Assert.Equal(2, scene.Materials.Count);
            Assert.Equal("body.bmp", scene.Materials["MatBody"].TextureFile);
            Assert.Equal(0.4f, scene.Materials["MatGlass"].Opacity, 3);

            ThreeDsObject obj = Assert.Single(scene.Objects);
            Assert.Equal("Carroceria", obj.Name);
            // (x, y, z) -> (x, z, y)
            Assert.Equal(new[] { 1f, 3f, 2f, 4f, 6f, 5f, 7f, 9f, 8f }, obj.Mesh.Positions);
            // Winding invertido (c, b, a)
            Assert.Equal(new[] { 2, 1, 0 }, obj.Mesh.SubMeshes[0]);
            Assert.NotNull(obj.Mesh.Normals);
            Assert.NotNull(obj.Mesh.Uvs);
            Assert.Equal("MatBody", obj.MaterialNames[0]);
        }

        [Fact]
        public void ThreeDsReaderRejectsTruncatedAndInvalidHeader()
        {
            Assert.Throws<ContentRejectedException>(() => ThreeDsReader.Read(new byte[] { 1, 2 }));
            Assert.Throws<ContentRejectedException>(() => ThreeDsReader.Read(new byte[] { 0, 0, 10, 0, 0, 0, 0, 0 }));
            Assert.Throws<FileNotFoundException>(() => ThreeDsReader.ReadFile("caminho-que-nao-existe-9999.3ds"));
        }

        [Fact]
        public void DxtEncoderEncodesOpaqueDxt1AndAlphaDxt5WithExactMipChainSize()
        {
            byte[] opaqueBmp = BuildBmp32(18, 10, 255, 0, 0, 255, 0, 0, 255, 255);
            EncodedTexture dxt1 = DxtEncoder.EncodeImageBytes(opaqueBmp, forceAlpha: false);
            Assert.Equal(TextureCodec.Dxt1, dxt1.Codec);
            Assert.Equal(16, dxt1.Width);  // ajustado para múltiplo de 4
            Assert.Equal(8, dxt1.Height);
            Assert.False(dxt1.HasAlpha);
            Assert.Equal(TextureMips.MaxMips(16, 8), dxt1.Mips);
            Assert.Equal(TextureMips.ChainBytes(16, 8, TextureCodec.Dxt1, dxt1.Mips), dxt1.Chain.Length);

            byte[] alphaBmp = BuildBmp32(8, 8, 255, 255, 255, 80, 255, 255, 255, 255);
            EncodedTexture dxt5 = DxtEncoder.EncodeImageBytes(alphaBmp, forceAlpha: false);
            Assert.Equal(TextureCodec.Dxt5, dxt5.Codec);
            Assert.True(dxt5.HasAlpha);
            Assert.Equal(TextureMips.ChainBytes(8, 8, TextureCodec.Dxt5, dxt5.Mips), dxt5.Chain.Length);

            // forceAlpha força DXT5 mesmo com pixels 100% opacos.
            EncodedTexture forced = DxtEncoder.EncodeImageBytes(opaqueBmp, forceAlpha: true);
            Assert.Equal(TextureCodec.Dxt5, forced.Codec);
            Assert.Throws<FileNotFoundException>(() => DxtEncoder.EncodeFile("nao-existe-tex.png"));
        }

        [Fact]
        public void HeadlessExporterBuildsValidPackageFiltersHelpersAndHandlesProtectedModels()
        {
            using var folder = new TempFolder();
            string busesDir = folder.Sub("buses");
            string rawDir = folder.Sub("raw");

            byte[] bodyTex = BuildBmp32(8, 8, 220, 40, 40, 255, 220, 40, 40, 255);
            byte[] litTex = BuildBmp32(8, 8, 255, 220, 40, 255, 255, 220, 40, 255);
            folder.Write("buses/MeuBus/textures/body.bmp", bodyTex);
            folder.Write("buses/MeuBus/textures/luzes_on.bmp", litTex);

            float[] tri = { 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 1f };
            ushort[] face = { 0, 1, 2 };
            float[] uv = { 0f, 0f, 1f, 0f, 0f, 1f };

            byte[] modelBytes = BuildSynthetic3ds(
                new[]
                {
                    ("BodyMat", (byte)255, (byte)255, (byte)255, (ushort)0, (string?)"body.bmp"),
                    ("GlassMat", (byte)200, (byte)220, (byte)255, (ushort)50, (string?)null),
                },
                new[]
                {
                    ("Carroceria_skin001_", tri, face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    ("_t1_CarroceriaTraseira", tri, face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    ("_tex_brake_Lanterna", tri, face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    ("_glass001__transparent_", tri, face, uv, new[] { ("GlassMat", new ushort[] { 0 }) }),
                    ("_wipers1_00_", tri, face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    // Estes devem ser filtrados automaticamente:
                    ("_wipers1_05_", tri, face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    ("_windows_wet_", tri, face, uv, new[] { ("GlassMat", new ushort[] { 0 }) }),
                    ("_meshcollider1_", tri, face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    ("_stand_01_", tri, face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    ("_r1a2_teleport_", tri, face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    ("_anim001_on_", tri, face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                });
            folder.Write("buses/MeuBus/models/bus.3ds", modelBytes);
            folder.Write("buses/MeuBus/models1.txt", Encoding.Latin1.GetBytes("[part1_3ds]\nmodel1=models/bus.3ds\n"));

            ClassicModIni ini = ClassicModIni.Parse(
                "[mod]\nname=Meu Articulado\n[config]\nbaseDir=MeuBus\nmodels1=models1.txt\n[data]\ntemplate=articulated_pusher\n[folders]\ntextures=textures\n[specialTextures]\nexternalLightsOn=luzes_on.bmp\n");

            bool ok = HeadlessBusExporter.TryExport(busesDir, "MeuBus.ini", ini, "MeuBus", rawDir, out string reason);
            Assert.True(ok, reason);

            VisualPackage package = VisualLodBuilder.ReadRaw(rawDir);
            Assert.Equal(2, package.Sections.Count);
            Assert.Equal(5, package.Parts.Count);
            Assert.Contains(package.Parts, p => p.Name == "Carroceria_skin001_" && p.Section == 0);
            Assert.Contains(package.Parts, p => p.Name == "_t1_CarroceriaTraseira" && p.Section == 1);
            Assert.Contains(package.Parts, p => p.Name == "_tex_brake_Lanterna" && p.Light == "brake");
            Assert.Contains(package.Parts, p => p.Name == "_glass001__transparent_");
            Assert.Contains(package.Parts, p => p.Name == "_wipers1_00_");
            Assert.Contains(package.Materials, m => m.LitTexture >= 0);

            // Mod com modelo protegido (.c1) é recusado com aviso claro sem tentar decifrar.
            folder.Write("buses/Protegido/models1.txt", Encoding.Latin1.GetBytes("[part1_3ds]\nmodel1=models/bus.3ds.protonbus.c1\n"));
            ClassicModIni protectedIni = ClassicModIni.Parse("[config]\nbaseDir=Protegido\nmodels1=models1.txt\n");
            Assert.False(HeadlessBusExporter.TryExport(busesDir, "Protegido.ini", protectedIni, "Protegido", folder.Sub("raw2"), out string protectedReason));
            Assert.Contains("protegido", protectedReason, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void PrepareFromZipsGeneratesAllThreeLodsWithoutUnity()
        {
            using var folder = new TempFolder();
            string busesDir = folder.Sub("mods/onibus");
            string mapsDir = folder.Sub("mods/mapas");
            Directory.CreateDirectory(busesDir);
            Directory.CreateDirectory(mapsDir);

            using (ZipArchive mapZip = ZipFile.Open(Path.Combine(mapsDir, "Mapa.zip"), ZipArchiveMode.Create))
            {
                using (Stream s = mapZip.CreateEntry("Mapa.map.txt").Open())
                    s.Write(Encoding.Latin1.GetBytes("[map]\nbaseDir=Mapa\n"));
                using (Stream s = mapZip.CreateEntry("Mapa/a.txt").Open())
                    s.Write(Encoding.UTF8.GetBytes("ok"));
            }

            byte[] tex = BuildBmp32(16, 16, 100, 180, 240, 255, 60, 120, 200, 255);
            byte[] model = BuildSynthetic3ds(
                new[] { ("M1", (byte)255, (byte)255, (byte)255, (ushort)0, (string?)"pintura.bmp") },
                new[]
                {
                    (
                        "Lataria",
                        new[] { -1f, -2f, 0f, 1f, -2f, 0f, 1f, 2f, 2f, -1f, 2f, 2f },
                        new ushort[] { 0, 1, 2, 0, 2, 3 },
                        new[] { 0f, 0f, 1f, 0f, 1f, 1f, 0f, 1f },
                        new[] { ("M1", new ushort[] { 0, 1 }) }
                    ),
                });

            using (ZipArchive busZip = ZipFile.Open(Path.Combine(busesDir, "Urbano.zip"), ZipArchiveMode.Create))
            {
                void Add(string name, byte[] bytes)
                {
                    using Stream s = busZip.CreateEntry(name).Open();
                    s.Write(bytes, 0, bytes.Length);
                }
                Add("Pack/Urbano.ini", Encoding.Latin1.GetBytes("[mod]\nname=Urbano 3DS\n[config]\nbaseDir=Urbano\nmodels1=models1.txt\n[folders]\ntextures=textures\n"));
                Add("Pack/Urbano/models1.txt", Encoding.Latin1.GetBytes("[part1_3ds]\nmodel1=models/urbano.3ds\n"));
                Add("Pack/Urbano/models/urbano.3ds", model);
                Add("Pack/Urbano/textures/pintura.bmp", tex);
            }

            string toml = "[servidor]\nnome = \"ZeroConfig\"\nporta = 7777\n[mapa]\nnome = \"\"\n[conteudo]\nauto_preparar = true\npasta_onibus = \"mods/onibus\"\npasta_mapas = \"mods/mapas\"\nonibus = []\n";
            ServerConfig config = ServerConfigLoader.Parse(toml, folder.Path).Config!;

            var report = new StringWriter();
            PrepareResult result = ContentPreparer.Prepare(config, new MemoryLog(), report, () => DateTime.UtcNow);

            Assert.Empty(result.Errors);
            Assert.NotNull(result.Catalog);
            CatalogVehicle bus = Assert.Single(result.Catalog!.Vehicles);
            Assert.Equal("Urbano 3DS", bus.DisplayName);
            Assert.NotNull(bus.Visual);
            Assert.Equal(3, bus.Visual!.Count); // LOD0, LOD1 e LOD2 gerados automaticamente!
            Assert.Contains("sem o jogo", report.ToString());
        }

        [Fact]
        public void HeadlessExporterAssignsArticulatedRearAxleWheelsToTrailerSection()
        {
            using var folder = new TempFolder();
            string busesDir = folder.Sub("buses");
            string rawDir = folder.Sub("raw");

            // Em .3ds (antes do Reorientate (x,y,z)->(x,z,y)), a coordenada Y do arquivo vira Z do Unity.
            float[] TriAtUnityZ(float z) => new[] { 0f, z, 0f, 1f, z, 0f, 0f, z, 1f };
            ushort[] face = { 0, 1, 2 };
            float[] uv = { 0f, 0f, 1f, 0f, 0f, 1f };

            byte[] modelBytes = BuildSynthetic3ds(
                new[] { ("BodyMat", (byte)255, (byte)255, (byte)255, (ushort)0, (string?)null) },
                new[]
                {
                    ("Carroceria", TriAtUnityZ(1.0f), face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    ("_t1_Carroceria", TriAtUnityZ(-8.0f), face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    ("_t2_Carroceria", TriAtUnityZ(-17.0f), face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    ("_wheel_fl_", TriAtUnityZ(4.5f), face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    ("_wheel_rl1_", TriAtUnityZ(-2.5f), face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    ("_wheel_rl2_", TriAtUnityZ(-11.67f), face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    ("_wheel_suspension_rr2_", TriAtUnityZ(-11.67f), face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    ("_wheel_caliper_rl2_", TriAtUnityZ(-11.67f), face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                    ("_wheel_rr3_", TriAtUnityZ(-18.82f), face, uv, new[] { ("BodyMat", new ushort[] { 0 }) }),
                });
            folder.Write("buses/Biart/models/bus.3ds", modelBytes);
            folder.Write("buses/Biart/models1.txt", Encoding.Latin1.GetBytes("[part1_3ds]\nmodel1=models/bus.3ds\n"));

            ClassicModIni ini = ClassicModIni.Parse(
                "[config]\nbaseDir=Biart\nmodels1=models1.txt\n[data]\ntemplate=biarticulated\n[posJoint1]\nposZ=-6.12\n[posJoint2]\nposZ=-13.75\n");

            bool ok = HeadlessBusExporter.TryExport(busesDir, "Biart.ini", ini, "Biart", rawDir, out string reason);
            Assert.True(ok, reason);

            VisualPackage package = VisualLodBuilder.ReadRaw(rawDir);
            Assert.Equal(3, package.Sections.Count);
            Assert.Contains(package.Parts, p => p.Name == "_wheel_fl_" && p.Section == 0);
            Assert.Contains(package.Parts, p => p.Name == "_wheel_rl1_" && p.Section == 0);
            Assert.Contains(package.Parts, p => p.Name == "_wheel_rl2_" && p.Section == 1);
            Assert.Contains(package.Parts, p => p.Name == "_wheel_suspension_rr2_" && p.Section == 1);
            Assert.Contains(package.Parts, p => p.Name == "_wheel_caliper_rl2_" && p.Section == 1);
            Assert.Contains(package.Parts, p => p.Name == "_wheel_rr3_" && p.Section == 2);
        }
    }
}
