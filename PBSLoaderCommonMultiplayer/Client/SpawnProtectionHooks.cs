using System;
using HarmonyLib;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Intercepta os métodos do jogo que teletransportam ou reposicionam o ônibus do jogador (câmera livre, troca de
    /// linha e mapa contínuo) em Prefix — antes do raycast e antes de mover o Transform — para desligar colisores dos
    /// outros jogadores e do tráfego AI antes de qualquer colisão ou pouso sobre o teto de outro ônibus.
    /// </summary>
    internal static class SpawnProtectionHooks
    {
        internal static event Action<string>? LocalRepositionRequested;

        static void Notify(string source)
        {
            try
            {
                LocalRepositionRequested?.Invoke(source);
            }
            catch
            {
                // Nunca impedir o reposicionamento nativo do jogo por erro interno de proteção.
            }
        }

        [HarmonyPatch(typeof(Il2Cpp.MouseOrbitCSHARP), nameof(Il2Cpp.MouseOrbitCSHARP.ReposicionaOBusNoMeioDaTela))]
        static class BeforeFreeCameraReposition
        {
            static void Prefix() => Notify("camera_livre");
        }

        [HarmonyPatch(typeof(Il2Cpp.MepGridManager), nameof(Il2Cpp.MepGridManager.PrepararColisoresPraReposicionarOBusao))]
        static class BeforeGridReposition
        {
            static void Prefix() => Notify("reposicionar");
        }

        [HarmonyPatch(typeof(Il2Cpp.MepMobileControls), "MoveOBusaoNoMapaContinuo")]
        static class BeforeContinuousMapMove
        {
            static void Prefix() => Notify("mapa_continuo");
        }
    }
}
