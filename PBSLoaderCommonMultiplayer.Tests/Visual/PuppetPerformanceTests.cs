using System;
using System.Collections.Generic;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public class PuppetPerformanceTests
    {
        static List<LodPlayerInput> Crowd(int count, float spacing, Func<ushort, DisplayLod>? current = null)
        {
            var players = new List<LodPlayerInput>();
            for (ushort id = 1; id <= count; id++)
                players.Add(new LodPlayerInput(id, id * spacing, current?.Invoke(id) ?? DisplayLod.Lod2, true, true, true));
            return players;
        }

        static ushort[] IdsAt(IEnumerable<LodDecision> decisions, DisplayLod level) =>
            decisions.Where(d => d.DesiredDisplay == level).Select(d => d.PlayerId).OrderBy(id => id).ToArray();

        [Fact]
        public void DefaultsKeepFewBusesAtFullDetailInACrowd()
        {
            Assert.Equal(3, LodSettings.Default.MaxLod0);
            Assert.Equal(8, LodSettings.Default.MaxLod1);

            IReadOnlyList<LodDecision> decisions = LodPolicy.Evaluate(Crowd(13, 3f));
            Assert.Equal(new ushort[] { 1, 2, 3 }, IdsAt(decisions, DisplayLod.Lod0));
            Assert.Equal(new ushort[] { 4, 5, 6, 7, 8, 9, 10, 11 }, IdsAt(decisions, DisplayLod.Lod1));
            Assert.Equal(new ushort[] { 12, 13 }, IdsAt(decisions, DisplayLod.Lod2));
        }

        [Fact]
        public void Lod1CapDemotesTheFarthestAndKeepsCurrentHoldersOnCloseTies()
        {
            var players = Crowd(6, 10f, id => id == 5 ? DisplayLod.Lod1 : DisplayLod.Lod2)
                .Select(p => p with { DistanceMetres = 50f + p.DistanceMetres })
                .ToList();
            players[3] = players[3] with { DistanceMetres = 98f };
            players[4] = players[4] with { DistanceMetres = 100f };

            IReadOnlyList<LodDecision> decisions = LodPolicy.Evaluate(players, LodSettings.Default with { MaxLod1 = 4 });
            Assert.Equal(new ushort[] { 1, 2, 3, 5 }, IdsAt(decisions, DisplayLod.Lod1));
            Assert.Equal(new ushort[] { 4, 6 }, IdsAt(decisions, DisplayLod.Lod2));
        }

        [Fact]
        public void Lod1CapAlsoReceivesTheLod0Overflow()
        {
            IReadOnlyList<LodDecision> decisions = LodPolicy.Evaluate(Crowd(5, 5f), LodSettings.Default with { MaxLod0 = 1, MaxLod1 = 2 });
            Assert.Equal(new ushort[] { 1 }, IdsAt(decisions, DisplayLod.Lod0));
            Assert.Equal(new ushort[] { 2, 3 }, IdsAt(decisions, DisplayLod.Lod1));
            Assert.Equal(new ushort[] { 4, 5 }, IdsAt(decisions, DisplayLod.Lod2));
        }

        [Fact]
        public void ZeroOrNegativeLod1CapSendsEveryMediumBusToLod2()
        {
            Assert.Empty(IdsAt(LodPolicy.Evaluate(Crowd(4, 30f), LodSettings.Default with { MaxLod1 = 0 }), DisplayLod.Lod1));
            Assert.Empty(IdsAt(LodPolicy.Evaluate(Crowd(4, 30f), LodSettings.Default with { MaxLod1 = -3 }), DisplayLod.Lod1));
        }

        [Fact]
        public void Lod1CapFallsBackToAnAvailableLevel()
        {
            var players = new List<LodPlayerInput>
            {
                new(1, 60f, DisplayLod.Lod1, true, true, true),
                new(2, 90f, DisplayLod.Lod1, false, true, false),
            };
            LodDecision second = LodPolicy.Evaluate(players, LodSettings.Default with { MaxLod1 = 1 })[1];
            Assert.Equal(DisplayLod.Lod2, second.DesiredDisplay);
            Assert.Equal(DisplayLod.Lod1, second.EffectiveDisplay);
        }

        [Theory]
        [InlineData(0.79f, false)]
        [InlineData(0.8f, true)]
        [InlineData(12f, true)]
        [InlineData(0f, false)]
        [InlineData(-1f, false)]
        [InlineData(float.NaN, false)]
        [InlineData(float.PositiveInfinity, false)]
        public void OnlyLargePartsCastShadows(float extent, bool expected) =>
            Assert.Equal(expected, PuppetShadowPolicy.IsShadowCandidate(extent));

        [Fact]
        public void ShadowsGoToTheNearestVisiblePuppets()
        {
            var puppets = new List<(ushort, float?, bool)>
            {
                (1, 30f, true),
                (2, 5f, false),
                (3, 10f, true),
                (4, null, true),
                (5, float.NaN, true),
                (6, -2f, true),
                (7, 10f, true),
                (8, 80f, true),
            };
            Assert.Equal(new[] { 0, 2, 6 }, PuppetShadowPolicy.ShadowedIndices(puppets, 3).OrderBy(i => i).ToArray());
            Assert.Equal(new[] { 2 }, PuppetShadowPolicy.ShadowedIndices(puppets, 1).ToArray());
            Assert.Empty(PuppetShadowPolicy.ShadowedIndices(puppets, 0));
            Assert.Empty(PuppetShadowPolicy.ShadowedIndices(new List<(ushort, float?, bool)>(), 3));
        }

        [Fact]
        public void LoadReportSummarisesTheIntervalAndStartsOver()
        {
            var report = new PuppetLoadReport(10);
            Assert.False(report.IsDue(100));
            Assert.Null(report.TakeReport(100, Array.Empty<PuppetLoad>()));

            report.AddFrame(100, 0.05, 2);
            report.AddFrame(105, 0.15, 6);
            Assert.False(report.IsDue(109.9));
            Assert.Null(report.TakeReport(109.9, Array.Empty<PuppetLoad>()));
            Assert.True(report.IsDue(110));

            var loads = new[]
            {
                new PuppetLoad(DisplayLod.Lod0, 300, 120),
                new PuppetLoad(DisplayLod.Lod1, 450, 0),
                new PuppetLoad(DisplayLod.Lod2, 90, 0),
                new PuppetLoad(DisplayLod.Placeholder, 0, 0),
                new PuppetLoad(DisplayLod.Hidden, -5, -1),
            };
            string? line = report.TakeReport(110, loads);
            Assert.Equal(
                "5 ônibus: LOD0 1, LOD1 1, LOD2 1, holograma 1, oculto 1 | 840 peças, 120 com sombra | 10 FPS, pior quadro 150 ms | multiplayer 4.0 ms/quadro, pior 6.0",
                line);

            Assert.False(report.IsDue(115));
            report.AddFrame(115, 0.02, 1);
            Assert.False(report.IsDue(119));
            Assert.True(report.IsDue(120));
        }

        [Fact]
        public void LoadReportIgnoresInvalidSamples()
        {
            var report = new PuppetLoadReport(1);
            report.AddFrame(0, double.NaN, double.PositiveInfinity);
            report.AddFrame(0.5, -1, -2);
            string? line = report.TakeReport(1, Array.Empty<PuppetLoad>());
            Assert.Equal("0 ônibus: LOD0 0, LOD1 0, LOD2 0, holograma 0, oculto 0 | 0 peças, 0 com sombra | 0 FPS, pior quadro 0 ms | multiplayer 0.0 ms/quadro, pior 0.0", line);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(-1)]
        [InlineData(double.NaN)]
        public void LoadReportRejectsInvalidInterval(double seconds) =>
            Assert.Throws<ArgumentOutOfRangeException>(() => new PuppetLoadReport(seconds));
    }
}
