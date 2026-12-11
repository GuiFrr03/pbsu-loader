using System;
using System.Collections.Generic;
using System.IO;
using PBSLoaderCommonMultiplayer.Protocol.Visual;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    /// <summary>Pacote bruto de mentira, como o jogo exportaria: uma carroceria (esfera), um detalhe minúsculo e uma lanterna minúscula.</summary>
    internal static class RawPackage
    {
        public static readonly float[] Identity = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };

        public static float[] Scaled(float scale, float x = 0) => new[] { scale, 0, 0, 0, 0, scale, 0, 0, 0, 0, scale, 0, x, 0, 0, 1 };

        public static VisualPackage Package() => new(
            0,
            new[] { new VisualSection("T1", Identity) },
            new[]
            {
                new VisualPart("carroceria", 0, 0, new[] { 0 }, Scaled(6), null),
                new VisualPart("parafuso", 0, 1, new[] { 0 }, Scaled(0.01f, 2), null),
                new VisualPart("_tex_brake_", 0, 1, new[] { 1 }, Scaled(0.01f, -2), "brake"),
            },
            new[] { Material(-1), Material(1) },
            new[] { new VisualTexture(64, 64, TextureCodec.Dxt1, 7), new VisualTexture(16, 8, TextureCodec.Dxt5, 1) },
            new[] { new VisualMeshInfo(Body.VertexCount, Body.TriangleCount), new VisualMeshInfo(Detail.VertexCount, Detail.TriangleCount) });

        public static VisualMaterial Material(int lit) => new("Standard", new float[] { 1, 1, 1, 1 },
            new[] { new VisualTextureSlot("_MainTex", 0, new float[] { 1, 1, 0, 0 }) }, 2000, new[] { "_EMISSION" },
            new Dictionary<string, float> { ["_Glossiness"] = 0.5f }, new Dictionary<string, float[]> { ["_EmissionColor"] = new float[] { 0, 0, 0, 1 } }, lit);

        public static readonly MeshData Body = MeshShapes.Sphere(32, 16);

        public static readonly MeshData Detail = MeshShapes.Plane(4);

        /// <summary>Grava o pacote em <paramref name="folder"/> com malhas e texturas de tamanho certo.</summary>
        public static string Write(string folder, VisualPackage? package = null)
        {
            package ??= Package();
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, VisualPackageFiles.Description), VisualPackageJson.Write(package));
            File.WriteAllBytes(Path.Combine(folder, VisualPackageFiles.Mesh(0)), MeshBinary.Write(Body));
            if (package.Meshes.Count > 1) File.WriteAllBytes(Path.Combine(folder, VisualPackageFiles.Mesh(1)), MeshBinary.Write(Detail));
            for (int i = 0; i < package.Textures.Count; i++)
            {
                VisualTexture t = package.Textures[i];
                var chain = new byte[TextureMips.ChainBytes(t.Width, t.Height, t.Codec, t.Mips)];
                new Random(i).NextBytes(chain);
                File.WriteAllBytes(Path.Combine(folder, VisualPackageFiles.Texture(i)), chain);
            }
            return folder;
        }
    }
}
