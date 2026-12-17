using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public class IdleVisualBudgetTests
    {
        const long Mb = 1L << 20;

        [Fact]
        public void VisualsThatFitStayLoadedForMinutes()
        {
            var idle = new[]
            {
                new IdleVisual("lod0-a", 0, 103 * Mb, 60_000),
                new IdleVisual("lod0-b", 0, 92 * Mb, 4 * 60_000),
                new IdleVisual("lod2-a", 2, 2 * Mb, 9 * 60_000),
            };

            Assert.Empty(IdleVisualBudget.PickToUnload(idle));
        }

        [Fact]
        public void ExpiredVisualsLeaveEvenUnderBudget()
        {
            var idle = new[]
            {
                new IdleVisual("lod1", 1, 20 * Mb, IdleVisualBudget.MaxIdleMs),
                new IdleVisual("lod2", 2, 2 * Mb, IdleVisualBudget.MaxIdleLod2Ms),
                new IdleVisual("lod2-novo", 2, 2 * Mb, IdleVisualBudget.MaxIdleMs),
            };

            Assert.Equal(new[] { "lod1", "lod2" }, IdleVisualBudget.PickToUnload(idle).OrderBy(k => k));
        }

        [Fact]
        public void OverBudgetTheLongestIdleLeavesFirst()
        {
            var idle = new[]
            {
                new IdleVisual("recente", 0, 300 * Mb, 40_000),
                new IdleVisual("antigo", 0, 300 * Mb, 120_000),
                new IdleVisual("meio", 0, 300 * Mb, 80_000),
            };

            Assert.Equal(new[] { "antigo", "meio" }, IdleVisualBudget.PickToUnload(idle, 512 * Mb));
        }

        [Fact]
        public void NothingLeavesBeforeTheMinimumIdleEvenOverBudget()
        {
            var idle = new[] { new IdleVisual("a", 0, 900 * Mb, 10_000), new IdleVisual("b", 0, 900 * Mb, 29_999) };

            Assert.Empty(IdleVisualBudget.PickToUnload(idle, 512 * Mb));
        }
    }
}
