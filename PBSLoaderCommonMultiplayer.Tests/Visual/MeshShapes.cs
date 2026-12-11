using System;
using System.Collections.Generic;
using PBSLoaderCommonMultiplayer.Protocol.Visual;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    /// <summary>Malhas geradas para os testes, no jeito do Unity: vértices duplicados em costura de UV e em quina dura.</summary>
    internal static class MeshShapes
    {
        /// <summary>Esfera fechada com a costura de UV em longitude 0 (a primeira e a última coluna repetem posição).</summary>
        public static MeshData Sphere(int columns, int rows)
        {
            var positions = new List<float>();
            var normals = new List<float>();
            var uvs = new List<float>();
            for (int r = 0; r <= rows; r++)
            {
                double polar = Math.PI * r / rows;
                for (int c = 0; c <= columns; c++)
                {
                    double azimuth = 2 * Math.PI * (c % columns) / columns;
                    float x = (float)(Math.Sin(polar) * Math.Cos(azimuth)), y = (float)Math.Cos(polar), z = (float)(Math.Sin(polar) * Math.Sin(azimuth));
                    if (r == 0 || r == rows) x = z = 0;
                    positions.AddRange(new[] { x, y, z });
                    normals.AddRange(new[] { x, y, z });
                    uvs.AddRange(new[] { (float)c / columns, (float)r / rows });
                }
            }
            var indices = new List<int>();
            for (int r = 0; r < rows; r++)
            {
                for (int c = 0; c < columns; c++)
                {
                    int a = r * (columns + 1) + c, b = a + 1, d = a + columns + 1, e = d + 1;
                    if (r > 0) indices.AddRange(new[] { a, b, d });
                    if (r < rows - 1) indices.AddRange(new[] { b, e, d });
                }
            }
            return new MeshData(positions.ToArray(), normals.ToArray(), uvs.ToArray(), new[] { indices.ToArray() });
        }

        /// <summary>Plano aberto de <paramref name="cells"/>×<paramref name="cells"/> quadrados, de 0 a 1 em x e z.</summary>
        public static MeshData Plane(int cells, int subMeshes = 1)
        {
            var positions = new List<float>();
            for (int z = 0; z <= cells; z++)
            {
                for (int x = 0; x <= cells; x++) positions.AddRange(new[] { (float)x / cells, 0f, (float)z / cells });
            }
            var lists = new List<int>[subMeshes];
            for (int s = 0; s < subMeshes; s++) lists[s] = new List<int>();
            for (int z = 0; z < cells; z++)
            {
                for (int x = 0; x < cells; x++)
                {
                    int a = z * (cells + 1) + x, b = a + 1, c = a + cells + 1, d = c + 1;
                    lists[x * subMeshes / cells].AddRange(new[] { a, c, b, b, c, d });
                }
            }
            return new MeshData(positions.ToArray(), null, null, Array.ConvertAll(lists, l => l.ToArray()));
        }

        /// <summary>Cubo de lado 1 com faces chapadas: cada face tem os próprios vértices, como o Unity importa uma quina dura.</summary>
        public static MeshData FlatCube(int cellsPerFace)
        {
            var positions = new List<float>();
            var normals = new List<float>();
            var indices = new List<int>();
            for (int axis = 0; axis < 3; axis++)
            {
                foreach (int sign in new[] { -1, 1 })
                {
                    int start = positions.Count / 3;
                    for (int v = 0; v <= cellsPerFace; v++)
                    {
                        for (int u = 0; u <= cellsPerFace; u++)
                        {
                            var p = new float[3];
                            p[axis] = sign * 0.5f;
                            p[(axis + 1) % 3] = (float)u / cellsPerFace - 0.5f;
                            p[(axis + 2) % 3] = (float)v / cellsPerFace - 0.5f;
                            positions.AddRange(p);
                            var n = new float[3];
                            n[axis] = sign;
                            normals.AddRange(n);
                        }
                    }
                    for (int v = 0; v < cellsPerFace; v++)
                    {
                        for (int u = 0; u < cellsPerFace; u++)
                        {
                            int a = start + v * (cellsPerFace + 1) + u, b = a + 1, c = a + cellsPerFace + 1, d = c + 1;
                            if (sign > 0) indices.AddRange(new[] { a, b, c, b, d, c });
                            else indices.AddRange(new[] { a, c, b, b, c, d });
                        }
                    }
                }
            }
            return new MeshData(positions.ToArray(), normals.ToArray(), null, new[] { indices.ToArray() });
        }
    }
}
