using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;

namespace PBSLoaderCommonMultiplayer.Server.Visual
{
    /// <summary>Material lido de um arquivo <c>.3ds</c>: cor difusa, opacidade (0..1) e nome do arquivo de textura.</summary>
    internal sealed record ThreeDsMaterial(string Name, float[] DiffuseColor, float Opacity, string? TextureFile);

    /// <summary>Objeto geométrico nomeado dentro de um <c>.3ds</c>, já convertido para o sistema de coordenadas do Unity.</summary>
    internal sealed record ThreeDsObject(string Name, MeshData Mesh, IReadOnlyList<string> MaterialNames);

    /// <summary>Cena lida de um arquivo <c>.3ds</c> clássico do Proton Bus.</summary>
    internal sealed record ThreeDsScene(IReadOnlyDictionary<string, ThreeDsMaterial> Materials, IReadOnlyList<ThreeDsObject> Objects);

    /// <summary>
    /// Leitor puro em C# de arquivos Autodesk <c>.3ds</c> (mesma convenção do <c>_3DSReader</c> do Proton Bus com
    /// <c>Reorientate=true</c>: vértices <c>(x, z, y)</c>, triângulos invertidos <c>(c, b, a)</c> e normais suaves).
    /// </summary>
    internal static class ThreeDsReader
    {
        const ushort ChunkMain = 0x4D4D;
        const ushort ChunkEditor = 0x3D3D;
        const ushort ChunkMaterial = 0xAFFF;
        const ushort ChunkMatName = 0xA000;
        const ushort ChunkMatDiffuse = 0xA020;
        const ushort ChunkMatTransparency = 0xA050;
        const ushort ChunkMatTexMap = 0xA200;
        const ushort ChunkMatTexFile = 0xA300;
        const ushort ChunkColorRgbFloat = 0x0010;
        const ushort ChunkColorRgbByte = 0x0011;
        const ushort ChunkColorRgbByteGamma = 0x0012;
        const ushort ChunkColorRgbFloatGamma = 0x0013;
        const ushort ChunkPercentInt = 0x0030;
        const ushort ChunkPercentFloat = 0x0031;
        const ushort ChunkObject = 0x4000;
        const ushort ChunkTriMesh = 0x4100;
        const ushort ChunkVertices = 0x4110;
        const ushort ChunkFaces = 0x4120;
        const ushort ChunkFaceMaterials = 0x4130;
        const ushort ChunkUvs = 0x4140;

        public const long MaxFileBytes = 256L << 20;
        public const long MaxCentroidFileBytes = 2L << 30;

        public static ThreeDsScene ReadFile(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new FileNotFoundException("modelo .3ds não encontrado", path);
            if (info.Length > MaxFileBytes) throw new ContentRejectedException($"modelo .3ds grande demais: {path}");
            return Read(File.ReadAllBytes(path));
        }

        /// <summary>
        /// Leitura ultraleve apenas de nome + centro geométrico <c>(x, z, y)</c> de cada objeto do <c>.3ds</c>, pulando
        /// faces, UVs e materiais. Usada pelo servidor para extrair waypoints de tráfego e gatilhos de semáforo de mapas.
        /// </summary>
        public static List<(string Name, System.Numerics.Vector3 Center)> ReadObjectCentroids(string path)
        {
            var result = new List<(string, System.Numerics.Vector3)>();
            var info = new FileInfo(path);
            if (!info.Exists || info.Length < 6 || info.Length > MaxCentroidFileBytes) return result;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new BinaryReader(stream, Encoding.Latin1);
            if (reader.ReadUInt16() != ChunkMain) return result;
            uint mainLen = reader.ReadUInt32();
            if (mainLen < 6) return result;
            long mainEnd = Math.Min(info.Length, (long)mainLen);

            while (stream.Position + 6 <= mainEnd)
            {
                long chunkStart = stream.Position;
                ushort id = reader.ReadUInt16();
                uint len = reader.ReadUInt32();
                if (len < 6) break;
                long chunkEnd = Math.Min(mainEnd, chunkStart + len);
                if (id == ChunkEditor) ReadEditorCentroids(reader, chunkEnd, result);
                stream.Position = chunkEnd;
            }
            return result;
        }

