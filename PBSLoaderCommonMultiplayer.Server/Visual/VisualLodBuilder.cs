using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;

namespace PBSLoaderCommonMultiplayer.Server.Visual
{
    /// <summary>Quanto cada nível guarda: fração dos triângulos, primeiro mip das texturas e tamanho mínimo de peça.</summary>
    internal sealed record VisualLevel(double MeshRatio, int FirstMip, double MinPartFraction);

    /// <summary>
    /// Lê o pacote bruto que o jogo exporta (LOD0) e grava o LOD1 e o LOD2: malhas simplificadas, texturas sem os mips de
    /// cima e, no LOD2, sem as peças pequenas demais para aparecer de longe. Peça com marca de luz nunca sai.
    /// </summary>
    internal static class VisualLodBuilder
    {
        public static readonly IReadOnlyList<VisualLevel> Levels = new[]
        {
            new VisualLevel(1, 0, 0),
            new VisualLevel(0.3, 1, 0),
            new VisualLevel(0.08, 3, 0.02),
        };

        /// <summary>
        /// Lê e confere o pacote bruto: a descrição e cada malha e textura contra ela. Lança
        /// <see cref="ContentRejectedException"/> se algo não bater.
        /// </summary>
        public static VisualPackage ReadRaw(string folder)
        {
            VisualPackage package = ReadLevel(folder);
            if (package.Lod != 0) throw new ContentRejectedException("raw package must be lod 0");
            return package;
        }

        /// <summary>Lê um nível qualquer e confere cada malha e textura contra a descrição.</summary>
        public static VisualPackage ReadLevel(string folder)
        {
            VisualPackage package = VisualPackageJson.Read(File.ReadAllBytes(Path.Combine(folder, VisualPackageFiles.Description)));
            for (int i = 0; i < package.Meshes.Count; i++)
            {
                MeshData mesh = ReadMesh(folder, i);
                if (mesh.VertexCount != package.Meshes[i].Vertices || mesh.TriangleCount != package.Meshes[i].Triangles)
                    throw new ContentRejectedException("mesh does not match the description: " + i);
                if (package.Parts.Any(p => p.Mesh == i && p.Materials.Length != mesh.SubMeshes.Count))
                    throw new ContentRejectedException("part material count does not match its mesh: " + i);
            }
            for (int i = 0; i < package.Textures.Count; i++)
            {
                VisualTexture texture = package.Textures[i];
                long length = new FileInfo(Path.Combine(folder, VisualPackageFiles.Texture(i))).Length;
                if (length != TextureMips.ChainBytes(texture.Width, texture.Height, texture.Codec, texture.Mips))
                    throw new ContentRejectedException("texture does not match the description: " + i);
            }
            return package;
        }

        /// <summary>Grava o nível <paramref name="lod"/> (1 ou 2) em <paramref name="output"/>, que é apagada antes.</summary>
        public static void WriteLevel(VisualPackage raw, string rawFolder, int lod, string output)
        {
            if (lod < 1 || lod >= Levels.Count) throw new ArgumentOutOfRangeException(nameof(lod));
            VisualLevel level = Levels[lod];
            if (Directory.Exists(output)) Directory.Delete(output, recursive: true);
            Directory.CreateDirectory(output);

            List<VisualPart> parts = KeptParts(raw, rawFolder, level.MinPartFraction);
            var meshRemap = new Dictionary<int, int>();
            var meshes = new List<VisualMeshInfo>();
            foreach (int original in parts.Select(p => p.Mesh).Distinct())
            {
                MeshData simple = MeshSimplifier.Simplify(ReadMesh(rawFolder, original), level.MeshRatio);
                meshRemap[original] = meshes.Count;
                File.WriteAllBytes(Path.Combine(output, VisualPackageFiles.Mesh(meshes.Count)), MeshBinary.Write(simple));
                meshes.Add(new VisualMeshInfo(simple.VertexCount, simple.TriangleCount));
            }

            var textures = new List<VisualTexture>();
            for (int i = 0; i < raw.Textures.Count; i++)
            {
                VisualTexture t = raw.Textures[i];
                byte[] chain = File.ReadAllBytes(Path.Combine(rawFolder, VisualPackageFiles.Texture(i)));
                (byte[] data, int width, int height, int mips) = TextureMips.Slice(chain, t.Width, t.Height, t.Codec, t.Mips, level.FirstMip);
                File.WriteAllBytes(Path.Combine(output, VisualPackageFiles.Texture(i)), data);
                textures.Add(new VisualTexture(width, height, t.Codec, mips));
            }

            VisualPackage package = raw with
            {
                Lod = lod,
                Parts = parts.Select(p => p with { Mesh = meshRemap[p.Mesh] }).ToList(),
                Meshes = meshes,
                Textures = textures,
            };
            File.WriteAllBytes(Path.Combine(output, VisualPackageFiles.Description), VisualPackageJson.Write(package));
        }

