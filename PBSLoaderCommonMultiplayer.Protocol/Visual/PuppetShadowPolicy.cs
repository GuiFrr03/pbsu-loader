using System;
using System.Collections.Generic;
using System.Linq;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>Quem projeta sombra entre os ônibus remotos: só os mais próximos, e só com as peças grandes.</summary>
    public static class PuppetShadowPolicy
    {
        /// <summary>Maior medida (m) a partir da qual uma peça projeta sombra.</summary>
        public const float MinShadowExtentMetres = 0.8f;

        public static bool IsShadowCandidate(float largestExtentMetres) =>
            float.IsFinite(largestExtentMetres) && largestExtentMetres >= MinShadowExtentMetres;

        /// <summary>
        /// Índices dos <paramref name="limit"/> fantoches visíveis mais próximos (empate pelo id), que ficam com sombra.
        /// Distância nula, negativa ou inválida conta como oculto.
        /// </summary>
        public static HashSet<int> ShadowedIndices(IReadOnlyList<(ushort Id, float? Distance, bool Visible)> puppets, int limit)
        {
            if (limit <= 0) return new HashSet<int>();
            return puppets
                .Select((p, index) => (p, index))
                .Where(x => x.p.Visible && x.p.Distance is float d && float.IsFinite(d) && d >= 0f)
                .OrderBy(x => x.p.Distance!.Value)
                .ThenBy(x => x.p.Id)
                .Take(limit)
                .Select(x => x.index)
                .ToHashSet();
        }
    }
}
