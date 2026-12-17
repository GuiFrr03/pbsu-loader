using System;
using System.Linq;
using HarmonyLib;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Sync;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Servidor dedicado: cada passo da carga de um tile (<c>GerenciaModMapa1.CarregaTile</c>) roda com o
    /// <c>UnityEngine.Random</c> semeado pela semente da sessão, o nome do tile e o passo. É ali que o jogo decide quais
    /// objetos <c>_rand_NN_</c> do tile ficam (os destruídos não voltam), então todos veem os mesmos.
    /// </summary>
    internal static class MapRandomSync
    {
        const string TestSeedFlag = "--pbsloadercommonmultiplayer-teste-sorteio=";

        static uint? _sessionSeed;
        static readonly uint? TestSeed = ReadTestSeed();

        internal static uint? ActiveSeed => _sessionSeed ?? TestSeed;

        internal static int StepsSeeded { get; private set; }

        internal static void Apply(uint seed)
        {
            _sessionSeed = seed;
            MelonLogger.Msg("[Multiplayer] sorteios do mapa com a semente do servidor");
        }

        internal static void Clear() => _sessionSeed = null;

        static uint? ReadTestSeed()
        {
            string? arg = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith(TestSeedFlag, StringComparison.OrdinalIgnoreCase));
            return arg != null && uint.TryParse(arg.Substring(TestSeedFlag.Length), out uint seed) ? seed : null;
        }

        [HarmonyPatch(typeof(Il2Cpp.GerenciaModMapa1._CarregaTile_d__34), nameof(Il2Cpp.GerenciaModMapa1._CarregaTile_d__34.MoveNext))]
        static class TileStepUsesSessionSeed
        {
            // Random.state foi removido da build do jogo: um sorteio guardado antes reabre a sequência depois do passo.
            static void Prefix(Il2Cpp.GerenciaModMapa1._CarregaTile_d__34 __instance, out int? __state)
            {
                __state = null;
                if (ActiveSeed is not { } seed) return;
                __state = UnityEngine.Random.Range(int.MinValue, int.MaxValue);
                UnityEngine.Random.InitState(MapRandomRules.StepSeed(seed, __instance.nomeTile, __instance.__1__state));
                StepsSeeded++;
            }

            static void Postfix(int? __state)
            {
                if (__state is { } restore) UnityEngine.Random.InitState(restore);
            }
        }
    }
}