        static void ReadEditorCentroids(BinaryReader reader, long end, List<(string, System.Numerics.Vector3)> result)
        {
            Stream stream = reader.BaseStream;
            while (stream.Position + 6 <= end)
            {
                long chunkStart = stream.Position;
                ushort id = reader.ReadUInt16();
                uint len = reader.ReadUInt32();
                if (len < 6) break;
                long chunkEnd = Math.Min(end, chunkStart + len);
                if (id == ChunkObject)
                {
                    string name = ReadNullString(reader, chunkEnd);
                    if (TryReadObjectCenter(reader, chunkEnd, out System.Numerics.Vector3 center))
                        result.Add((name, center));
                }
                stream.Position = chunkEnd;
            }
        }

        static bool TryReadObjectCenter(BinaryReader reader, long end, out System.Numerics.Vector3 center)
        {
            center = System.Numerics.Vector3.Zero;
            Stream stream = reader.BaseStream;
            while (stream.Position + 6 <= end)
            {
                long chunkStart = stream.Position;
                ushort id = reader.ReadUInt16();
                uint len = reader.ReadUInt32();
                if (len < 6) break;
                long chunkEnd = Math.Min(end, chunkStart + len);
                if (id == ChunkTriMesh)
                {
                    while (stream.Position + 6 <= chunkEnd)
                    {
                        long subStart = stream.Position;
                        ushort subId = reader.ReadUInt16();
                        uint subLen = reader.ReadUInt32();
                        if (subLen < 6) break;
                        long subEnd = Math.Min(chunkEnd, subStart + subLen);
                        if (subId == ChunkVertices && stream.Position + 2 <= subEnd)
                        {
                            int count = reader.ReadUInt16();
                            if (count > 0 && stream.Position + (long)count * 12 <= subEnd)
                            {
                                double sx = 0, sy = 0, sz = 0;
                                for (int i = 0; i < count; i++)
                                {
                                    sx += FiniteOrZero(reader.ReadSingle());
                                    sy += FiniteOrZero(reader.ReadSingle());
                                    sz += FiniteOrZero(reader.ReadSingle());
                                }
                                center = new System.Numerics.Vector3((float)(sx / count), (float)(sz / count), (float)(sy / count));
                                return true;
                            }
                        }
                        stream.Position = subEnd;
                    }
                }
                stream.Position = chunkEnd;
            }
            return false;
        }

        public static ThreeDsScene Read(byte[] bytes)
        {
            if (bytes.Length < 6) throw new ContentRejectedException("arquivo .3ds truncado");
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = new BinaryReader(stream, Encoding.Latin1);

            ushort mainId = reader.ReadUInt16();
            uint mainLen = reader.ReadUInt32();
            if (mainId != ChunkMain || mainLen < 6) throw new ContentRejectedException("cabeçalho .3ds inválido");

            long mainEnd = Math.Min(bytes.Length, (long)mainLen);
            var materials = new Dictionary<string, ThreeDsMaterial>(StringComparer.OrdinalIgnoreCase);
            var objects = new List<ThreeDsObject>();

            while (stream.Position + 6 <= mainEnd)
            {
                long chunkStart = stream.Position;
                ushort id = reader.ReadUInt16();
                uint len = reader.ReadUInt32();
                if (len < 6) break;
                long chunkEnd = Math.Min(mainEnd, chunkStart + len);

                if (id == ChunkEditor)
                    ReadEditor(reader, chunkEnd, materials, objects);

                stream.Position = chunkEnd;
            }

            return new ThreeDsScene(materials, objects);
        }

        static void ReadEditor(BinaryReader reader, long end, Dictionary<string, ThreeDsMaterial> materials, List<ThreeDsObject> objects)
        {
            Stream stream = reader.BaseStream;
            while (stream.Position + 6 <= end)
            {
                long chunkStart = stream.Position;
                ushort id = reader.ReadUInt16();
                uint len = reader.ReadUInt32();
                if (len < 6) break;
                long chunkEnd = Math.Min(end, chunkStart + len);

                if (id == ChunkMaterial)
                {
                    ThreeDsMaterial? mat = ReadMaterial(reader, chunkEnd);
                    if (mat != null && mat.Name.Length > 0) materials[mat.Name] = mat;
                }
                else if (id == ChunkObject)
                {
                    ReadObject(reader, chunkEnd, objects);
                }

                stream.Position = chunkEnd;
            }
        }

