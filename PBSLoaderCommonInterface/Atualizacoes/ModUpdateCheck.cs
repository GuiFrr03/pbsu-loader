#nullable disable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace PBSLoaderCommonInterface.Atualizacoes
{
    internal sealed record CatalogMod(string Id, string Repo, string TagPrefix, string Asset);

    internal sealed record ModUpdate(string Id, Version Installed, Version Latest, string ReleaseUrl);

    internal sealed record LatestRelease(Version Version, string Url);

    /// <summary>
    /// Regras puras da verificação de atualizações: lê o catálogo do instalador e a lista de releases do GitHub
    /// e compara com as versões carregadas. Sem Unity nem MelonLoader, para rodar nos testes.
    /// </summary>
    internal static class ModUpdateCheck
    {
        internal const string CatalogUrl = "https://raw.githubusercontent.com/Sebola3461/pbsu-loader/main/catalogo.json";

        internal static string ReleasesUrl(string repo) => $"https://api.github.com/repos/{repo}/releases?per_page=100";

        // Mesmas regras do instalador (Versoes.Ler), com os componentes que faltam preenchidos com zero:
        // sem isso "0.12" ficaria menor que "0.12.0" e acusaria atualização falsa.
        internal static Version ParseVersion(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string s = text.Trim().TrimStart('v', 'V');
            int end = 0;
            while (end < s.Length && (char.IsDigit(s[end]) || s[end] == '.')) end++;
            s = s.Substring(0, end).Trim('.');
            if (s.Length == 0) return null;
            if (!s.Contains('.')) s += ".0";
            if (!Version.TryParse(s, out Version v)) return null;
            return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
        }

        /// <summary>Mods do catálogo com repositório, prefixo de tag e arquivo; entradas incompletas são ignoradas.</summary>
        /// <exception cref="JsonException">Catálogo que não é JSON.</exception>
        internal static IReadOnlyList<CatalogMod> ParseCatalog(string json)
        {
            var result = new List<CatalogMod>();
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("mods", out JsonElement mods)
                || mods.ValueKind != JsonValueKind.Array) return result;
            foreach (JsonElement m in mods.EnumerateArray())
            {
                string id = Text(m, "id"), repo = Text(m, "repo"), tag = Text(m, "tag"), asset = Text(m, "arquivo");
                if (id == null || repo == null || tag == null || asset == null || !IsRepoName(repo)) continue;
                result.Add(new CatalogMod(id, repo, tag, asset));
            }
            return result;
        }

        /// <summary>
        /// Release publicada mais nova do mod: sem rascunho nem pré-lançamento, com a tag do mod e o arquivo
        /// do catálogo anexado. Null se nenhuma servir.
        /// </summary>
        /// <exception cref="JsonException">Resposta que não é JSON.</exception>
        internal static LatestRelease NewestRelease(string releasesJson, CatalogMod mod)
        {
            using JsonDocument doc = JsonDocument.Parse(releasesJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
            LatestRelease best = null;
            foreach (JsonElement r in doc.RootElement.EnumerateArray())
            {
                if (Flag(r, "draft") || Flag(r, "prerelease")) continue;
                string tag = Text(r, "tag_name");
                if (tag == null || !tag.StartsWith(mod.TagPrefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (!HasAsset(r, mod.Asset)) continue;
                Version v = ParseVersion(tag.Substring(mod.TagPrefix.Length));
                if (v == null || (best != null && v <= best.Version)) continue;
                best = new LatestRelease(v, SafeReleaseUrl(Text(r, "html_url"), mod.Repo));
            }
            return best;
        }

        /// <summary>Atualizações dos mods instalados (nome do mod → versão carregada), na ordem do catálogo.</summary>
        internal static IReadOnlyList<ModUpdate> Compare(
            IEnumerable<CatalogMod> catalog,
            IReadOnlyDictionary<string, string> installed,
            Func<CatalogMod, LatestRelease> latestOf)
        {
            var result = new List<ModUpdate>();
            foreach (CatalogMod mod in catalog)
            {
                if (!installed.TryGetValue(mod.Id, out string text)) continue;
                Version current = ParseVersion(text);
                if (current == null) continue;
                LatestRelease latest = latestOf(mod);
                if (latest != null && latest.Version > current)
                    result.Add(new ModUpdate(mod.Id, current, latest.Version, latest.Url));
            }
            return result;
        }

        /// <summary>Identifica o conjunto de versões novas, para "não avisar destas versões" valer só até sair outra.</summary>
        internal static string Signature(IEnumerable<ModUpdate> updates) =>
            string.Join(";", updates.OrderBy(u => u.Id, StringComparer.Ordinal).Select(u => u.Id + "=" + Short(u.Latest)));

        internal static string Short(Version v) => v.Revision > 0 ? v.ToString(4) : v.ToString(3);

        internal static string Describe(IReadOnlyList<ModUpdate> updates) =>
            string.Join("\n", updates.Select(u => $"• {u.Id}: {Short(u.Installed)} → {Short(u.Latest)}"));

        // A página aberta no navegador vem da resposta da API: só aceita endereço de release do próprio repositório.
        static string SafeReleaseUrl(string url, string repo)
        {
            string fallback = $"https://github.com/{repo}/releases";
            if (url == null) return fallback;
            return url.StartsWith(fallback + "/", StringComparison.OrdinalIgnoreCase)
                && Uri.TryCreate(url, UriKind.Absolute, out Uri u) && u.Scheme == Uri.UriSchemeHttps
                ? url : fallback;
        }

        static bool IsRepoName(string repo)
        {
            string[] parts = repo.Split('/');
            return parts.Length == 2 && parts.All(p => p.Length > 0 && p != "." && p != ".." && p.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' || c == '.'));
        }

        static bool HasAsset(JsonElement release, string name)
        {
            if (!release.TryGetProperty("assets", out JsonElement assets) || assets.ValueKind != JsonValueKind.Array) return false;
            return assets.EnumerateArray().Any(a => string.Equals(Text(a, "name"), name, StringComparison.Ordinal));
        }

        static string Text(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;

        static bool Flag(JsonElement e, string name) =>
            e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;
    }
}
