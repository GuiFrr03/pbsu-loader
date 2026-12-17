using System;
using System.Collections.Generic;
using System.Linq;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>Visual carregado que nenhum fantoche usa agora.</summary>
    public readonly record struct IdleVisual(string Key, int Lod, long Bytes, long IdleMs);

    /// <summary>
    /// Quais visuais sem uso saem da memória. Num terminal cheio os ônibus entram e saem do raio do LOD0 o tempo todo; soltar
    /// cada um depois de 30 s fazia o mesmo pacote de 100 MB ser lido e montado de novo a cada minuto. Agora eles ficam
    /// guardados enquanto couberem na reserva, e o que passa do teto sai do mais esquecido para o mais recente.
    /// </summary>
    public static class IdleVisualBudget
    {
        public const long DefaultBudgetBytes = 512L << 20;
        public const long MinIdleMs = 30_000;
        public const long MaxIdleMs = 5 * 60_000;
        public const long MaxIdleLod2Ms = 10 * 60_000;

        /// <summary>Chaves a descarregar agora, em ordem: primeiro as vencidas, depois as que passam do teto.</summary>
        public static IReadOnlyList<string> PickToUnload(IEnumerable<IdleVisual> idle, long budgetBytes = DefaultBudgetBytes)
        {
            var unload = new List<string>();
            var kept = new List<IdleVisual>();
            foreach (IdleVisual visual in idle)
            {
                long limit = visual.Lod >= 2 ? MaxIdleLod2Ms : MaxIdleMs;
                if (visual.IdleMs >= limit) unload.Add(visual.Key);
                else kept.Add(visual);
            }

            long total = kept.Sum(v => Math.Max(0, v.Bytes));
            foreach (IdleVisual visual in kept.Where(v => v.IdleMs >= MinIdleMs).OrderByDescending(v => v.IdleMs))
            {
                if (total <= budgetBytes) break;
                unload.Add(visual.Key);
                total -= Math.Max(0, visual.Bytes);
            }
            return unload;
        }
    }
}
