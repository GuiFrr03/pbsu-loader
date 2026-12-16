using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;

namespace PBSLoaderCommonMultiplayer.Server.Visual
{
    /// <summary>Quanto cada nível guarda: fração dos triângulos, mips pulados, teto de textura e tamanho mínimo de peça.</summary>
    internal sealed record VisualLevel(double MeshRatio, int FirstMip, int MaxTextureSize, double MinPartFraction);

    /// <summary>
    /// Lê o pacote bruto que o jogo exporta (LOD0) e grava o LOD1 e o LOD2: malhas simplificadas, texturas sem os mips de
    /// cima, descarte de materiais/texturas sem uso, peças pequenas removidas e o restante mesclado por material. Peça com
    /// marca de luz nunca sai, e peça que o fantoche anima (<see cref="ClassicBusParts.IsAnimatedOnPuppet"/>) fica avulsa.
    /// </summary>
    internal static class VisualLodBuilder
    {
        public static readonly IReadOnlyList<VisualLevel> Levels = new[]
        {
            new VisualLevel(1, 0, TextureMips.MaxSize, 0),
            new VisualLevel(0.3, 1, 1024, 0.005),
            new VisualLevel(0.03, 3, 128, 0.02),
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

            List<VisualPart> keptParts = KeptParts(raw, rawFolder, level.MinPartFraction);
            var meshes = new List<VisualMeshInfo>();
            List<VisualPart> animated = keptParts.Where(p => ClassicBusParts.IsAnimatedOnPuppet(p.Name)).ToList();
            List<VisualPart> still = keptParts.Where(p => !ClassicBusParts.IsAnimatedOnPuppet(p.Name)).ToList();
            List<VisualPart> builtParts = BuildIndividualParts(animated, rawFolder, output, level.MeshRatio, meshes);
            builtParts.AddRange(BuildMergedParts(still, rawFolder, output, level.MeshRatio, meshes));

            (List<VisualPart> finalParts, List<VisualMaterial> materials, List<VisualTexture> textures) =
                CompactMaterialsAndTextures(raw, rawFolder, output, builtParts, level);

            VisualPackage package = raw with
            {
                Lod = lod,
                Parts = finalParts,
                Materials = materials,
                Meshes = meshes,
                Textures = textures,
            };
            File.WriteAllBytes(Path.Combine(output, VisualPackageFiles.Description), VisualPackageJson.Write(package));
        }

        static List<VisualPart> BuildIndividualParts(List<VisualPart> kept, string rawFolder, string output, double meshRatio,
            List<VisualMeshInfo> meshes)
        {
            var meshRemap = new Dictionary<int, int>();
            foreach (int original in kept.Select(p => p.Mesh).Distinct())
            {
                MeshData simple = MeshSimplifier.Simplify(ReadMesh(rawFolder, original), meshRatio);
                meshRemap[original] = meshes.Count;
                File.WriteAllBytes(Path.Combine(output, VisualPackageFiles.Mesh(meshes.Count)), MeshBinary.Write(simple));
                meshes.Add(new VisualMeshInfo(simple.VertexCount, simple.TriangleCount));
            }
            return kept.Select(p => p with { Mesh = meshRemap[p.Mesh] }).ToList();
        }

        static List<VisualPart> BuildMergedParts(List<VisualPart> kept, string rawFolder, string output, double meshRatio,
            List<VisualMeshInfo> meshes)
        {
            var rawMeshes = new Dictionary<int, MeshData>();
            foreach (int id in kept.Select(p => p.Mesh).Distinct()) rawMeshes[id] = ReadMesh(rawFolder, id);

            // Agrupa por (seção, material, luz, slot de pintura, sanfona) mantendo a ordem de aparição para a saída ser determinística.
            var groups = new List<((int Section, int Material, string? Light, string? SkinSlot, ArticulationPart? Articulation) Key, List<(string Name, SubMeshPiece Piece)> Items)>();
            var groupIndex = new Dictionary<(int, int, string?, string?, ArticulationPart?), int>();
            foreach (VisualPart part in kept)
            {
                MeshData mesh = rawMeshes[part.Mesh];
                string? skinSlot = ClassicBusParts.SkinSlotOf(part.Name);
                ArticulationPart? articulation = ClassicBusParts.ArticulationOf(part.Name);
                for (int sub = 0; sub < part.Materials.Length; sub++)
                {
                    if (mesh.SubMeshes[sub].Length == 0) continue;
                    var key = (part.Section, part.Materials[sub], part.Light, skinSlot, articulation);
                    if (!groupIndex.TryGetValue(key, out int at))
                    {
                        at = groups.Count;
                        groupIndex[key] = at;
                        groups.Add((key, new List<(string, SubMeshPiece)>()));
                    }
                    groups[at].Items.Add((part.Name, new SubMeshPiece(mesh, sub, part.Matrix)));
                }
            }

            var parts = new List<VisualPart>();
            foreach (((int section, int material, string? light, string? skinSlot, ArticulationPart? articulation), List<(string Name, SubMeshPiece Piece)> items) in groups)
            {
                IReadOnlyList<MeshData> merged = MeshMerger.Merge(items.Select(i => i.Piece).ToList());
                string artTag = articulation is { } a
                    ? $"_articulation{a.FrontSection + 1}_{(a.IsMiddle ? "middle_" : "")}"
                    : "";
                for (int b = 0; b < merged.Count; b++)
                {
                    MeshData simple = MeshSimplifier.Simplify(merged[b], meshRatio);
                    if (simple.TriangleCount == 0) continue;
                    int meshId = meshes.Count;
                    File.WriteAllBytes(Path.Combine(output, VisualPackageFiles.Mesh(meshId)), MeshBinary.Write(simple));
                    meshes.Add(new VisualMeshInfo(simple.VertexCount, simple.TriangleCount));
                    string name = items.Count == 1 && merged.Count == 1
                        ? items[0].Name
                        : $"s{section}_m{material}{(light == null ? "" : "_" + light)}{(skinSlot == null ? "" : "_" + skinSlot + "_")}{artTag}{(merged.Count == 1 ? "" : "_" + b)}";
                    parts.Add(new VisualPart(name, section, meshId, new[] { material }, MeshMerger.Identity, light));
                }
            }
            return parts;
        }

