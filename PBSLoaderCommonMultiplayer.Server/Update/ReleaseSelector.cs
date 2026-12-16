using System;
using System.Collections.Generic;
using System.Text.Json;

namespace PBSLoaderCommonMultiplayer.Server.Update
{
    /// <summary>Release candidata: versão tirada da tag e os endereços do zip e do envelope assinado.</summary>
    internal sealed record ReleaseCandidate(Version Version, Uri ZipUrl, Uri EnvelopeUrl);

    /// <summary>
    /// Escolhe, na lista de releases da API do GitHub, a mais nova do mp-servidor acima da versão atual. O repositório também
    /// publica o mod, então a release marcada como "Latest" não serve: vale só a tag <c>mp-servidor-vX.Y.Z</c>, sem rascunho
    /// nem pré-release, com o zip e o envelope dessa versão.
    /// </summary>
    internal static class ReleaseSelector
    {
        public const int MaxListBytes = 4 << 20;
        const string TagPrefix = ReleaseManifest.ProductName + "-v";

        /// <summary>Null se não há versão mais nova ou se a lista não pôde ser lida.</summary>
        public static ReleaseCandidate? Newest(ReadOnlySpan<byte> releasesJson, Version current)
        {
            if (releasesJson.Length == 0 || releasesJson.Length > MaxListBytes) return null;
            List<Wire>? releases;
            try
            {
                releases = JsonSerializer.Deserialize<List<Wire>>(releasesJson);
            }
            catch (JsonException)
            {
                return null;
            }
            ReleaseCandidate? best = null;
            foreach (Wire release in releases ?? new List<Wire>())
            {
                if (release == null || release.Draft || release.Prerelease) continue;
                if (release.Tag == null || !release.Tag.StartsWith(TagPrefix, StringComparison.Ordinal)) continue;
                if (ReleaseManifest.ParseVersion(release.Tag.Substring(TagPrefix.Length)) is not Version version) continue;
                if (version <= current || (best != null && version <= best.Version)) continue;
                Uri? zip = AssetUrl(release, ReleaseManifest.ZipName(version));
                Uri? envelope = AssetUrl(release, ReleaseManifest.EnvelopeName(version));
                if (zip != null && envelope != null) best = new ReleaseCandidate(version, zip, envelope);
            }
            return best;
        }

        static Uri? AssetUrl(Wire release, string name)
        {
            foreach (Asset asset in release.Assets ?? new List<Asset>())
            {
                if (asset?.Name != name) continue;
                return Uri.TryCreate(asset.Url, UriKind.Absolute, out Uri? url) && url.Scheme == Uri.UriSchemeHttps ? url : null;
            }
            return null;
        }

        sealed class Wire
        {
            [System.Text.Json.Serialization.JsonPropertyName("tag_name")] public string? Tag { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("draft")] public bool Draft { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("assets")] public List<Asset>? Assets { get; set; }
        }

        sealed class Asset
        {
            [System.Text.Json.Serialization.JsonPropertyName("name")] public string? Name { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("browser_download_url")] public string? Url { get; set; }
        }
    }
}
