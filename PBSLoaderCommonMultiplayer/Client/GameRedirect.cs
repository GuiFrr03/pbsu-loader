using System;
using System.Collections.Generic;
using HarmonyLib;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Joining;
using PBSLoaderCommonUtils;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Aponta o jogo para o conteúdo do servidor durante a sessão (D9): grava as chaves de MepPrefs da escolha e troca
    /// <c>ProtonPaths.pastaModsBuses</c> e <c>pastaModsMapas</c>. Os valores do jogador ficam guardados no disco antes de
    /// qualquer mudança, para voltarem ao sair ou, se o jogo fechar no meio, na próxima vez que o mod iniciar.
    /// Só a thread principal usa.
    /// </summary>
    internal static class GameRedirect
    {
        const string SavedKey = "antesDaSessao";
        const string BusesKey = "pastaModsBuses";
        const string MapsKey = "pastaModsMapas";

        // A tela de linha do jogo grava o ponto de partida da linha escolhida (cenaEscolhaLinha.SalvaLinhaEVaiproMapa no
        // decomp V307); sem voltar, ele apontaria para o mapa do servidor com o mapa do jogador.
        static readonly string[] LineScreenKeys = { "entrypoint", "tileQueTemOEntryPoint" };

        static GameSelection? _active;

        internal static bool Active => _active != null;

        internal static GameSelection? Selection => _active;

        static Gaveta Saved => Salvos.Global(PBSLoaderCommonMultiplayerMod.ModName);

        internal static void Apply(GameSelection selection)
        {
            if (_active != null) Restore();
            var before = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (GamePref pref in selection.Prefs)
                before[pref.Key] = pref.Number != null ? "#" + Il2Cpp.MepPrefs.GetInt(pref.Key, pref.DefaultNumber) : "$" + Il2Cpp.MepPrefs.GetString(pref.Key, "");
            foreach (string key in LineScreenKeys) before[key] = "$" + Il2Cpp.MepPrefs.GetString(key, "");
            before[BusesKey] = Il2Cpp.ProtonPaths.pastaModsBuses ?? "";
            before[MapsKey] = Il2Cpp.ProtonPaths.pastaModsMapas ?? "";
            Saved.Gravar(SavedKey, before);
            Salvos.GravarAgora();

            foreach (GamePref pref in selection.Prefs)
            {
                if (pref.Number is int number) Il2Cpp.MepPrefs.SetInt(pref.Key, number);
                else Il2Cpp.MepPrefs.SetString(pref.Key, pref.Text ?? "");
            }
            _active = selection;
            Reapply();
            MelonLogger.Msg($"[Multiplayer] jogo apontado para o conteúdo do servidor ({selection.Vehicle.VehicleId})");
        }

        /// <summary>
        /// Atualiza apenas o ônibus, a pintura e a pasta de ônibus dentro de uma sessão já ativa, preservando o backup
        /// original do jogador e o ponto de entrada da linha atual (<c>entrypoint</c>/<c>tileQueTemOEntryPoint</c>).
        /// </summary>
        internal static void SwitchVehicle(GameSelection selection)
        {
            if (_active == null)
            {
                Apply(selection);
                return;
            }
            foreach (GamePref pref in selection.Prefs)
            {
                if (pref.Number is int number) Il2Cpp.MepPrefs.SetInt(pref.Key, number);
                else Il2Cpp.MepPrefs.SetString(pref.Key, pref.Text ?? "");
            }
            _active = selection;
            Reapply();
            MelonLogger.Msg($"[Multiplayer] veículo da sessão alterado para {selection.Vehicle.VehicleId} ({selection.Vehicle.Skin})");
        }

        /// <summary>
        /// Devolve chaves e pastas do jogador, da sessão atual ou de uma que terminou com o jogo fechando. Com as MepPrefs
        /// já finalizadas (jogo fechando), a cópia fica no disco para a próxima vez.
        /// </summary>
        internal static void Restore()
        {
            Dictionary<string, string>? before = Saved.Ler<Dictionary<string, string>?>(SavedKey, null);
            _active = null;
            if (before == null || !Il2Cpp.MepPrefs.hasInitialized) return;
            foreach ((string key, string value) in before)
            {
                if (key == BusesKey) Il2Cpp.ProtonPaths.pastaModsBuses = value;
                else if (key == MapsKey) Il2Cpp.ProtonPaths.pastaModsMapas = value;
                else if (value.StartsWith("#", StringComparison.Ordinal) && int.TryParse(value.AsSpan(1), out int number)) Il2Cpp.MepPrefs.SetInt(key, number);
                else if (value.StartsWith("$", StringComparison.Ordinal)) Il2Cpp.MepPrefs.SetString(key, value.Substring(1));
            }
            // MepPrefs.Save é vazio no jogo 307; SaveNow grava o INI e o reabre.
            Il2Cpp.MepPrefs.SaveNow();
            Saved.Apagar(SavedKey);
            Salvos.GravarAgora();
            MelonLogger.Msg("[Multiplayer] escolhas e pastas do jogador restauradas");
        }

        /// <summary>
        /// Ao iniciar, as pastas do jogo já são as do jogador (o jogo as recalcula); só as chaves de uma sessão
        /// interrompida precisam voltar.
        /// </summary>
        internal static void RecoverInterruptedSession()
        {
            Dictionary<string, string>? before = Saved.Ler<Dictionary<string, string>?>(SavedKey, null);
            if (before == null) return;
            before.Remove(BusesKey);
            before.Remove(MapsKey);
            Saved.Gravar(SavedKey, before);
            MelonLogger.Msg("[Multiplayer] a última sessão terminou sem restaurar; restaurando as escolhas do jogador");
            Restore();
        }

        /// <summary>Regrava as chaves de MepPrefs da sessão ativa imediatamente antes de carregar o mapa.</summary>
        internal static void EnsureSessionPrefs()
        {
            if (_active == null || !Il2Cpp.MepPrefs.hasInitialized) return;
            foreach (GamePref pref in _active.Prefs)
            {
                if (pref.Number is int number) Il2Cpp.MepPrefs.SetInt(pref.Key, number);
                else Il2Cpp.MepPrefs.SetString(pref.Key, pref.Text ?? "");
            }
        }

        /// <summary>Repõe as pastas da sessão se o jogo as recalculou.</summary>
        internal static void Reapply()
        {
            if (_active == null) return;
            if (Il2Cpp.ProtonPaths.pastaModsBuses != _active.BusesFolder) Il2Cpp.ProtonPaths.pastaModsBuses = _active.BusesFolder;
            if (Il2Cpp.ProtonPaths.pastaModsMapas != _active.MapsFolder) Il2Cpp.ProtonPaths.pastaModsMapas = _active.MapsFolder;
        }

        // ProtonPaths.Awake recalcula as pastas sem guarda (decomp V307); uma cena nova com ProtonPaths desfaria o
        // redirecionamento antes do primeiro quadro.
        [HarmonyPatch(typeof(Il2Cpp.ProtonPaths), nameof(Il2Cpp.ProtonPaths.AssociaPastaMods))]
        static class AfterModFoldersAreSet
        {
            static void Postfix() => Reapply();
        }
    }
}