        static (List<VisualPart> Parts, List<VisualMaterial> Materials, List<VisualTexture> Textures) CompactMaterialsAndTextures(VisualPackage raw,
            string rawFolder, string output, List<VisualPart> builtParts, VisualLevel level)
        {
            var materialRemap = new Dictionary<int, int>();
            var textureRemap = new Dictionary<int, int>();
            var materials = new List<VisualMaterial>();
            var textures = new List<VisualTexture>();

            int MapTexture(int oldIndex)
            {
                if (oldIndex < 0) return -1;
                if (textureRemap.TryGetValue(oldIndex, out int mapped)) return mapped;
                mapped = textures.Count;
                textureRemap[oldIndex] = mapped;
                VisualTexture t = raw.Textures[oldIndex];
                byte[] chain = File.ReadAllBytes(Path.Combine(rawFolder, VisualPackageFiles.Texture(oldIndex)));
                (byte[] data, int width, int height, int mips) = TextureMips.SliceToMaxSize(chain, t.Width, t.Height, t.Codec, t.Mips, level.FirstMip, level.MaxTextureSize);
                File.WriteAllBytes(Path.Combine(output, VisualPackageFiles.Texture(mapped)), data);
                textures.Add(new VisualTexture(width, height, t.Codec, mips));
                return mapped;
            }

            int MapMaterial(int oldIndex)
            {
                if (materialRemap.TryGetValue(oldIndex, out int mapped)) return mapped;
                mapped = materials.Count;
                materialRemap[oldIndex] = mapped;
                VisualMaterial m = raw.Materials[oldIndex];
                List<VisualTextureSlot> slots = m.Textures.Select(s => s with { Texture = MapTexture(s.Texture) }).ToList();
                materials.Add(m with { Textures = slots, LitTexture = MapTexture(m.LitTexture) });
                return mapped;
            }

            var finalParts = builtParts.Select(p => p with { Materials = Array.ConvertAll(p.Materials, MapMaterial) }).ToList();
            return (finalParts, materials, textures);
        }

        static List<VisualPart> KeptParts(VisualPackage raw, string rawFolder, double minFraction)
        {
            if (raw.Parts.Count == 0) return new List<VisualPart>();
            Dictionary<int, int> wiperRestFrames = ClassicBusParts.WiperRestFrames(raw.Parts.Select(p => p.Name));
            List<VisualPart> visible = raw.Parts.Where(p => !ClassicBusParts.ShouldHideOnPuppet(p.Name, wiperRestFrames)).ToList();
            if (minFraction <= 0 || visible.Count == 0) return visible;
            var meshBounds = new Dictionary<int, Bounds>();
            foreach (int mesh in visible.Select(p => p.Mesh).Distinct()) meshBounds[mesh] = Bounds.Of(ReadMesh(rawFolder, mesh).Positions);
            List<Bounds> partBounds = visible.Select(p => meshBounds[p.Mesh].Transformed(p.Matrix)).ToList();
            Bounds whole = partBounds.Aggregate(Bounds.Empty, (total, b) => total.Union(b));
            // Um mod feito só de peças pequenas não pode sumir de longe: a maior peça sempre fica.
            double minimum = Math.Min(whole.Diagonal * minFraction, partBounds.Max(b => b.Diagonal));
            return visible.Where((p, i) => p.Light != null || partBounds[i].Diagonal >= minimum).ToList();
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
