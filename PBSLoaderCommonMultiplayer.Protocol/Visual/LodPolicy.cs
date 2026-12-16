using System;
using System.Collections.Generic;
using System.Linq;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>O que um fantoche remoto deve exibir neste quadro.</summary>
    public enum DisplayLod
    {
        Hidden = -1,
        Placeholder = 3,
        Lod2 = 2,
        Lod1 = 1,
        Lod0 = 0,
    }

    /// <summary>Raios de exibição (com histerese), pré-busca e limites de LOD0 e LOD1 simultâneos.</summary>
    public sealed record LodSettings(
        float Lod0EnterMetres = 40f,
        float Lod0ExitMetres = 55f,
        float Lod1EnterMetres = 150f,
        float Lod1ExitMetres = 180f,
        float Lod2EnterMetres = 400f,
        float Lod2ExitMetres = 440f,
        float Lod0PrefetchMetres = 200f,
        float Lod1PrefetchMetres = 600f,
        int MaxLod0 = 3,
        int MaxLod1 = 8)
    {
        public static readonly LodSettings Default = new();
    }

    /// <summary>Estado atual de um jogador remoto usado pela <see cref="LodPolicy"/>.</summary>
    public readonly record struct LodPlayerInput(
        ushort PlayerId,
        float? DistanceMetres,
        DisplayLod CurrentDisplay,
        bool HasLod0,
        bool HasLod1,
        bool HasLod2);

    /// <summary>
    /// Decisão para um jogador remoto: o nível desejado pela distância, o nível efetivo a mostrar (usando o melhor nível já
    /// montado quando o desejado ainda não chegou) e quais níveis devem ser pré-buscados e mantidos em memória.
    /// </summary>
    public readonly record struct LodDecision(
        ushort PlayerId,
        DisplayLod DesiredDisplay,
        DisplayLod EffectiveDisplay,
        bool PrefetchLod0,
        bool PrefetchLod1,
        bool PrefetchLod2)
    {
        /// <summary>Se o nível <paramref name="lod"/> (0, 1 ou 2) está em pré-busca ou exibido para este jogador.</summary>
        public bool WantsLod(int lod) => lod switch
        {
            0 => PrefetchLod0 || EffectiveDisplay == DisplayLod.Lod0,
            1 => PrefetchLod1 || EffectiveDisplay == DisplayLod.Lod1,
            2 => PrefetchLod2 || EffectiveDisplay == DisplayLod.Lod2,
            _ => false,
        };
    }

    /// <summary>
    /// Decide, a partir das distâncias e do nível atual de cada jogador remoto, quem sobe para LOD0/LOD1/LOD2, quem fica
    /// oculto além do horizonte e quem entra na pré-busca, com histerese para evitar troca repetida na fronteira e teto
    /// global de LOD0 simultâneos.
    /// </summary>
    public static class LodPolicy
    {
        const float StickyBonusMetres = 5f;

        public static IReadOnlyList<LodDecision> Evaluate(IReadOnlyList<LodPlayerInput> players, LodSettings? settings = null)
        {
            LodSettings cfg = settings ?? LodSettings.Default;
            int maxLod0 = Math.Max(0, cfg.MaxLod0);
            var desired = new DisplayLod[players.Count];
            var distances = new float[players.Count];

            var lod0DisplayCandidates = new List<(int Index, float Score, ushort Id)>();
            var lod0PrefetchCandidates = new List<(int Index, float Score, ushort Id)>();

            for (int i = 0; i < players.Count; i++)
            {
                LodPlayerInput p = players[i];
                desired[i] = RawDesired(p.DistanceMetres, p.CurrentDisplay, cfg);
                if (!IsValidDistance(p.DistanceMetres, out float d)) continue;
                distances[i] = d;
                float score = StickyScore(d, p.CurrentDisplay, DisplayLod.Lod0);
                if (desired[i] == DisplayLod.Lod0) lod0DisplayCandidates.Add((i, score, p.PlayerId));
                if (d <= cfg.Lod0PrefetchMetres) lod0PrefetchCandidates.Add((i, score, p.PlayerId));
            }

            // Aplica o teto de LOD0 simultâneos: os mais próximos ficam com LOD0 e os excedentes caem para LOD1.
            var lod0DisplayAllowed = TopIndices(lod0DisplayCandidates, maxLod0);
            for (int i = 0; i < players.Count; i++)
            {
                if (desired[i] == DisplayLod.Lod0 && !lod0DisplayAllowed.Contains(i)) desired[i] = DisplayLod.Lod1;
            }
            CapLod1(players, desired, distances, Math.Max(0, cfg.MaxLod1));
            var lod0PrefetchAllowed = TopIndices(lod0PrefetchCandidates, maxLod0);

            var decisions = new LodDecision[players.Count];
            for (int i = 0; i < players.Count; i++)
            {
                LodPlayerInput p = players[i];
                DisplayLod want = desired[i];
                DisplayLod effective = Effective(want, p.HasLod0, p.HasLod1, p.HasLod2);
                bool prefetch0 = lod0PrefetchAllowed.Contains(i);
                bool prefetch1 = IsValidDistance(p.DistanceMetres, out float dist) && dist <= cfg.Lod1PrefetchMetres;
                decisions[i] = new LodDecision(p.PlayerId, want, effective, prefetch0, prefetch1, PrefetchLod2: true);
            }
            return decisions;
        }

        static void CapLod1(IReadOnlyList<LodPlayerInput> players, DisplayLod[] desired, float[] distances, int maxLod1)
        {
            var candidates = new List<(int Index, float Score, ushort Id)>();
            for (int i = 0; i < players.Count; i++)
            {
                if (desired[i] == DisplayLod.Lod1)
                    candidates.Add((i, StickyScore(distances[i], players[i].CurrentDisplay, DisplayLod.Lod1), players[i].PlayerId));
            }
            if (candidates.Count <= maxLod1) return;
            HashSet<int> allowed = TopIndices(candidates, maxLod1);
            foreach ((int index, _, _) in candidates)
            {
                if (!allowed.Contains(index)) desired[index] = DisplayLod.Lod2;
            }
        }

        static float StickyScore(float distance, DisplayLod current, DisplayLod level) =>
            current == level ? distance - StickyBonusMetres : distance;

        static bool IsValidDistance(float? distance, out float value)
        {
            if (distance is float d && float.IsFinite(d) && d >= 0f)
            {
                value = d;
                return true;
            }
            value = 0f;
            return false;
        }

        static DisplayLod RawDesired(float? distance, DisplayLod current, LodSettings cfg)
        {
            if (!IsValidDistance(distance, out float d)) return DisplayLod.Hidden;
            if (d <= (current == DisplayLod.Lod0 ? cfg.Lod0ExitMetres : cfg.Lod0EnterMetres)) return DisplayLod.Lod0;
            if (d <= (current == DisplayLod.Lod1 ? cfg.Lod1ExitMetres : cfg.Lod1EnterMetres)) return DisplayLod.Lod1;
            if (d <= (current == DisplayLod.Lod2 ? cfg.Lod2ExitMetres : cfg.Lod2EnterMetres)) return DisplayLod.Lod2;
            return DisplayLod.Hidden;
        }

        static DisplayLod Effective(DisplayLod desired, bool has0, bool has1, bool has2) => desired switch
        {
            DisplayLod.Hidden => DisplayLod.Hidden,
            DisplayLod.Lod0 => has0 ? DisplayLod.Lod0 : has1 ? DisplayLod.Lod1 : has2 ? DisplayLod.Lod2 : DisplayLod.Placeholder,
            DisplayLod.Lod1 => has1 ? DisplayLod.Lod1 : has0 ? DisplayLod.Lod0 : has2 ? DisplayLod.Lod2 : DisplayLod.Placeholder,
            DisplayLod.Lod2 => has2 ? DisplayLod.Lod2 : has1 ? DisplayLod.Lod1 : has0 ? DisplayLod.Lod0 : DisplayLod.Placeholder,
            _ => DisplayLod.Placeholder,
        };

        static HashSet<int> TopIndices(List<(int Index, float Score, ushort Id)> candidates, int limit)
        {
            if (limit <= 0 || candidates.Count == 0) return new HashSet<int>();
            return candidates.OrderBy(c => c.Score).ThenBy(c => c.Id).Take(limit).Select(c => c.Index).ToHashSet();
        }
    }
}
