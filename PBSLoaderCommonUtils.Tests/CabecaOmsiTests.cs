using System.Numerics;
using PBSLoaderCommonUtils.Partida;
using Xunit;

namespace PBSLoaderCommonUtils.Tests
{
    public class CabecaOmsiTests
    {
        const float Dt = 0.02f;

        static CabecaOmsi Rodar(float segundos, System.Func<float, Vector3> velocidade, float rapidez = 10f)
        {
            var cabeca = new CabecaOmsi();
            for (float t = 0; t < segundos; t += Dt) cabeca.Passo(Dt, velocidade(t), rapidez);
            return cabeca;
        }

        [Fact]
        public void BrakingThrowsTheHeadForward()
        {
            // 15 m/s freando a 3 m/s²: a cabeça vai para a frente, perto do equilíbrio a/k = 10 cm.
            CabecaOmsi cabeca = Rodar(2f, t => new Vector3(0, 0, 15f - 3f * t));

            Assert.InRange(cabeca.Deslocamento.Z, 0.08f, 0.12f);
            Assert.Equal(0f, cabeca.Deslocamento.X, 3);
        }

        [Fact]
        public void PullingAwayIsStoppedByTheBackrest()
        {
            CabecaOmsi cabeca = Rodar(2f, t => new Vector3(0, 0, 2f + 4f * t));

            Assert.Equal(-CabecaOmsi.LimiteTras, cabeca.Deslocamento.Z, 4);
        }

        [Fact]
        public void TheHeadGoesBackToTheCentreAtSteadySpeed()
        {
            var cabeca = new CabecaOmsi();
            for (float t = 0; t < 1f; t += Dt) cabeca.Passo(Dt, new Vector3(0, 0, 15f - 3f * t), 10f);
            for (int i = 0; i < 300; i++) cabeca.Passo(Dt, new Vector3(0, 0, 12f), 10f);

            Assert.True(cabeca.Deslocamento.Length() < 0.002f);
        }

        [Fact]
        public void StandingStillOnlyTheVerticalSwings()
        {
            // Parado, um empurrão lateral (alguém subindo pela porta) não balança a cabeça para o lado.
            CabecaOmsi cabeca = Rodar(0.5f, t => new Vector3(t < 0.1f ? 0.5f * t / 0.1f : 0.5f, 0.3f * t, 0), rapidez: 0f);

            Assert.Equal(0f, cabeca.Deslocamento.X, 4);
            Assert.NotEqual(0f, cabeca.Deslocamento.Y);
        }

        [Fact]
        public void AnAbsurdSpikeIsClampedAndInvalidStepsAreIgnored()
        {
            var cabeca = new CabecaOmsi();
            cabeca.Passo(Dt, Vector3.Zero, 10f);
            cabeca.Passo(Dt, new Vector3(500f, 0, 0), 10f);
            cabeca.Passo(Dt, new Vector3(float.NaN, 0, 0), 10f);
            cabeca.Passo(0f, Vector3.Zero, 10f);

            Assert.InRange(cabeca.Deslocamento.X, -CabecaOmsi.LimiteLado, CabecaOmsi.LimiteLado);
            Assert.True(float.IsFinite(cabeca.Deslocamento.Length()));
        }

        [Fact]
        public void IntensityScalesWhatReachesTheCamera()
        {
            CabecaOmsi cabeca = Rodar(2f, t => new Vector3(0, 0, 15f - 3f * t));
            cabeca.Intensidade = 0.5f;

            Assert.Equal(cabeca.Deslocamento.Z * 0.5f, cabeca.DeslocamentoAplicado.Z, 5);
        }
    }
}
