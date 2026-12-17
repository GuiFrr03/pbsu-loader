using System;
using System.Collections.Generic;
using System.Numerics;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>Caixa alinhada aos eixos da seção, em metros.</summary>
    public readonly record struct SectionBox(Vector3 Min, Vector3 Max)
    {
        public Vector3 Size => Max - Min;

        public Vector3 Center => (Min + Max) * 0.5f;
    }

    /// <summary>Tamanho de cada seção do fantoche, para a forma provisória e o colisor.</summary>
    public static class PuppetBounds
    {
        /// <summary>
        /// Caixa usada antes do pacote chegar: um ônibus de 12 m, 2,55 m de largura e 3,2 m de altura, com a origem no chão,
        /// no centro, e o comprimento em Z.
        /// </summary>
        public static readonly SectionBox Default = new(new Vector3(-1.275f, 0f, -6f), new Vector3(1.275f, 3.2f, 6f));

        /// <summary>
        /// Caixa de cada seção no espaço dela, a partir dos vértices de todas as peças. Seção sem peça fica com
        /// <see cref="Default"/>.
        /// </summary>
        public static IReadOnlyList<SectionBox> OfSections(LoadedVisualPackage loaded)
        {
            VisualPackage package = loaded.Package;
            var min = new Vector3[package.Sections.Count];
            var max = new Vector3[package.Sections.Count];
            var seen = new bool[package.Sections.Count];
            Array.Fill(min, new Vector3(float.MaxValue));
            Array.Fill(max, new Vector3(float.MinValue));
            foreach (VisualPart part in package.Parts)
            {
                float[] positions = loaded.Meshes[part.Mesh].Positions;
                float[] m = part.Matrix;
                for (int i = 0; i + 2 < positions.Length; i += 3)
                {
                    Vector3 point = Transform(m, positions[i], positions[i + 1], positions[i + 2]);
                    min[part.Section] = Vector3.Min(min[part.Section], point);
                    max[part.Section] = Vector3.Max(max[part.Section], point);
                    seen[part.Section] = true;
                }
            }
            var boxes = new SectionBox[package.Sections.Count];
            for (int s = 0; s < boxes.Length; s++) boxes[s] = seen[s] ? new SectionBox(min[s], max[s]) : Default;
            return boxes;
        }

        /// <summary>Distância no plano da seção de um ponto local até a caixa; zero se o ponto está sobre ela.</summary>
        public static float HorizontalDistance(SectionBox box, Vector3 local)
        {
            float dx = MathF.Max(0f, MathF.Max(box.Min.X - local.X, local.X - box.Max.X));
            float dz = MathF.Max(0f, MathF.Max(box.Min.Z - local.Z, local.Z - box.Max.Z));
            return MathF.Sqrt(dx * dx + dz * dz);
        }

        /// <summary>Ponto pela matriz do pacote: 16 floats coluna a coluna, translação em 12, 13 e 14.</summary>
        public static Vector3 Transform(float[] m, float x, float y, float z) => new(
            m[0] * x + m[4] * y + m[8] * z + m[12],
            m[1] * x + m[5] * y + m[9] * z + m[13],
            m[2] * x + m[6] * y + m[10] * z + m[14]);
    }
}
