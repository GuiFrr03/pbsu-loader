using System;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Sync
{
    public class SectionSpaceTests
    {
        static readonly Vector3 SectionAt = new(100, 5, -40);
        static readonly Quaternion FacingEast = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);

        static void AssertNear(Vector3 expected, Vector3 actual) =>
            Assert.True(Vector3.Distance(expected, actual) < 1e-4f, $"esperado {expected}, veio {actual}");

        [Fact]
        public void LocalPointUndoesOnlyPositionAndRotation()
        {
            Vector3 world = SectionAt + Vector3.Transform(new Vector3(1, 2, 3), FacingEast);

            AssertNear(new Vector3(1, 2, 3), SectionSpace.ToLocal(world, SectionAt, FacingEast));
        }

        [Fact]
        public void BoxWrapsTheCornersInSectionSpace()
        {
            Vector3[] local = SectionSpace.Corners(new Vector3(0, 1.5f, -1), new Vector3(2.5f, 3f, 12f));
            Vector3[] world = Array.ConvertAll(local, c => SectionAt + Vector3.Transform(c, FacingEast));

            ColliderBox box = SectionSpace.Box(1, world, SectionAt, FacingEast);

            Assert.Equal((byte)1, box.Section);
            AssertNear(new Vector3(0, 1.5f, -1), box.Center);
            AssertNear(new Vector3(2.5f, 3f, 12f), box.Size);
            Assert.Throws<ArgumentException>(() => SectionSpace.Box(0, Array.Empty<Vector3>(), SectionAt, FacingEast));
        }

        [Fact]
        public void ColliderMustFitTheMeshBoundsWithMargin()
        {
            SectionBox[] bounds = { new(new Vector3(-1.3f, 0, -6), new Vector3(1.3f, 3.2f, 6)) };

            Assert.True(SectionSpace.FitsMeshBounds(new ColliderBox(0, new Vector3(0, 2, 0.5f), new Vector3(2.6f, 3f, 12f)), bounds, 1f));
            Assert.True(SectionSpace.FitsMeshBounds(new ColliderBox(0, new Vector3(0, 1.6f, 0), new Vector3(4.5f, 3.2f, 13.9f)), bounds, 1f));
            Assert.False(SectionSpace.FitsMeshBounds(new ColliderBox(0, new Vector3(0, 1.6f, 0), new Vector3(40f, 3f, 12f)), bounds, 1f));
            Assert.False(SectionSpace.FitsMeshBounds(new ColliderBox(0, new Vector3(0, 6f, 0), new Vector3(1f, 1f, 1f)), bounds, 1f));
            Assert.False(SectionSpace.FitsMeshBounds(new ColliderBox(0, new Vector3(0, 1.6f, -9f), new Vector3(1f, 1f, 1f)), bounds, 1f));
            Assert.False(SectionSpace.FitsMeshBounds(new ColliderBox(1, new Vector3(0, 1.6f, 0), new Vector3(1f, 1f, 1f)), bounds, 1f));
        }

        [Fact]
        public void SeatKeepsItsFacingRelativeToTheSection()
        {
            Vector3 facingLeftInSection = Vector3.Transform(-Vector3.UnitX, FacingEast);

            SeatPlace seat = SectionSpace.Seat(0, SectionAt + Vector3.Transform(new Vector3(0.6f, 1f, 2f), FacingEast), facingLeftInSection, SectionAt, FacingEast);

            AssertNear(new Vector3(0.6f, 1f, 2f), seat.Local);
            Assert.Equal(-90f, seat.YawDegrees, 3);
        }
    }
}
