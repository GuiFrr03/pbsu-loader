using System;
using System.IO;

namespace PBSLoaderCommonMultiplayer.Protocol.Sync
{
    /// <summary>
    /// Semente do <c>UnityEngine.Random</c> para cada passo da carga de um tile. Com os mesmos arquivos do mapa, o jogo faz
    /// os mesmos sorteios na mesma ordem dentro de um passo, então a mesma semente dá o mesmo resultado em todos os jogadores,
    /// em qualquer ordem em que os tiles carreguem.
    /// </summary>
    public static class MapRandomRules
    {
        /// <summary>Semente estável por mapa, para a mesma cidade sair igual a cada reinício do servidor.</summary>
        public static uint SeedFor(string mapName) => Fnv(2166136261, mapName);

        /// <summary>
        /// Só o nome da pasta do tile entra: a raiz do conteúdo muda de jogador para jogador (disco, pasta do servidor).
        /// </summary>
        public static int StepSeed(uint sessionSeed, string? tilePath, int step)
        {
            string tile = Path.GetFileName((tilePath ?? "").Replace('\\', '/').TrimEnd('/').Replace('/', Path.DirectorySeparatorChar));
            uint hash = Fnv(sessionSeed ^ 2166136261, tile);
            hash = (hash ^ (uint)step) * 16777619;
            return unchecked((int)hash);
        }

        static uint Fnv(uint hash, string text)
        {
            foreach (char c in text.ToUpperInvariant())
                hash = (hash ^ c) * 16777619;
            return hash;
        }
    }
}
