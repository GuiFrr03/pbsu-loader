using System;
using System.Collections.Generic;
using System.Numerics;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    public readonly record struct WireSegment(Vector3 From, Vector3 To);

    /// <summary>Malha pronta para o Unity: triângulos dos traços grossos e, numa segunda submalha, as mesmas arestas como linhas.</summary>
    public sealed record WireMeshData(float[] Positions, int[] Triangles, int[] Lines);

    /// <summary>
    /// Contorno de ônibus em arame, desenhado no lugar do fantoche enquanto o pacote dele não está montado: perfil com o
    /// teto chanfrado nas pontas, linha das janelas, colunas e rodas, dentro da caixa da seção.
    /// </summary>
    public static class HologramShape
    {
        const float WheelRadius = 0.5f;
        const int WheelSides = 10;
        const float PillarSpacing = 2.2f;
        const float MinSide = 0.1f;

        /// <summary>Arestas do contorno. O comprimento é o maior lado horizontal da caixa.</summary>
        public static IReadOnlyList<WireSegment> Bus(SectionBox box)
        {
            var frame = new BoxFrame(box);
            float length = frame.Length, width = frame.Width, height = frame.Height;
            float wheel = MathF.Min(WheelRadius, height * 0.18f);
            float skirt = wheel * 0.8f;
            float chamfer = MathF.Min(0.45f, MathF.Min(height, length) * 0.15f);
            float belt = skirt + (height - skirt) * 0.38f;
            var profile = new (float L, float Y)[]
            {
                (0, skirt), (0, height - chamfer), (chamfer, height), (length - chamfer, height), (length, height - chamfer), (length, skirt),
            };

            var segments = new List<WireSegment>();
            foreach (float side in new[] { 0f, width })
            {
                for (int i = 0; i < profile.Length; i++)
                {
                    (float l0, float y0) = profile[i];
                    (float l1, float y1) = profile[(i + 1) % profile.Length];
                    segments.Add(new WireSegment(frame.At(l0, y0, side), frame.At(l1, y1, side)));
                }
                segments.Add(new WireSegment(frame.At(0, belt, side), frame.At(length, belt, side)));
                int pillars = Math.Max(0, (int)(length / PillarSpacing) - 1);
                for (int p = 1; p <= pillars; p++)
                {
                    float l = length * p / (pillars + 1);
                    segments.Add(new WireSegment(frame.At(l, belt, side), frame.At(l, height, side)));
                }
                foreach (float axle in new[] { length * 0.2f, length * 0.8f }) AddWheel(segments, frame, axle, wheel, side);
            }
            foreach ((float l, float y) in profile) segments.Add(new WireSegment(frame.At(l, y, 0), frame.At(l, y, width)));
            return segments;
        }

        /// <summary>Retângulo da planta da caixa na altura <see cref="SectionBox.Min"/>.Y: o anel que sobe com o progresso.</summary>
        public static IReadOnlyList<WireSegment> Ring(SectionBox box)
        {
            var frame = new BoxFrame(box);
            Vector3 a = frame.At(0, 0, 0), b = frame.At(frame.Length, 0, 0), c = frame.At(frame.Length, 0, frame.Width), d = frame.At(0, 0, frame.Width);
            return new[] { new WireSegment(a, b), new WireSegment(b, c), new WireSegment(c, d), new WireSegment(d, a) };
        }

        static void AddWheel(List<WireSegment> segments, BoxFrame frame, float axle, float radius, float side)
        {
            for (int i = 0; i < WheelSides; i++)
            {
                float a0 = MathF.Tau * i / WheelSides, a1 = MathF.Tau * (i + 1) / WheelSides;
                segments.Add(new WireSegment(
                    frame.At(axle + MathF.Cos(a0) * radius, radius + MathF.Sin(a0) * radius, side),
                    frame.At(axle + MathF.Cos(a1) * radius, radius + MathF.Sin(a1) * radius, side)));
            }
        }

        /// <summary>
        /// Caixa de altura 1, com a planta da seção e a base em y = 0: o volume translúcido que enche com o progresso,
        /// escalado em Y pelo chamador. 8 vértices e 12 triângulos.
        /// </summary>
        public static WireMeshData FillBox(SectionBox box)
        {
            float x0 = box.Min.X, x1 = box.Max.X, z0 = box.Min.Z, z1 = box.Max.Z;
            float[] positions =
            {
                x0, 0, z0, x1, 0, z0, x1, 0, z1, x0, 0, z1,
                x0, 1, z0, x1, 1, z0, x1, 1, z1, x0, 1, z1,
            };
            int[] triangles =
            {
                0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7,
                0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5,
                2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
            };
            return new WireMeshData(positions, triangles, Array.Empty<int>());
        }

        /// <summary>
        /// Cada aresta vira um prisma de seção quadrada com <paramref name="thickness"/> metros de lado (8 vértices, 8
        /// triângulos), visível de perto, e uma linha, que o Unity desenha com um pixel mesmo de longe.
        /// </summary>
        public static WireMeshData Beams(IReadOnlyList<WireSegment> segments, float thickness)
        {
            var positions = new float[segments.Count * 8 * 3];
            var triangles = new int[segments.Count * 8 * 3];
            var lines = new int[segments.Count * 2];
            float half = thickness * 0.5f;
            for (int s = 0; s < segments.Count; s++)
            {
                (Vector3 u, Vector3 v) = Perpendiculars(segments[s]);
                Vector3[] corners = { (u + v) * half, (u - v) * half, (-u - v) * half, (-u + v) * half };
                int first = s * 8;
                for (int c = 0; c < 4; c++)
                {
                    Write(positions, first + c, segments[s].From + corners[c]);
                    Write(positions, first + 4 + c, segments[s].To + corners[c]);
                }
                for (int c = 0; c < 4; c++)
                {
                    int next = (c + 1) % 4, at = (s * 8 + c * 2) * 3;
                    triangles[at] = first + c;
                    triangles[at + 1] = first + 4 + c;
                    triangles[at + 2] = first + 4 + next;
                    triangles[at + 3] = first + c;
                    triangles[at + 4] = first + 4 + next;
                    triangles[at + 5] = first + next;
                }
                lines[s * 2] = first;
                lines[s * 2 + 1] = first + 4;
            }
            return new WireMeshData(positions, triangles, lines);
        }

        static (Vector3 U, Vector3 V) Perpendiculars(WireSegment segment)
        {
            Vector3 direction = segment.To - segment.From;
            direction = direction.LengthSquared() > 1e-12f ? Vector3.Normalize(direction) : Vector3.UnitY;
            Vector3 reference = MathF.Abs(Vector3.Dot(direction, Vector3.UnitY)) > 0.9f ? Vector3.UnitX : Vector3.UnitY;
            Vector3 u = Vector3.Normalize(Vector3.Cross(direction, reference));
            return (u, Vector3.Cross(direction, u));
        }

        static void Write(float[] positions, int vertex, Vector3 value)
        {
            positions[vertex * 3] = value.X;
            positions[vertex * 3 + 1] = value.Y;
            positions[vertex * 3 + 2] = value.Z;
        }

        /// <summary>Eixos da caixa: comprimento no maior lado horizontal, largura no outro, altura em Y.</summary>
        readonly struct BoxFrame
        {
            readonly Vector3 _min;
            readonly bool _alongZ;

            internal BoxFrame(SectionBox box)
            {
                _min = box.Min;
                Vector3 size = Vector3.Max(box.Size, new Vector3(MinSide));
                _alongZ = size.Z >= size.X;
                Length = _alongZ ? size.Z : size.X;
                Width = _alongZ ? size.X : size.Z;
                Height = size.Y;
            }

            internal float Length { get; }
            internal float Width { get; }
            internal float Height { get; }

            internal Vector3 At(float l, float y, float w) =>
                _alongZ ? new Vector3(_min.X + w, _min.Y + y, _min.Z + l) : new Vector3(_min.X + l, _min.Y + y, _min.Z + w);
        }
    }
}
