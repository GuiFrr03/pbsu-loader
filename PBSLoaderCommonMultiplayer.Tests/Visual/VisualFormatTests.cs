using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public class MeshBinaryTests
    {
        [Fact]
        public void MeshRoundTrips()
        {
            MeshData sphere = MeshShapes.Sphere(8, 4);
            MeshData read = MeshBinary.Read(MeshBinary.Write(sphere));
            Assert.Equal(sphere.Positions, read.Positions);
            Assert.Equal(sphere.Normals, read.Normals);
            Assert.Equal(sphere.Uvs, read.Uvs);
            Assert.Equal(sphere.SubMeshes, read.SubMeshes);

            MeshData plane = MeshShapes.Plane(3, subMeshes: 3);
            MeshData bare = MeshBinary.Read(MeshBinary.Write(plane));
            Assert.Null(bare.Normals);
            Assert.Null(bare.Uvs);
            Assert.Equal(3, bare.SubMeshes.Count);
        }

        public static TheoryData<string> Corruptions() => new() { "magic", "version", "flags", "vertices", "submeshes", "indexcount", "extra", "short", "index", "nan" };

        [Theory]
        [MemberData(nameof(Corruptions))]
        public void CorruptMeshesAreRejected(string corruption)
        {
            byte[] data = MeshBinary.Write(MeshShapes.Plane(2));
            int header = 4 + 2 + 1 + 4 + 4;
            switch (corruption)
            {
                case "magic": data[0] = (byte)'X'; break;
                case "version": data[4] = 9; break;
                case "flags": data[6] = 8; break;
                case "vertices": BitConverter.GetBytes(MeshBinary.MaxVertices + 1).CopyTo(data, 7); break;
                case "submeshes": BitConverter.GetBytes(0).CopyTo(data, 11); break;
                case "indexcount": BitConverter.GetBytes(4).CopyTo(data, header); break;
                case "extra": data = data.Concat(new byte[4]).ToArray(); break;
                case "short": data = data.Take(10).ToArray(); break;
                case "index": BitConverter.GetBytes(99).CopyTo(data, data.Length - 4); break;
                case "nan": BitConverter.GetBytes(float.NaN).CopyTo(data, header + 4); break;
            }
            Assert.Throws<ContentRejectedException>(() => MeshBinary.Read(data));
        }

        [Fact]
        public void InconsistentMeshesCannotBeWritten()
        {
            Assert.Throws<ContentRejectedException>(() => MeshBinary.Write(new MeshData(new float[4], null, null, new[] { Array.Empty<int>() })));
            Assert.Throws<ContentRejectedException>(() => MeshBinary.Write(new MeshData(new float[3], new float[2], null, new[] { Array.Empty<int>() })));
            Assert.Throws<ContentRejectedException>(() => MeshBinary.Write(new MeshData(new float[3], null, new float[3], new[] { Array.Empty<int>() })));
            Assert.Throws<ContentRejectedException>(() => MeshBinary.Write(new MeshData(new float[3], null, null, Array.Empty<int[]>())));
            Assert.Throws<ContentRejectedException>(() => MeshBinary.Write(new MeshData(new float[3], null, null, new[] { new[] { 0, 0 } })));
        }
    }

    public class TextureMipsTests
    {
        [Fact]
        public void SizesFollowTheBlockFormats()
        {
            Assert.Equal(8, TextureMips.MipBytes(4, 4, TextureCodec.Dxt1));
            Assert.Equal(16, TextureMips.MipBytes(2, 1, TextureCodec.Dxt5));
            Assert.Equal(12, TextureMips.MaxMips(2048, 1024));
            Assert.Equal(2048 + 512 + 128 + 32 + 8 + 8 + 8, TextureMips.ChainBytes(64, 64, TextureCodec.Dxt1, 7));
        }

        [Fact]
        public void SlicingDropsTheTopMips()
        {
            byte[] chain = Enumerable.Range(0, (int)TextureMips.ChainBytes(64, 64, TextureCodec.Dxt1, 7)).Select(i => (byte)i).ToArray();
            (byte[] data, int width, int height, int mips) = TextureMips.Slice(chain, 64, 64, TextureCodec.Dxt1, 7, 1);
            Assert.Equal((32, 32, 6), (width, height, mips));
            Assert.Equal(chain.Skip(2048).ToArray(), data);

            (_, width, height, mips) = TextureMips.Slice(chain, 64, 64, TextureCodec.Dxt1, 7, 10);
            Assert.Equal((4, 4, 3), (width, height, mips));

            (_, width, height, mips) = TextureMips.Slice(chain.Take(2048).ToArray(), 64, 64, TextureCodec.Dxt1, 1, 3);
            Assert.Equal((64, 64, 1), (width, height, mips));
        }

        [Fact]
        public void OddMipSizesStopTheSlice()
        {
            byte[] chain = new byte[TextureMips.ChainBytes(24, 24, TextureCodec.Dxt5, 3)];
            (_, int width, _, int mips) = TextureMips.Slice(chain, 24, 24, TextureCodec.Dxt5, 3, 3);
            Assert.Equal((12, 2), (width, mips));
        }

        [Theory]
        [InlineData(2, 4, 1)]
        [InlineData(4096, 4, 1)]
        [InlineData(6, 4, 1)]
        [InlineData(4, 4, 0)]
        [InlineData(4, 4, 4)]
        public void BadTexturesAreRejected(int width, int height, int mips)
        {
            Assert.Throws<ContentRejectedException>(() => TextureMips.Validate(width, height, TextureCodec.Dxt1, mips));
        }

        [Fact]
        public void WrongChainLengthAndUnknownCodecAreRejected()
        {
            Assert.Throws<ContentRejectedException>(() => TextureMips.Slice(new byte[7], 4, 4, TextureCodec.Dxt1, 1, 0));
            Assert.Throws<ContentRejectedException>(() => TextureMips.Validate(4, 4, (TextureCodec)9, 1));
        }
    }

    public class VisualPackageJsonTests
    {
        [Fact]
        public void PackageRoundTrips()
        {
            VisualPackage package = RawPackage.Package();
            VisualPackage read = VisualPackageJson.Read(VisualPackageJson.Write(package));
            Assert.Equal(0, read.Lod);
            Assert.Equal(package.Sections[0].RestMatrix, read.Sections[0].RestMatrix);
            Assert.Equal(package.Parts.Select(p => (p.Name, p.Section, p.Mesh, p.Light)), read.Parts.Select(p => (p.Name, p.Section, p.Mesh, p.Light)));
            Assert.Equal(package.Parts[2].Matrix, read.Parts[2].Matrix);
            Assert.Equal(package.Meshes, read.Meshes);
            Assert.Equal(package.Textures, read.Textures);
            VisualMaterial material = read.Materials[1];
            Assert.Equal(1, material.LitTexture);
            Assert.Equal(-1, read.Materials[0].LitTexture);
            Assert.Equal(0.5f, material.Floats["_Glossiness"]);
            Assert.Equal(new float[] { 0, 0, 0, 1 }, material.Vectors["_EmissionColor"]);
            Assert.Equal("_MainTex", material.Textures[0].Property);
            Assert.Equal(new[] { "_EMISSION" }, material.Keywords);
        }

        public static TheoryData<VisualPackage> InvalidPackages()
        {
            VisualPackage p = RawPackage.Package();
            VisualMaterial m = p.Materials[0];
            VisualPart part = p.Parts[0];
            return new TheoryData<VisualPackage>
            {
                p with { Lod = 3 },
                p with { Sections = Array.Empty<VisualSection>() },
                p with { Sections = Enumerable.Repeat(p.Sections[0], VisualPackageJson.MaxSections + 1).ToArray() },
                p with { Sections = new[] { new VisualSection("T1", new float[15]) } },
                p with { Sections = new[] { new VisualSection("T1‮", RawPackage.Identity) } },
                p with { Meshes = new[] { new VisualMeshInfo(-1, 0) } },
                p with { Textures = new[] { new VisualTexture(5, 4, TextureCodec.Dxt1, 1) } },
                p with { Materials = new[] { m with { Shader = "" } } },
                p with { Materials = new[] { m with { Color = new[] { float.NaN, 0, 0, 0 } } } },
                p with { Materials = new[] { m with { RenderQueue = 9000 } } },
                p with { Materials = new[] { m with { LitTexture = 5 } } },
                p with { Materials = new[] { m with { Textures = new[] { new VisualTextureSlot("_MainTex", 7, new float[4]) } } } },
                p with { Materials = new[] { m with { Keywords = Enumerable.Repeat("K", VisualPackageJson.MaxProperties + 1).ToArray() } } },
                p with { Materials = new[] { m with { Floats = new Dictionary<string, float> { ["x"] = float.PositiveInfinity } } } },
                p with { Materials = new[] { m with { Vectors = new Dictionary<string, float[]> { ["x"] = new float[3] } } } },
                p with { Parts = new[] { part with { Section = 1 } } },
                p with { Parts = new[] { part with { Mesh = 5 } } },
                p with { Parts = new[] { part with { Materials = Array.Empty<int>() } } },
                p with { Parts = new[] { part with { Materials = new[] { 9 } } } },
                p with { Parts = new[] { part with { Light = "Brake!" } } },
                p with { Parts = new[] { part with { Matrix = new float[4] } } },
            };
        }

        [Theory]
        [MemberData(nameof(InvalidPackages))]
        public void InvalidPackagesAreRejected(VisualPackage package)
        {
            Assert.Throws<ContentRejectedException>(() => VisualPackageJson.Validate(package));
        }

        [Theory]
        [InlineData("nada")]
        [InlineData("{\"format\":2}")]
        [InlineData("{\"format\":1,\"lod\":0,\"sections\":[{\"name\":\"T1\",\"rest\":[1,2]}],\"parts\":[],\"materials\":[],\"textures\":[{\"width\":4,\"height\":4,\"codec\":\"bc7\",\"mips\":1}],\"meshes\":[]}")]
        [InlineData("{\"format\":1,\"lod\":0,\"sections\":[{\"name\":\"T1\",\"rest\":[1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1,0]}],\"parts\":[],\"materials\":[],\"textures\":[],\"meshes\":[]}")]
        [InlineData("{\"format\":1,\"lod\":0,\"sections\":[],\"parts\":[],\"materials\":[{\"shader\":\"s\",\"color\":[1,1,1,1],\"queue\":1,\"keywords\":[],\"floats\":{\"a\":\"x\"},\"vectors\":{},\"textures\":[]}],\"textures\":[],\"meshes\":[]}")]
        public void MalformedJsonIsRejected(string json)
        {
            Assert.Throws<ContentRejectedException>(() => VisualPackageJson.Read(Encoding.UTF8.GetBytes(json)));
        }

        [Fact]
        public void HugeDescriptionsAndTooManyEntriesAreRejected()
        {
            Assert.Throws<ContentRejectedException>(() => VisualPackageJson.Read(new byte[VisualPackageJson.MaxBytes + 1]));
            string many = "{\"format\":1,\"lod\":0,\"sections\":[" + string.Join(",", Enumerable.Repeat("{\"name\":\"T\",\"rest\":[1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1]}", 9)) + "]}";
            Assert.Equal("too many sections", Assert.Throws<ContentRejectedException>(() => VisualPackageJson.Read(Encoding.UTF8.GetBytes(many))).Message);
            string props = "{\"format\":1,\"lod\":0,\"sections\":[],\"parts\":[],\"materials\":[{\"shader\":\"s\",\"color\":[1,1,1,1],\"queue\":1,\"keywords\":[],\"floats\":{"
                + string.Join(",", Enumerable.Range(0, 65).Select(i => $"\"f{i}\":1")) + "},\"vectors\":{},\"textures\":[]}],\"textures\":[],\"meshes\":[]}";
            Assert.Equal("too many material properties", Assert.Throws<ContentRejectedException>(() => VisualPackageJson.Read(Encoding.UTF8.GetBytes(props))).Message);
            string vectors = "{\"format\":1,\"lod\":0,\"sections\":[],\"parts\":[],\"materials\":[{\"shader\":\"s\",\"color\":[1,1,1,1],\"queue\":1,\"keywords\":[],\"floats\":{},\"vectors\":{"
                + string.Join(",", Enumerable.Range(0, 65).Select(i => $"\"v{i}\":[1,1,1,1]")) + "},\"textures\":[]}],\"textures\":[],\"meshes\":[]}";
            Assert.Equal("too many material properties", Assert.Throws<ContentRejectedException>(() => VisualPackageJson.Read(Encoding.UTF8.GetBytes(vectors))).Message);
        }

        [Theory]
        [InlineData("brake", true)]
        [InlineData("left_blinker", true)]
        [InlineData("light_2", true)]
        [InlineData("", false)]
        [InlineData("Brake", false)]
        [InlineData("a-b", false)]
        public void LightMarksAreLowercaseWords(string mark, bool valid)
        {
            Assert.Equal(valid, VisualPackageJson.IsLightMark(mark));
        }

        [Fact]
        public void FileNamesComeFromTheIndex()
        {
            Assert.Equal("malha_3.pbsmesh", VisualPackageFiles.Mesh(3));
            Assert.Equal("textura_12.pbstex", VisualPackageFiles.Texture(12));
            Assert.NotNull(ContentPaths.NormalizeFilePath(VisualPackageFiles.Mesh(3)));
            Assert.NotNull(ContentPaths.NormalizeFilePath(VisualPackageFiles.Texture(3)));
        }
    }
}
