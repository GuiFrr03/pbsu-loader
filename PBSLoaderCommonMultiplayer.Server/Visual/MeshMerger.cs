using System;
using System.Collections.Generic;
using PBSLoaderCommonMultiplayer.Protocol.Visual;

namespace PBSLoaderCommonMultiplayer.Server.Visual
{
    /// <summary>Uma submalha pronta para entrar num lote mesclado, já associada à matriz da peça no espaço da seção.</summary>
    internal readonly record struct SubMeshPiece(MeshData Mesh, int SubMesh, float[] Matrix);

    /// <summary>
    /// Junta várias peças que dividem seção, material e marca de luz numa malha só no espaço da seção (matriz identidade),
    /// reduzindo arquivos e chamadas de desenho no LOD2. Matrizes espelhadas (determinante negativo) invertem a ordem dos
    /// triângulos e o sinal das normais transformadas pelo cofator para manter a face voltada para fora.
    /// </summary>
    internal static class MeshMerger
    {
        public static readonly float[] Identity = { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1 };

        /// <summary>
        /// Mescla <paramref name="pieces"/> em uma ou mais malhas de submalha única (só divide se estourar os limites do
        /// <see cref="MeshBinary"/>). Peças vazias são puladas.
        /// </summary>
        public static IReadOnlyList<MeshData> Merge(IReadOnlyList<SubMeshPiece> pieces)
        {
            bool keepNormals = pieces.Count > 0;
            bool keepUvs = pieces.Count > 0;
            foreach (SubMeshPiece piece in pieces)
            {
                if (piece.Mesh.Normals == null) keepNormals = false;
                if (piece.Mesh.Uvs == null) keepUvs = false;
            }

            var batches = new List<MeshData>();
            var positions = new List<float>();
            var normals = keepNormals ? new List<float>() : null;
            var uvs = keepUvs ? new List<float>() : null;
            var indices = new List<int>();
            var remap = new Dictionary<int, int>();

            void Flush()
            {
                if (indices.Count == 0) return;
                batches.Add(new MeshData(positions.ToArray(), normals?.ToArray(), uvs?.ToArray(), new[] { indices.ToArray() }));
                positions.Clear();
                normals?.Clear();
                uvs?.Clear();
                indices.Clear();
            }

            foreach (SubMeshPiece piece in pieces)
            {
                int[] sub = piece.Mesh.SubMeshes[piece.SubMesh];
                if (sub.Length == 0) continue;

                remap.Clear();
                int neededVertices = CountDistinct(sub, remap);
                if (indices.Count > 0 && (positions.Count / 3 + neededVertices > MeshBinary.MaxVertices
                    || indices.Count + sub.Length > MeshBinary.MaxIndicesPerMesh))
                    Flush();

                float[] m = piece.Matrix;
                double det = Determinant3x3(m);
                bool flip = det < 0;
                // Cofator da parte linear 3×3 (transposta da inversa até um escalar): preserva ortogonalidade com escala não uniforme.
                (double k00, double k01, double k02, double k10, double k11, double k12, double k20, double k21, double k22) = Cofactor3x3(m);
                double normalSign = flip ? -1.0 : 1.0;

                remap.Clear();
                int baseVertex = positions.Count / 3;
                float[] srcPos = piece.Mesh.Positions;
                float[]? srcNorm = piece.Mesh.Normals;
                float[]? srcUv = piece.Mesh.Uvs;

                for (int i = 0; i < sub.Length; i += 3)
                {
                    int a = MapVertex(sub[i]);
                    int b = MapVertex(sub[i + 1]);
                    int c = MapVertex(sub[i + 2]);
                    indices.Add(a);
                    if (flip)
                    {
                        indices.Add(c);
                        indices.Add(b);
                    }
                    else
                    {
                        indices.Add(b);
                        indices.Add(c);
                    }
                }

                int MapVertex(int src)
                {
                    if (remap.TryGetValue(src, out int dst)) return dst;
                    dst = baseVertex + remap.Count;
                    remap[src] = dst;

                    float x = srcPos[3 * src], y = srcPos[3 * src + 1], z = srcPos[3 * src + 2];
                    positions.Add(m[0] * x + m[4] * y + m[8] * z + m[12]);
                    positions.Add(m[1] * x + m[5] * y + m[9] * z + m[13]);
                    positions.Add(m[2] * x + m[6] * y + m[10] * z + m[14]);

                    if (normals != null)
                    {
                        double nx = srcNorm![3 * src], ny = srcNorm[3 * src + 1], nz = srcNorm[3 * src + 2];
                        double tx = (k00 * nx + k01 * ny + k02 * nz) * normalSign;
                        double ty = (k10 * nx + k11 * ny + k12 * nz) * normalSign;
                        double tz = (k20 * nx + k21 * ny + k22 * nz) * normalSign;
                        double len = Math.Sqrt(tx * tx + ty * ty + tz * tz);
                        if (len > 1e-12)
                        {
                            normals.Add((float)(tx / len));
                            normals.Add((float)(ty / len));
                            normals.Add((float)(tz / len));
                        }
                        else
                        {
                            normals.Add(0f);
                            normals.Add(1f);
                            normals.Add(0f);
                        }
                    }

                    if (uvs != null)
                    {
                        uvs.Add(srcUv![2 * src]);
                        uvs.Add(srcUv[2 * src + 1]);
                    }
                    return dst;
                }
            }

            Flush();
            return batches;
        }

        static int CountDistinct(int[] sub, Dictionary<int, int> seen)
        {
            foreach (int index in sub) seen[index] = 0;
            return seen.Count;
        }

        static double Determinant3x3(float[] m) =>
            m[0] * ((double)m[5] * m[10] - (double)m[6] * m[9])
            - m[4] * ((double)m[1] * m[10] - (double)m[2] * m[9])
            + m[8] * ((double)m[1] * m[6] - (double)m[2] * m[5]);

        static (double K00, double K01, double K02, double K10, double K11, double K12, double K20, double K21, double K22) Cofactor3x3(float[] m)
        {
            // Colunas da matriz linear: c0=(m0,m1,m2), c1=(m4,m5,m6), c2=(m8,m9,m10). Cofator tem colunas c1×c2, c2×c0, c0×c1.
            double k00 = (double)m[5] * m[10] - (double)m[6] * m[9];
            double k10 = (double)m[6] * m[8] - (double)m[4] * m[10];
            double k20 = (double)m[4] * m[9] - (double)m[5] * m[8];

            double k01 = (double)m[9] * m[2] - (double)m[10] * m[1];
            double k11 = (double)m[10] * m[0] - (double)m[8] * m[2];
            double k21 = (double)m[8] * m[1] - (double)m[9] * m[0];

            double k02 = (double)m[1] * m[6] - (double)m[2] * m[5];
            double k12 = (double)m[2] * m[4] - (double)m[0] * m[6];
            double k22 = (double)m[0] * m[5] - (double)m[1] * m[4];

            return (k00, k01, k02, k10, k11, k12, k20, k21, k22);
        }
    }
}