        static ThreeDsMaterial? ReadMaterial(BinaryReader reader, long end)
        {
            Stream stream = reader.BaseStream;
            string name = "";
            float[] color = { 1f, 1f, 1f, 1f };
            float opacity = 1f;
            string? texture = null;

            while (stream.Position + 6 <= end)
            {
                long chunkStart = stream.Position;
                ushort id = reader.ReadUInt16();
                uint len = reader.ReadUInt32();
                if (len < 6) break;
                long chunkEnd = Math.Min(end, chunkStart + len);

                switch (id)
                {
                    case ChunkMatName:
                        name = ReadNullString(reader, chunkEnd);
                        break;
                    case ChunkMatDiffuse:
                        if (TryReadColor(reader, chunkEnd, out float[] rgb)) color = rgb;
                        break;
                    case ChunkMatTransparency:
                        if (TryReadPercent(reader, chunkEnd, out float transparency))
                            opacity = Math.Clamp(1f - transparency / 100f, 0f, 1f);
                        break;
                    case ChunkMatTexMap:
                        texture ??= ReadTextureMap(reader, chunkEnd);
                        break;
                }

                stream.Position = chunkEnd;
            }

            color[3] = opacity;
            return new ThreeDsMaterial(name, color, opacity, texture);
        }

        static string? ReadTextureMap(BinaryReader reader, long end)
        {
            Stream stream = reader.BaseStream;
            while (stream.Position + 6 <= end)
            {
                long chunkStart = stream.Position;
                ushort id = reader.ReadUInt16();
                uint len = reader.ReadUInt32();
                if (len < 6) break;
                long chunkEnd = Math.Min(end, chunkStart + len);

                if (id == ChunkMatTexFile)
                {
                    string file = ReadNullString(reader, chunkEnd).Trim();
                    if (file.Length > 0) return file;
                }
                stream.Position = chunkEnd;
            }
            return null;
        }

        static bool TryReadColor(BinaryReader reader, long end, out float[] color)
        {
            color = new[] { 1f, 1f, 1f, 1f };
            Stream stream = reader.BaseStream;
            while (stream.Position + 6 <= end)
            {
                long chunkStart = stream.Position;
                ushort id = reader.ReadUInt16();
                uint len = reader.ReadUInt32();
                if (len < 6) break;
                long chunkEnd = Math.Min(end, chunkStart + len);

                if ((id == ChunkColorRgbByte || id == ChunkColorRgbByteGamma) && stream.Position + 3 <= chunkEnd)
                {
                    color = new[] { reader.ReadByte() / 255f, reader.ReadByte() / 255f, reader.ReadByte() / 255f, 1f };
                    return true;
                }
                if ((id == ChunkColorRgbFloat || id == ChunkColorRgbFloatGamma) && stream.Position + 12 <= chunkEnd)
                {
                    float r = reader.ReadSingle(), g = reader.ReadSingle(), b = reader.ReadSingle();
                    color = new[] { Sanitize01(r), Sanitize01(g), Sanitize01(b), 1f };
                    return true;
                }
                stream.Position = chunkEnd;
            }
            return false;
        }

        static bool TryReadPercent(BinaryReader reader, long end, out float percent)
        {
            percent = 0f;
            Stream stream = reader.BaseStream;
            while (stream.Position + 6 <= end)
            {
                long chunkStart = stream.Position;
                ushort id = reader.ReadUInt16();
                uint len = reader.ReadUInt32();
                if (len < 6) break;
                long chunkEnd = Math.Min(end, chunkStart + len);

                if (id == ChunkPercentInt && stream.Position + 2 <= chunkEnd)
                {
                    percent = reader.ReadUInt16();
                    return true;
                }
                if (id == ChunkPercentFloat && stream.Position + 4 <= chunkEnd)
                {
                    float v = reader.ReadSingle();
                    percent = float.IsFinite(v) ? v : 0f;
                    return true;
                }
                stream.Position = chunkEnd;
            }
            return false;
        }

        static void ReadObject(BinaryReader reader, long end, List<ThreeDsObject> objects)
        {
            Stream stream = reader.BaseStream;
            string name = ReadNullString(reader, end);
            while (stream.Position + 6 <= end)
            {
                long chunkStart = stream.Position;
                ushort id = reader.ReadUInt16();
                uint len = reader.ReadUInt32();
                if (len < 6) break;
                long chunkEnd = Math.Min(end, chunkStart + len);

                if (id == ChunkTriMesh)
                {
                    ThreeDsObject? obj = ReadTriMesh(reader, chunkEnd, name);
                    if (obj != null) objects.Add(obj);
                }

                stream.Position = chunkEnd;
            }
        }

