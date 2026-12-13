using System;
using System.Numerics;

namespace PBSLoaderCommonMultiplayer.Protocol.Sync
{
    /// <summary>
    /// Regras puras de proteção anti-colisão em spawn, troca de ônibus, câmera livre e teleporte.
    /// Um veículo protegido fica sem colisão por um tempo mínimo de graça e permanece assim enquanto houver
    /// sobreposição com margem de segurança, evitando explosões de física em pontos de spawn e reposicionamentos.
    /// </summary>
    public static class SpawnProtection
    {
        /// <summary>Tempo mínimo sem colisão após spawn local, troca de ônibus ou reposicionamento por câmera livre.</summary>
        public const float LocalGraceSeconds = 5.0f;

        /// <summary>Tempo mínimo sem colisão quando um jogador remoto entra, troca de ônibus ou se teletransporta.</summary>
        public const float RemoteGraceSeconds = 4.0f;

        /// <summary>Tempo mínimo sem colisão ao nascer um veículo de tráfego AI próximo.</summary>
        public const float TrafficGraceSeconds = 2.0f;

        /// <summary>Folga horizontal (X/Z) adicionada à caixa de colisão ao testar se já está livre para religar.</summary>
        public const float ClearMarginHorizontalMetres = 1.5f;

        /// <summary>Folga vertical (Y) adicionada à caixa de colisão ao testar se já está livre para religar.</summary>
        public const float ClearMarginVerticalMetres = 0.5f;

        /// <summary>Salto mínimo em metros (coordenadas de mapa) para classificar um reposicionamento/teleporte.</summary>
        public const float MinTeleportDistanceMetres = 4.0f;

        /// <summary>
        /// Detecta salto repentino em coordenadas de mapa (imune a deslocamentos de FloatingOrigin).
        /// Considera a velocidade máxima legítima do protocolo multiplicada por <paramref name="deltaSeconds"/> para
        /// não disparar em ônibus trafegando em alta velocidade com queda momentânea de FPS.
        /// </summary>
        public static bool IsTeleportJump(Vector3 previousMapPos, Vector3 currentMapPos, float deltaSeconds)
        {
            float dx = currentMapPos.X - previousMapPos.X;
            float dy = currentMapPos.Y - previousMapPos.Y;
            float dz = currentMapPos.Z - previousMapPos.Z;
            float distSq = dx * dx + dy * dy + dz * dz;
            if (!float.IsFinite(distSq)) return false;

            float dt = Math.Clamp(deltaSeconds, 0f, 1.0f);
            float threshold = Math.Max(MinTeleportDistanceMetres, ProtocolLimits.MaxSpeed * dt + 2.5f);
            return distSq >= threshold * threshold;
        }
    }

    /// <summary>Estado de proteção temporária de um veículo local ou remoto.</summary>
    public sealed class SpawnProtectionState
    {
        float _protectedUntilSeconds = float.NegativeInfinity;

        /// <summary>Instante (em segundos monotônicos) até quando o tempo mínimo de graça vigora.</summary>
        public float ProtectedUntilSeconds => _protectedUntilSeconds;

        /// <summary>Ativa ou estende a proteção por pelo menos <paramref name="durationSeconds"/> a partir de <paramref name="nowSeconds"/>.</summary>
        public void Trigger(float nowSeconds, float durationSeconds)
        {
            if (durationSeconds <= 0f) return;
            float until = nowSeconds + durationSeconds;
            if (until > _protectedUntilSeconds) _protectedUntilSeconds = until;
        }

        /// <summary>Verdadeiro enquanto o tempo mínimo de graça ainda não terminou.</summary>
        public bool IsInGracePeriod(float nowSeconds) => nowSeconds < _protectedUntilSeconds;

        /// <summary>
        /// Verdadeiro se os colisores podem ser religados agora: o período de graça já acabou e não há sobreposição
        /// dentro da margem de segurança.
        /// </summary>
        public bool CanEnableColliders(float nowSeconds, bool externallyProtected, bool overlapping) =>
            !externallyProtected && nowSeconds >= _protectedUntilSeconds && !overlapping;

        /// <summary>Zera o estado (ex.: ao sair da sessão ou trocar de cena).</summary>
        public void Reset() => _protectedUntilSeconds = float.NegativeInfinity;
    }
}
