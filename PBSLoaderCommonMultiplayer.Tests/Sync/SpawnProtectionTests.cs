using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Sync
{
    public sealed class SpawnProtectionTests
    {
        [Fact]
        public void TeleportJumpDistinguishesFastDrivingFromRepositioning()
        {
            var origin = new Vector3(100f, 10f, 200f);

            // Direção normal a ~90 km/h (25 m/s) em 0,1 s = 2,5 m -> não é teleporte.
            Assert.False(SpawnProtection.IsTeleportJump(origin, origin + new Vector3(2.5f, 0f, 0f), 0.1f));

            // Direção em velocidade alta perto do teto do protocolo durante um soluço de 0,15 s -> não é teleporte.
            float fastStep = (ProtocolLimits.MaxSpeed - 5f) * 0.15f;
            Assert.False(SpawnProtection.IsTeleportJump(origin, origin + new Vector3(fastStep, 0f, 0f), 0.15f));

            // Salto repentino de 8 m em 1 quadro (câmera livre / respawn / troca de linha) -> teleporte!
            Assert.True(SpawnProtection.IsTeleportJump(origin, origin + new Vector3(8f, 0f, 0f), 0.016f));

            // Salto vertical de 5 m ao pousar da câmera livre -> teleporte!
            Assert.True(SpawnProtection.IsTeleportJump(origin, origin + new Vector3(0f, 5f, 0f), 0.016f));

            // Pequeno ajuste de 3 m -> abaixo do limiar mínimo.
            Assert.False(SpawnProtection.IsTeleportJump(origin, origin + new Vector3(3f, 0f, 0f), 0.016f));

            // Coordenadas inválidas nunca disparam.
            Assert.False(SpawnProtection.IsTeleportJump(origin, new Vector3(float.NaN, 0f, 0f), 0.016f));
        }

        [Fact]
        public void ProtectionStateRespectsGracePeriodOverlapAndExternalLock()
        {
            var state = new SpawnProtectionState();
            Assert.False(state.IsInGracePeriod(10f));
            Assert.True(state.CanEnableColliders(10f, externallyProtected: false, overlapping: false));

            state.Trigger(10f, SpawnProtection.LocalGraceSeconds);
            Assert.True(state.IsInGracePeriod(10f));
            Assert.True(state.IsInGracePeriod(14.9f));
            Assert.False(state.CanEnableColliders(14.9f, externallyProtected: false, overlapping: false));

            // Gatilho mais curto não encurta proteção já ativa.
            state.Trigger(11f, 1f);
            Assert.Equal(10f + SpawnProtection.LocalGraceSeconds, state.ProtectedUntilSeconds);

            // Gatilho com zero/negativo é ignorado.
            state.Trigger(12f, 0f);
            Assert.Equal(10f + SpawnProtection.LocalGraceSeconds, state.ProtectedUntilSeconds);

            // Depois da graça, continua bloqueado enquanto houver sobreposição ou proteção externa.
            Assert.False(state.IsInGracePeriod(15.1f));
            Assert.False(state.CanEnableColliders(15.1f, externallyProtected: true, overlapping: false));
            Assert.False(state.CanEnableColliders(15.1f, externallyProtected: false, overlapping: true));

            // Só libera quando graça acabou, sem proteção externa e sem sobreposição.
            Assert.True(state.CanEnableColliders(15.1f, externallyProtected: false, overlapping: false));

            state.Reset();
            Assert.False(state.IsInGracePeriod(0f));
        }
    }
}