        static ThreeDsObject? ReadTriMesh(BinaryReader reader, long end, string name)
        {
            Stream stream = reader.BaseStream;
            float[]? positions = null;
            float[]? uvs = null;
            int[]? allFaces = null;
            var faceGroups = new List<(string Material, int[] FaceIndices)>();

            while (stream.Position + 6 <= end)
            {
                long chunkStart = stream.Position;
                ushort id = reader.ReadUInt16();
                uint len = reader.ReadUInt32();
                if (len < 6) break;
                long chunkEnd = Math.Min(end, chunkStart + len);

                switch (id)
                {
                    case ChunkVertices:
                        positions = ReadVertices(reader, chunkEnd);
                        break;
                    case ChunkUvs:
                        uvs = ReadUvs(reader, chunkEnd);
                        break;
                    case ChunkFaces:
                        allFaces = ReadFaces(reader, chunkEnd, faceGroups);
                        break;
                }

                stream.Position = chunkEnd;
            }

            if (positions == null || allFaces == null || positions.Length == 0 || allFaces.Length == 0) return null;
            int vertexCount = positions.Length / 3;
            int faceCount = allFaces.Length / 3;
            if (vertexCount > MeshBinary.MaxVertices) return null;

            // Descarta UVs quando o número de coordenadas não casa com o número de vértices.
            if (uvs != null && uvs.Length != vertexCount * 2) uvs = null;

            var subMeshes = new List<int[]>();
            var matNames = new List<string>();
            var assigned = new bool[faceCount];

            foreach ((string matName, int[] indices) in faceGroups)
            {
                if (subMeshes.Count >= MeshBinary.MaxSubMeshes) break;
                var tris = new List<int>(indices.Length * 3);
                foreach (int f in indices)
                {
                    if (f < 0 || f >= faceCount) continue;
                    int a = allFaces[f * 3], b = allFaces[f * 3 + 1], c = allFaces[f * 3 + 2];
                    if (a >= vertexCount || b >= vertexCount || c >= vertexCount) continue;
                    assigned[f] = true;
                    tris.Add(a);
                    tris.Add(b);
                    tris.Add(c);
                }
                if (tris.Count > 0)
                {
                    subMeshes.Add(tris.ToArray());
                    matNames.Add(matName);
                }
            }

            // Faces sem grupo de material entram num submesh extra com material padrão.
            if (subMeshes.Count < MeshBinary.MaxSubMeshes)
            {
                var leftover = new List<int>();
                for (int f = 0; f < faceCount; f++)
                {
                    if (assigned[f]) continue;
                    int a = allFaces[f * 3], b = allFaces[f * 3 + 1], c = allFaces[f * 3 + 2];
                    if (a >= vertexCount || b >= vertexCount || c >= vertexCount) continue;
                    leftover.Add(a);
                    leftover.Add(b);
                    leftover.Add(c);
                }
                if (leftover.Count > 0)
                {
                    subMeshes.Add(leftover.ToArray());
                    matNames.Add("");
                }
            }

            if (subMeshes.Count == 0) return null;
            int totalIndices = 0;
            foreach (int[] sub in subMeshes) totalIndices += sub.Length;
            if (totalIndices > MeshBinary.MaxIndicesPerMesh) return null;

            float[] normals = ComputeSmoothNormals(positions, subMeshes);
            return new ThreeDsObject(name, new MeshData(positions, normals, uvs, subMeshes), matNames);
        }

        static float[]? ReadVertices(BinaryReader reader, long end)
        {
            Stream stream = reader.BaseStream;
            if (stream.Position + 2 > end) return null;
            int count = reader.ReadUInt16();
            if (stream.Position + (long)count * 12 > end) return null;
            var positions = new float[count * 3];
            for (int i = 0; i < count; i++)
            {
                float x = reader.ReadSingle();
                float y = reader.ReadSingle();
                float z = reader.ReadSingle();
                // Convenção do _3DSReader com Reorientate=true: Z-up do 3ds vira Y-up do Unity -> (x, z, y).
                positions[i * 3] = FiniteOrZero(x);
                positions[i * 3 + 1] = FiniteOrZero(z);
                positions[i * 3 + 2] = FiniteOrZero(y);
            }
            return positions;
        }

