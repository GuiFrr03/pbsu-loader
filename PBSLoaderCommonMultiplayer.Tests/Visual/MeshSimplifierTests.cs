using System;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonMultiplayer.Server.Visual;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public class MeshSimplifierTests
    {
        [Theory]
        [InlineData(0.3)]
        [InlineData(0.08)]
        public void ClosedSphereReachesTheTargetAndKeepsItsShape(double ratio)
        {
            MeshData sphere = MeshShapes.Sphere(48, 24);
            MeshData simple = MeshSimplifier.Simplify(sphere, ratio);

            MeshBinary.Validate(simple);
            Assert.InRange(simple.TriangleCount, 1, (int)Math.Ceiling(sphere.TriangleCount * ratio) + 2);
            (float[] min, float[] max) = Bounds(simple);
            for (int axis = 0; axis < 3; axis++)
            {
                Assert.InRange(min[axis], -1.01f, -0.85f);
                Assert.InRange(max[axis], 0.85f, 1.01f);
            }
            Assert.NotNull(simple.Uvs);
            Assert.Equal(simple.VertexCount * 2, simple.Uvs!.Length);
        }

        [Fact]
        public void OpenPlaneKeepsItsOutline()
        {
            MeshData plane = MeshShapes.Plane(20, subMeshes: 2);
            MeshData simple = MeshSimplifier.Simplify(plane, 0.1);

            Assert.True(simple.TriangleCount < plane.TriangleCount / 3);
            Assert.Equal(2, simple.SubMeshes.Count);
            Assert.All(simple.SubMeshes, s => Assert.NotEmpty(s));
            foreach ((float x, float z) in new[] { (0f, 0f), (1f, 0f), (0f, 1f), (1f, 1f) })
                Assert.Contains(Enumerable.Range(0, simple.VertexCount), i => simple.Positions[3 * i] == x && simple.Positions[3 * i + 2] == z);
            Assert.Equal(1.0, Area(simple), 3);
        }

        [Fact]
        public void AggressiveSimplificationDoesNotEatOpenSheetsOrCorners()
        {
            MeshData plane = MeshShapes.Plane(12);
            MeshData simple = MeshSimplifier.Simplify(plane, 0.01);

            MeshBinary.Validate(simple);
            Assert.True(simple.TriangleCount >= 2);
            foreach ((float x, float z) in new[] { (0f, 0f), (1f, 0f), (0f, 1f), (1f, 1f) })
                Assert.Contains(Enumerable.Range(0, simple.VertexCount), i => simple.Positions[3 * i] == x && simple.Positions[3 * i + 2] == z);
            Assert.Equal(1.0, Area(simple), 3);
        }

        [Fact]
        public void DetachedQuadsAndNonManifoldCreaseSurviveAggressiveRatio()
        {
            // Três chapas soltas mais uma junção em T (aresta com 3 triângulos): nenhuma pode sumir ao pedir alvo menor.
            var positions = new float[]
            {
                0, 0, 0, 1, 0, 0, 1, 0, 1, 0, 0, 1,
                3, 0, 0, 4, 0, 0, 4, 0, 1, 3, 0, 1,
                6, 0, 0, 7, 0, 0, 7, 0, 1, 6, 0, 1,
                0, 0, 3, 1, 0, 3, 2, 0, 3,
                0, 0, 4, 1, 0, 4, 2, 0, 4,
                0, 1, 3, 1, 1, 3, 2, 1, 3,
                0, 0, 2, 1, 0, 2, 2, 0, 2,
            };
            var indices = new[]
            {
                0, 2, 1, 0, 3, 2,
                4, 6, 5, 4, 7, 6,
                8, 10, 9, 8, 11, 10,
                12, 15, 13, 13, 15, 16, 13, 16, 14, 14, 16, 17,
                12, 13, 18, 13, 19, 18, 13, 14, 19, 14, 20, 19,
                12, 21, 13, 13, 21, 22, 13, 22, 14, 14, 22, 23,
            };
            MeshData simple = MeshSimplifier.Simplify(new MeshData(positions, null, null, new[] { indices }), 0.1);

            MeshBinary.Validate(simple);
            (float[] min, float[] max) = Bounds(simple);
            Assert.Equal(0f, min[0]);
            Assert.Equal(7f, max[0]);
            Assert.Equal(1f, max[1]);
            Assert.Equal(4f, max[2]);
            Assert.Equal(9.0, Area(simple), 3);
        }

        [Fact]
        public void FlatShadedCubeStillSimplifies()
        {
            MeshData cube = MeshShapes.FlatCube(8);
            MeshData simple = MeshSimplifier.Simplify(cube, 0.1);

            Assert.True(simple.TriangleCount <= cube.TriangleCount / 4, $"{simple.TriangleCount} de {cube.TriangleCount}");
            Assert.Equal(6.0, Area(simple), 3);
            for (int i = 0; i < simple.VertexCount; i++)
            {
                float[] normal = simple.Normals!.Skip(3 * i).Take(3).ToArray();
                int axis = Array.FindIndex(normal, n => n != 0);
                Assert.Equal(0.5f, Math.Abs(simple.Positions[3 * i + axis]));
            }
        }

        [Fact]
        public void TinyMeshesAndFullRatioAreReturnedAsTheyAre()
        {
            MeshData plane = MeshShapes.Plane(2);
            Assert.Same(plane, MeshSimplifier.Simplify(plane, 0.1));
            MeshData sphere = MeshShapes.Sphere(8, 4);
            Assert.Same(sphere, MeshSimplifier.Simplify(sphere, 1));
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-0.5)]
        [InlineData(1.5)]
        public void RatioOutsideZeroToOneIsRefused(double ratio)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => MeshSimplifier.Simplify(MeshShapes.Plane(4), ratio));
        }

        [Fact]
        public void DegenerateTrianglesAreDropped()
        {
            var mesh = new MeshData(new float[] { 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0 }, null, null,
                new[] { Enumerable.Repeat(new[] { 0, 1, 2 }, 4).SelectMany(t => t).Concat(Enumerable.Repeat(new[] { 0, 1, 3 }, 6).SelectMany(t => t)).ToArray() });
            MeshData simple = MeshSimplifier.Simplify(mesh, 0.5);
            MeshBinary.Validate(simple);
            Assert.All(Enumerable.Range(0, simple.TriangleCount), t =>
                Assert.Equal(3, simple.SubMeshes[0].Skip(3 * t).Take(3).Select(i => (simple.Positions[3 * i], simple.Positions[3 * i + 2])).Distinct().Count()));
        }

        static (float[] Min, float[] Max) Bounds(MeshData mesh)
        {
            var min = new[] { float.MaxValue, float.MaxValue, float.MaxValue };
            var max = new[] { float.MinValue, float.MinValue, float.MinValue };
            for (int i = 0; i < mesh.VertexCount; i++)
            {
                for (int axis = 0; axis < 3; axis++)
                {
                    min[axis] = Math.Min(min[axis], mesh.Positions[3 * i + axis]);
                    max[axis] = Math.Max(max[axis], mesh.Positions[3 * i + axis]);
                }
            }
            return (min, max);
        }

        static double Area(MeshData mesh)
        {
            double area = 0;
            foreach (int[] indices in mesh.SubMeshes)
            {
                for (int i = 0; i < indices.Length; i += 3)
                {
                    double[] a = Point(mesh, indices[i]), b = Point(mesh, indices[i + 1]), c = Point(mesh, indices[i + 2]);
                    double ux = b[0] - a[0], uy = b[1] - a[1], uz = b[2] - a[2], vx = c[0] - a[0], vy = c[1] - a[1], vz = c[2] - a[2];
                    double x = uy * vz - uz * vy, y = uz * vx - ux * vz, z = ux * vy - uy * vx;
                    area += 0.5 * Math.Sqrt(x * x + y * y + z * z);
                }
            }
            return area;
        }

        static double[] Point(MeshData mesh, int i) => new double[] { mesh.Positions[3 * i], mesh.Positions[3 * i + 1], mesh.Positions[3 * i + 2] };
    }
}
