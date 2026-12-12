using PBSLoaderCommonMultiplayer.Protocol.Sync;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Sync
{
    public sealed class TrafficLightClockTests
    {
        [Fact]
        public void SeedIsDeterministicAcrossSmallPositionJitterAndCase()
        {
            uint a = TrafficLightClock.SeedOf("Semaforo_Centro", 120.1f, -44.2f);
            uint b = TrafficLightClock.SeedOf("semaforo_centro", 120.3f, -43.9f);
            uint far = TrafficLightClock.SeedOf("Semaforo_Centro", 140.0f, -44.0f);
            Assert.Equal(a, b);
            Assert.NotEqual(a, far);
            Assert.NotEqual(0u, TrafficLightClock.SeedOf(null, 0f, 0f));
        }

        [Fact]
        public void EvaluateUniformCyclesDeterministicallyThroughAllPhases()
        {
            (int p0, float e0) = TrafficLightClock.EvaluateUniform(0.0, 0u, 4, 10f);
            Assert.Equal(0, p0);
            Assert.InRange(e0, 0f, 0.01f);

            (int p1, float e1) = TrafficLightClock.EvaluateUniform(12.5, 0u, 4, 10f);
            Assert.Equal(1, p1);
            Assert.InRange(e1, 2.49f, 2.51f);

            (int pWrap, float eWrap) = TrafficLightClock.EvaluateUniform(43.0, 0u, 4, 10f);
            Assert.Equal(0, pWrap);
            Assert.InRange(eWrap, 2.99f, 3.01f);

            // Tempo negativo ou parâmetros inválidos não quebram nem saem do intervalo.
            (int pNeg, float eNeg) = TrafficLightClock.EvaluateUniform(-5.0, 0u, 4, 10f);
            Assert.Equal(3, pNeg);
            Assert.InRange(eNeg, 4.99f, 5.01f);

            Assert.Equal((0, 0f), TrafficLightClock.EvaluateUniform(10.0, 0u, 0, 10f));
            Assert.Equal((0, 0f), TrafficLightClock.EvaluateUniform(10.0, 0u, 4, 0f));
            Assert.Equal((0, 0f), TrafficLightClock.EvaluateUniform(10.0, 0u, 4, float.NaN));
        }

        [Fact]
        public void EvaluateHandlesVariablePhaseDurationsAndSkipsZeroPhases()
        {
            float[] durations = { 15f, 3f, 0f, 20f };
            (int p0, float e0) = TrafficLightClock.Evaluate(5.0, 0u, durations);
            Assert.Equal(0, p0);
            Assert.InRange(e0, 4.99f, 5.01f);

            (int p1, float e1) = TrafficLightClock.Evaluate(16.0, 0u, durations);
            Assert.Equal(1, p1);
            Assert.InRange(e1, 0.99f, 1.01f);

            (int p3, float e3) = TrafficLightClock.Evaluate(20.0, 0u, durations);
            Assert.Equal(3, p3);
            Assert.InRange(e3, 1.99f, 2.01f);

            Assert.Equal((0, 0f), TrafficLightClock.Evaluate(10.0, 0u, System.Array.Empty<float>()));
            Assert.Equal((0, 0f), TrafficLightClock.Evaluate(10.0, 0u, new[] { 0f, -1f }));
        }
    }
}