        static float[]? ReadUvs(BinaryReader reader, long end)
        {
            Stream stream = reader.BaseStream;
            if (stream.Position + 2 > end) return null;
            int count = reader.ReadUInt16();
            if (stream.Position + (long)count * 8 > end) return null;
            var uvs = new float[count * 2];
            for (int i = 0; i < count; i++)
            {
                uvs[i * 2] = FiniteOrZero(reader.ReadSingle());
                uvs[i * 2 + 1] = FiniteOrZero(reader.ReadSingle());
            }
            return uvs;
        }

        static int[]? ReadFaces(BinaryReader reader, long end, List<(string Material, int[] FaceIndices)> faceGroups)
        {
            Stream stream = reader.BaseStream;
            if (stream.Position + 2 > end) return null;
            int count = reader.ReadUInt16();
            if (stream.Position + (long)count * 8 > end) return null;
            var faces = new int[count * 3];
            for (int i = 0; i < count; i++)
            {
                ushort a = reader.ReadUInt16();
                ushort b = reader.ReadUInt16();
                ushort c = reader.ReadUInt16();
                reader.ReadUInt16(); // flags
                // Inverte a ordem (c, b, a) para compensar a troca Y/Z (mão direita -> mão esquerda).
                faces[i * 3] = c;
                faces[i * 3 + 1] = b;
                faces[i * 3 + 2] = a;
            }

            while (stream.Position + 6 <= end)
            {
                long chunkStart = stream.Position;
                ushort id = reader.ReadUInt16();
                uint len = reader.ReadUInt32();
                if (len < 6) break;
                long chunkEnd = Math.Min(end, chunkStart + len);

                if (id == ChunkFaceMaterials)
                {
                    string matName = ReadNullString(reader, chunkEnd);
                    if (stream.Position + 2 <= chunkEnd)
                    {
                        int n = reader.ReadUInt16();
                        if (stream.Position + (long)n * 2 <= chunkEnd)
                        {
                            var idx = new int[n];
                            for (int i = 0; i < n; i++) idx[i] = reader.ReadUInt16();
                            faceGroups.Add((matName, idx));
                        }
                    }
                }
                stream.Position = chunkEnd;
            }

            return faces;
        }

        static float[] ComputeSmoothNormals(float[] positions, List<int[]> subMeshes)
        {
            int count = positions.Length / 3;
            var normals = new float[positions.Length];
            foreach (int[] tris in subMeshes)
            {
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    int a = tris[i] * 3, b = tris[i + 1] * 3, c = tris[i + 2] * 3;
                    float e1x = positions[b] - positions[a], e1y = positions[b + 1] - positions[a + 1], e1z = positions[b + 2] - positions[a + 2];
                    float e2x = positions[c] - positions[a], e2y = positions[c + 1] - positions[a + 1], e2z = positions[c + 2] - positions[a + 2];
                    float nx = e1y * e2z - e1z * e2y;
                    float ny = e1z * e2x - e1x * e2z;
                    float nz = e1x * e2y - e1y * e2x;
                    normals[a] += nx; normals[a + 1] += ny; normals[a + 2] += nz;
                    normals[b] += nx; normals[b + 1] += ny; normals[b + 2] += nz;
                    normals[c] += nx; normals[c + 1] += ny; normals[c + 2] += nz;
                }
            }
            for (int i = 0; i < count; i++)
            {
                int o = i * 3;
                float len = MathF.Sqrt(normals[o] * normals[o] + normals[o + 1] * normals[o + 1] + normals[o + 2] * normals[o + 2]);
                if (len > 1e-8f)
                {
                    normals[o] /= len;
                    normals[o + 1] /= len;
                    normals[o + 2] /= len;
                }
                else
                {
                    normals[o] = 0f;
                    normals[o + 1] = 1f;
                    normals[o + 2] = 0f;
                }
            }
            return normals;
        }

        static string ReadNullString(BinaryReader reader, long end)
        {
            Stream stream = reader.BaseStream;
            var bytes = new List<byte>(32);
            while (stream.Position < end)
            {
                byte b = reader.ReadByte();
                if (b == 0) break;
                bytes.Add(b);
            }
            return Encoding.Latin1.GetString(bytes.ToArray());
        }

        static float FiniteOrZero(float v) => float.IsFinite(v) ? v : 0f;

        static float Sanitize01(float v) => float.IsFinite(v) ? Math.Clamp(v, 0f, 1f) : 1f;
    }
}
