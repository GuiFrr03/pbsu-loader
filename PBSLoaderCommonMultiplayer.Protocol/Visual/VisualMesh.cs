using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using PBSLoaderCommonMultiplayer.Protocol.Content;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>
    /// Malha de uma peça do fantoche: posições, normais e UV por vértice (normais e UV podem faltar) e uma lista de
    /// triângulos por submalha, que é por material. Coordenadas no espaço da peça, como o Unity as dá.
    /// </summary>
    public sealed class MeshData
    {
        public MeshData(float[] positions, float[]? normals, float[]? uvs, IReadOnlyList<int[]> subMeshes)
        {
            Positions = positions;
            Normals = normals;
            Uvs = uvs;
            SubMeshes = subMeshes;
        }

        /// <summary>x, y, z de cada vértice.</summary>
        public float[] Positions { get; }

        /// <summary>x, y, z de cada vértice, ou null.</summary>
        public float[]? Normals { get; }

        /// <summary>u, v de cada vértice, ou null.</summary>
        public float[]? Uvs { get; }

        /// <summary>Índices de vértice, três por triângulo, por submalha.</summary>
        public IReadOnlyList<int[]> SubMeshes { get; }

        public int VertexCount => Positions.Length / 3;

        public int TriangleCount
        {
            get
            {
                int count = 0;
                foreach (int[] indices in SubMeshes) count += indices.Length / 3;
                return count;
            }
        }
    }

    /// <summary>
    /// O <c>.pbsmesh</c>: cabeçalho fixo e os arrays em little-endian. O cliente recebe isso da rede, então o tamanho é
    /// conferido pelo cabeçalho antes de alocar e cada índice é conferido contra o número de vértices.
    /// </summary>
    public static class MeshBinary
    {
        public const string Extension = ".pbsmesh";
        public const int MaxVertices = 1 << 20;
        public const int MaxSubMeshes = 64;
        public const int MaxIndicesPerMesh = 3 * (1 << 21);

        static readonly byte[] Magic = Encoding.ASCII.GetBytes("PBMS");
        const ushort Version = 1;
        const byte HasNormals = 1;
        const byte HasUvs = 2;

        public static byte[] Write(MeshData mesh)
        {
            Validate(mesh);
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(Magic);
                writer.Write(Version);
                writer.Write((byte)((mesh.Normals != null ? HasNormals : 0) | (mesh.Uvs != null ? HasUvs : 0)));
                writer.Write(mesh.VertexCount);
                writer.Write(mesh.SubMeshes.Count);
                foreach (int[] indices in mesh.SubMeshes) writer.Write(indices.Length);
                WriteFloats(writer, mesh.Positions);
                if (mesh.Normals != null) WriteFloats(writer, mesh.Normals);
                if (mesh.Uvs != null) WriteFloats(writer, mesh.Uvs);
                foreach (int[] indices in mesh.SubMeshes)
                {
                    foreach (int index in indices) writer.Write(index);
                }
            }
            return stream.ToArray();
        }

        /// <summary>Lê e valida. Qualquer problema vira <see cref="ContentRejectedException"/>.</summary>
        public static MeshData Read(byte[] data)
        {
            try
            {
                using var reader = new BinaryReader(new MemoryStream(data, writable: false));
                (byte flags, int vertices, int[] counts) = ReadHeader(reader, data.Length);
                bool hasNormals = (flags & HasNormals) != 0, hasUvs = (flags & HasUvs) != 0;
                int floatsPerVertex = 3 + (hasNormals ? 3 : 0) + (hasUvs ? 2 : 0);
                long expected = reader.BaseStream.Position + 4L * ((long)vertices * floatsPerVertex + counts.Sum(c => (long)c));
                if (expected != data.Length) throw Reject("mesh size does not match its header");

                float[] positions = ReadFloats(reader, vertices * 3);
                float[]? normals = hasNormals ? ReadFloats(reader, vertices * 3) : null;
                float[]? uvs = hasUvs ? ReadFloats(reader, vertices * 2) : null;
                var subMeshes = new List<int[]>(counts.Length);
                foreach (int count in counts) subMeshes.Add(ReadInts(reader, count));
                var mesh = new MeshData(positions, normals, uvs, subMeshes);
                Validate(mesh);
                return mesh;
            }
            catch (EndOfStreamException)
            {
                throw Reject("truncated mesh");
            }
        }

        static (byte Flags, int Vertices, int[] IndexCounts) ReadHeader(BinaryReader reader, int length)
        {
            if (length < 15 || !reader.ReadBytes(4).AsSpan().SequenceEqual(Magic)) throw Reject("not a mesh file");
            if (reader.ReadUInt16() != Version) throw Reject("unsupported mesh version");
            byte flags = reader.ReadByte();
            if ((flags & ~(HasNormals | HasUvs)) != 0) throw Reject("unknown mesh flags");
            int vertices = reader.ReadInt32();
            int subMeshCount = reader.ReadInt32();
            if (vertices < 0 || vertices > MaxVertices) throw Reject("too many vertices");
            if (subMeshCount < 1 || subMeshCount > MaxSubMeshes) throw Reject("bad submesh count");
            var counts = new int[subMeshCount];
            long total = 0;
            for (int i = 0; i < subMeshCount; i++)
            {
                counts[i] = reader.ReadInt32();
                if (counts[i] < 0 || counts[i] % 3 != 0) throw Reject("bad index count");
                total += counts[i];
            }
            if (total > MaxIndicesPerMesh) throw Reject("too many triangles");
            return (flags, vertices, counts);
        }

        static int[] ReadInts(BinaryReader reader, int count)
        {
            var values = new int[count];
            for (int i = 0; i < count; i++) values[i] = reader.ReadInt32();
            return values;
        }

        /// <summary>Confere tamanhos, faixas e números finitos; lança <see cref="ContentRejectedException"/>.</summary>
        public static void Validate(MeshData mesh)
        {
            if (mesh.Positions.Length % 3 != 0) throw Reject("bad position array");
            int vertices = mesh.VertexCount;
            if (vertices > MaxVertices) throw Reject("too many vertices");
            if (mesh.Normals != null && mesh.Normals.Length != vertices * 3) throw Reject("bad normal array");
            if (mesh.Uvs != null && mesh.Uvs.Length != vertices * 2) throw Reject("bad uv array");
            if (mesh.SubMeshes.Count < 1 || mesh.SubMeshes.Count > MaxSubMeshes) throw Reject("bad submesh count");
            RequireFinite(mesh.Positions);
            if (mesh.Normals != null) RequireFinite(mesh.Normals);
            if (mesh.Uvs != null) RequireFinite(mesh.Uvs);
            long total = 0;
            foreach (int[] indices in mesh.SubMeshes)
            {
                if (indices.Length % 3 != 0) throw Reject("bad index count");
                total += indices.Length;
                foreach (int index in indices)
                {
                    if ((uint)index >= (uint)vertices) throw Reject("index out of range");
                }
            }
            if (total > MaxIndicesPerMesh) throw Reject("too many triangles");
        }

        static void RequireFinite(float[] values)
        {
            foreach (float value in values)
            {
                if (!float.IsFinite(value)) throw Reject("non-finite number in mesh");
            }
        }

        static void WriteFloats(BinaryWriter writer, float[] values)
        {
            foreach (float value in values) writer.Write(value);
        }

        static float[] ReadFloats(BinaryReader reader, int count)
        {
            var values = new float[count];
            for (int i = 0; i < count; i++) values[i] = reader.ReadSingle();
            return values;
        }

        static ContentRejectedException Reject(string reason) => new(reason);
    }
}
