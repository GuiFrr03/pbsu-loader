using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MelonLoader;
using PBSLoaderCommonUtils;
using UnityEngine;

namespace PBSLoaderCommonInterface.Atualizacoes
{
    /// <summary>
    /// Ao abrir o jogo, consulta o catálogo do instalador e as releases do GitHub uma vez e, já no menu principal,
    /// avisa quais mods instalados têm versão nova.
    /// </summary>
    internal static class ModUpdateNotifier
    {
        const string ModName = "PBSLoaderCommonInterface";
        const string DismissedKey = "atualizacoesIgnoradas";
        const double MenuSettleSeconds = 3;
        const int MaxResponseBytes = 2 * 1024 * 1024;
        static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(15);

        static MelonPreferences_Entry<bool> _enabled;
        static IReadOnlyList<ModUpdate> _pending;
        static readonly Stopwatch MenuTimer = new();
        static bool _shown;

        internal static void CreatePreferences(MelonPreferences_Category cat)
        {
            _enabled = cat.CreateEntry("AvisarAtualizacoes", true, "Avisar atualizações dos mods",
                "Ao abrir o jogo, confere no GitHub se há versão nova dos mods do PBSLoader e avisa no menu principal.");
        }

        /// <summary>Dispara a consulta em segundo plano; chamar depois que todos os mods carregaram.</summary>
        internal static void Start(MelonLogger.Instance log)
        {
            if (_enabled == null || !_enabled.Value) return;
            var installed = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (MelonBase m in MelonBase.RegisteredMelons)
                if (m?.Info?.Name != null) installed[m.Info.Name] = m.Info.Version;
            string userAgent = ModName + "/" + (installed.TryGetValue(ModName, out string v) ? v : "0");
            Task.Run(() => CheckAsync(installed, userAgent, log));
        }

        static async Task CheckAsync(IReadOnlyDictionary<string, string> installed, string userAgent, MelonLogger.Instance log)
        {
            try
            {
                using var http = new HttpClient { Timeout = RequestTimeout };
                http.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
                http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");

                IReadOnlyList<CatalogMod> catalog = ModUpdateCheck.ParseCatalog(await GetText(http, ModUpdateCheck.CatalogUrl));
                var releasesByRepo = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string repo in catalog.Where(m => installed.ContainsKey(m.Id)).Select(m => m.Repo).Distinct(StringComparer.OrdinalIgnoreCase))
                    releasesByRepo[repo] = await GetText(http, ModUpdateCheck.ReleasesUrl(repo));

                IReadOnlyList<ModUpdate> updates = ModUpdateCheck.Compare(catalog, installed,
                    mod => releasesByRepo.TryGetValue(mod.Repo, out string json) ? ModUpdateCheck.NewestRelease(json, mod) : null);
                if (updates.Count == 0)
                {
                    log.Msg("Mods do PBSLoader em dia.");
                    return;
                }
                log.Msg("Atualizações disponíveis: " + string.Join(", ", updates.Select(u => $"{u.Id} {ModUpdateCheck.Short(u.Latest)}")));
                Telas.NaThreadPrincipal(() => _pending = updates);
            }
            catch (Exception e)
            {
                log.Msg("Não foi possível verificar atualizações dos mods: " + e.GetType().Name);
            }
        }

        static async Task<string> GetText(HttpClient http, string url)
        {
            using HttpResponseMessage response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > MaxResponseBytes) throw new HttpRequestException("resposta grande demais");
            await using var stream = await response.Content.ReadAsStreamAsync();
            var buffer = new byte[MaxResponseBytes + 1];
            int total = 0, read;
            while (total < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(total), CancellationToken.None)) > 0)
                total += read;
            if (total > MaxResponseBytes) throw new HttpRequestException("resposta grande demais");
            return Encoding.UTF8.GetString(buffer, 0, total);
        }

        /// <summary>Mostra o aviso no menu principal quando o resultado chegou e nenhuma outra janela está aberta.</summary>
        internal static void Tick()
        {
            if (_shown || _pending == null) return;
            if (Sdk.Fase != Fase.Menu)
            {
                MenuTimer.Reset();
                return;
            }
            if (!MenuTimer.IsRunning) MenuTimer.Start();
            if (MenuTimer.Elapsed.TotalSeconds < MenuSettleSeconds || Telas.AlgumaAberta) return;

            _shown = true;
            IReadOnlyList<ModUpdate> updates = _pending;
            string signature = ModUpdateCheck.Signature(updates);
            Gaveta saved = Salvos.Global(ModName);
            if (saved.Ler(DismissedKey, "") == signature) return;

            string url = updates.Select(u => u.ReleaseUrl).Distinct().Count() == 1 ? updates[0].ReleaseUrl : "https://github.com/Sebola3461/pbsu-loader/releases";
            Telas.Aviso(
                updates.Count == 1 ? "Atualização disponível" : "Atualizações disponíveis",
                ModUpdateCheck.Describe(updates) + "\n\nPara atualizar, feche o jogo e abra o PbsuLoader.",
                "Ver no GitHub",
                () => Application.OpenURL(url),
                "Agora não",
                "Não avisar destas versões",
                () =>
                {
                    saved.Gravar(DismissedKey, signature);
                    Salvos.GravarAgora();
                });
        }
    }
}
