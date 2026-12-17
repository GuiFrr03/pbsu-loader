using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public class PuppetBoundsDistanceTests
    {
        static readonly SectionBox Bus = new(new Vector3(-1.3f, 0, -6), new Vector3(1.3f, 3.2f, 6));

        [Theory]
        [InlineData(0f, 0f, 0f)]
        [InlineData(2.3f, 1f, 1f)]
        [InlineData(-4.3f, 0f, 3f)]
        [InlineData(0f, 9f, 3f)]
        [InlineData(4.3f, -10f, 5f)]
        public void DistanceIsMeasuredOnTheFloorPlane(float x, float z, float expected)
        {
            Assert.Equal(expected, PuppetBounds.HorizontalDistance(Bus, new Vector3(x, 50f, z)), 3);
        }
    }
}
