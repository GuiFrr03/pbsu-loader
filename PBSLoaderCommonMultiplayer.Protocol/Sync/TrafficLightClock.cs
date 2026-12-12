using System;
using System.Collections.Generic;

namespace PBSLoaderCommonMultiplayer.Protocol.Sync
{
    /// <summary>
    /// Relógio determinístico dos semáforos do mapa no multiplayer: dada a hora UTC e um seed derivado da posição no mapa
    /// (invariante à origem flutuante), devolve exatamente a mesma fase e o mesmo tempo decorrido para todos os jogadores,
    /// sem sobrecarregar o servidor nem exigir pacotes extras.
    /// </summary>
    public static class TrafficLightClock
    {
        /// <summary>Seed determinístico a partir do nome e da posição quantizada em blocos de 2 m no espaço do mapa.</summary>
        public static uint SeedOf(string? name, float mapX, float mapZ)
        {
            int qx = (int)MathF.Round(mapX * 0.5f);
            int qz = (int)MathF.Round(mapZ * 0.5f);
            unchecked
            {
                uint hash = 2166136261u;
                hash = (hash ^ (uint)qx) * 16777619u;
                hash = (hash ^ (uint)qz) * 16777619u;
                if (!string.IsNullOrEmpty(name))
                {
                    foreach (char c in name)
                        hash = (hash ^ char.ToLowerInvariant(c)) * 16777619u;
                }
                return hash;
            }
        }

        /// <summary>
        /// Seed determinístico só pelo prefixo do semáforo de mod de mapa (<c>farol1</c>, <c>sem1</c>...), idêntico
        /// entre servidor e todos os clientes mesmo quando o objeto controlador fica na origem do tile.
        /// </summary>
        public static uint SeedOfPrefix(string? prefix) => SeedOf(prefix?.Trim(), 0f, 0f);

        /// <summary>
        /// Extrai o prefixo do semáforo de um nome de objeto controlado em mapa clássico (ex.:
        /// <c>_farol1_path1_green_additive_.000</c> → <c>farol1</c>), ou null se não seguir esse formato.
        /// </summary>
        public static string? ExtractModPrefix(string? objectName)
        {
            if (string.IsNullOrWhiteSpace(objectName)) return null;
            int idx = objectName.IndexOf("_path", StringComparison.OrdinalIgnoreCase);
            if (idx <= 0) return null;
            string raw = objectName.Substring(0, idx).Trim('_');
            return raw.Length > 0 ? raw.ToLowerInvariant() : null;
        }

        /// <summary>Fase atual e tempo decorrido nela para um semáforo com <paramref name="phaseCount"/> fases iguais de <paramref name="phaseSeconds"/>.</summary>
        public static (int Phase, float ElapsedSeconds) EvaluateUniform(double utcSeconds, uint seed, int phaseCount, float phaseSeconds)
        {
            if (phaseCount <= 0 || !float.IsFinite(phaseSeconds) || phaseSeconds <= 0f) return (0, 0f);
            double total = (double)phaseCount * phaseSeconds;
            double pos = PositionInCycle(utcSeconds, seed, total);
            int phase = Math.Clamp((int)(pos / phaseSeconds), 0, phaseCount - 1);
            float elapsed = (float)Math.Max(0.0, pos - phase * phaseSeconds);
            return (phase, elapsed);
        }

        /// <summary>Fase atual e tempo decorrido nela para um semáforo com durações variáveis por fase.</summary>
        public static (int Phase, float ElapsedSeconds) Evaluate(double utcSeconds, uint seed, IReadOnlyList<float> phaseDurations)
        {
            if (phaseDurations == null || phaseDurations.Count == 0) return (0, 0f);
            double total = 0.0;
            for (int i = 0; i < phaseDurations.Count; i++)
            {
                float d = phaseDurations[i];
                if (float.IsFinite(d) && d > 0f) total += d;
            }
            if (total <= 0.0) return (0, 0f);

            double pos = PositionInCycle(utcSeconds, seed, total);
            double acc = 0.0;
            for (int i = 0; i < phaseDurations.Count; i++)
            {
                float d = phaseDurations[i];
                if (!float.IsFinite(d) || d <= 0f) continue;
                if (pos < acc + d) return (i, (float)(pos - acc));
                acc += d;
            }
            return (phaseDurations.Count - 1, 0f);
        }

        static double PositionInCycle(double utcSeconds, uint seed, double totalSeconds)
        {
            // Deslocamento determinístico por cruzamento evita que todos os semáforos do mapa troquem no mesmo instante.
            double offset = (seed / (double)uint.MaxValue) * totalSeconds;
            double raw = (utcSeconds + offset) % totalSeconds;
            return raw < 0.0 ? raw + totalSeconds : raw;
        }
    }
}