        static List<VisualPart> KeptParts(VisualPackage raw, string rawFolder, double minFraction)
        {
            if (minFraction <= 0 || raw.Parts.Count == 0) return raw.Parts.ToList();
            var meshBounds = new Dictionary<int, Bounds>();
            foreach (int mesh in raw.Parts.Select(p => p.Mesh).Distinct()) meshBounds[mesh] = Bounds.Of(ReadMesh(rawFolder, mesh).Positions);
            List<Bounds> partBounds = raw.Parts.Select(p => meshBounds[p.Mesh].Transformed(p.Matrix)).ToList();
            Bounds whole = partBounds.Aggregate(Bounds.Empty, (total, b) => total.Union(b));
            // Um mod feito só de peças pequenas não pode sumir de longe: a maior peça sempre fica.
            double minimum = Math.Min(whole.Diagonal * minFraction, partBounds.Max(b => b.Diagonal));
            return raw.Parts.Where((p, i) => p.Light != null || partBounds[i].Diagonal >= minimum).ToList();
        }

        static MeshData ReadMesh(string folder, int index) => MeshBinary.Read(File.ReadAllBytes(Path.Combine(folder, VisualPackageFiles.Mesh(index))));

        readonly record struct Bounds(double MinX, double MinY, double MinZ, double MaxX, double MaxY, double MaxZ)
        {
            public static readonly Bounds Empty = new(double.MaxValue, double.MaxValue, double.MaxValue, double.MinValue, double.MinValue, double.MinValue);

            public bool IsEmpty => MinX > MaxX;

            public double Diagonal => IsEmpty ? 0 : Math.Sqrt(Square(MaxX - MinX) + Square(MaxY - MinY) + Square(MaxZ - MinZ));

            public static Bounds Of(float[] positions)
            {
                Bounds b = Empty;
                for (int i = 0; i + 2 < positions.Length; i += 3) b = b.Include(positions[i], positions[i + 1], positions[i + 2]);
                return b;
            }

            public Bounds Include(double x, double y, double z) =>
                new(Math.Min(MinX, x), Math.Min(MinY, y), Math.Min(MinZ, z), Math.Max(MaxX, x), Math.Max(MaxY, y), Math.Max(MaxZ, z));

            public Bounds Union(Bounds o) => o.IsEmpty ? this : Include(o.MinX, o.MinY, o.MinZ).Include(o.MaxX, o.MaxY, o.MaxZ);

            public Bounds Transformed(float[] m)
            {
                if (IsEmpty) return this;
                Bounds result = Empty;
                foreach (double x in new[] { MinX, MaxX })
                    foreach (double y in new[] { MinY, MaxY })
                        foreach (double z in new[] { MinZ, MaxZ })
                            result = result.Include(m[0] * x + m[4] * y + m[8] * z + m[12], m[1] * x + m[5] * y + m[9] * z + m[13],
                                m[2] * x + m[6] * y + m[10] * z + m[14]);
                return result;
            }

            static double Square(double value) => value * value;
        }
    }
}
