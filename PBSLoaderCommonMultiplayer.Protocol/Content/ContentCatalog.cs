using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using PBSLoaderCommonMultiplayer.Protocol.Validation;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>Mapa da sessão. <see cref="MapFile"/> é o <c>.map.txt</c>, na raiz do item.</summary>
    public sealed record CatalogMap(string MapFile, string Name, string ManifestSha256, long TotalBytes);

    /// <summary>
    /// Ônibus que o servidor oferece. <see cref="Id"/> é o nome do <c>.ini</c>, o mesmo que vai no <c>VehicleChoice</c>;
    /// <see cref="Folder"/> é o <c>baseDir</c>; <see cref="Preview"/> é um caminho dentro do item. <see cref="Visual"/> são os
    /// itens do pacote de visualização, do LOD0 ao LOD2, ou null enquanto o ônibus não foi exportado.
    /// </summary>
    public sealed record CatalogVehicle(
        string Id,
        string DisplayName,
        string Folder,
        string ManifestSha256,
        long TotalBytes,
        string? Preview,
        string? AuthorUrl,
        IReadOnlyList<string> Skins,
        IReadOnlyList<CatalogItem>? Visual = null);

    /// <summary>Referência a um item: o hash do manifesto dele e o tamanho total dos arquivos.</summary>
    public sealed record CatalogItem(string ManifestSha256, long TotalBytes);

    /// <summary>O que o servidor oferece. <see cref="ContentBaseUrl"/> aponta para outra hospedagem dos manifestos e blocos.</summary>
    public sealed record ContentCatalog(
        string ServerName,
        string? ContentBaseUrl,
        DateTime PreparedUtc,
        CatalogMap Map,
        IReadOnlyList<CatalogVehicle> Vehicles);

    /// <summary>Catálogo em JSON, com as mesmas regras na escrita (servidor) e na leitura (cliente, que o recebe da rede).</summary>
    public static class CatalogJson
    {
        public const string FileName = "catalogo.json";
        public const int FormatVersion = 1;
        public const int MaxBytes = 1 << 20;
        public const int MaxVehicles = 256;
        public const int MaxSkinsPerVehicle = 512;
        public const int MaxDisplayBytes = 96;
        public const int MaxUrlChars = 300;

        static readonly JsonDocumentOptions ReadOptions = new() { MaxDepth = 8 };

        public static byte[] Write(ContentCatalog catalog)
        {
            Validate(catalog);
            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                json.WriteStartObject();
                json.WriteNumber("format", FormatVersion);
                json.WriteString("serverName", catalog.ServerName);
                if (catalog.ContentBaseUrl != null) json.WriteString("contentBaseUrl", catalog.ContentBaseUrl);
                json.WriteString("preparedUtc", catalog.PreparedUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
                json.WriteStartObject("map");
                json.WriteString("mapFile", catalog.Map.MapFile);
                json.WriteString("name", catalog.Map.Name);
                json.WriteString("manifestSha256", catalog.Map.ManifestSha256);
                json.WriteNumber("totalBytes", catalog.Map.TotalBytes);
                json.WriteEndObject();
                json.WriteStartArray("vehicles");
                foreach (CatalogVehicle vehicle in catalog.Vehicles) WriteVehicle(json, vehicle);
                json.WriteEndArray();
                json.WriteEndObject();
            }
            return buffer.ToArray();
        }

        /// <summary>Lê e valida; qualquer problema vira <see cref="ContentRejectedException"/>.</summary>
        public static ContentCatalog Read(ReadOnlyMemory<byte> data)
        {
            if (data.Length > MaxBytes) throw new ContentRejectedException("catalog too large");
            ContentCatalog catalog;
            try
            {
                using JsonDocument document = JsonDocument.Parse(data, ReadOptions);
                catalog = FromJson(document.RootElement);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or ArgumentException)
            {
                throw new ContentRejectedException("malformed catalog");
            }
            Validate(catalog);
            return catalog;
        }

        public static void Validate(ContentCatalog catalog)
        {
            if (!TextRules.IsDisplayText(catalog.ServerName, ProtocolLimits.MaxServerTextBytes)) throw Reject("invalid server name");
            if (catalog.ContentBaseUrl != null && !IsContentBaseUrl(catalog.ContentBaseUrl)) throw Reject("invalid content base url");
            CatalogMap map = catalog.Map ?? throw Reject("missing map");
            if (!TextRules.IsValidIdentifier(map.MapFile) || !map.MapFile.EndsWith(".map.txt", StringComparison.OrdinalIgnoreCase))
                throw Reject("invalid map file");
            if (!TextRules.IsDisplayText(map.Name, ProtocolLimits.MaxServerTextBytes)) throw Reject("invalid map name");
            CheckManifestReference(map.ManifestSha256, map.TotalBytes);
            if (catalog.Vehicles.Count > MaxVehicles) throw Reject("too many vehicles");
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CatalogVehicle vehicle in catalog.Vehicles)
            {
                ValidateVehicle(vehicle);
                if (!ids.Add(vehicle.Id)) throw Reject("duplicate vehicle id: " + vehicle.Id);
            }
        }

        static void ValidateVehicle(CatalogVehicle vehicle)
        {
            if (!TextRules.IsValidIdentifier(vehicle.Id) || !vehicle.Id.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
                throw Reject("invalid vehicle id");
            if (!TextRules.IsDisplayText(vehicle.DisplayName, MaxDisplayBytes)) throw Reject("invalid vehicle name: " + vehicle.Id);
            if (vehicle.Folder == null || ContentPaths.NormalizeFolderPath(vehicle.Folder) != vehicle.Folder) throw Reject("invalid vehicle folder: " + vehicle.Id);
            CheckManifestReference(vehicle.ManifestSha256, vehicle.TotalBytes);
            if (vehicle.Preview != null && ContentPaths.NormalizeFilePath(vehicle.Preview) != vehicle.Preview)
                throw Reject("invalid preview: " + vehicle.Id);
            if (vehicle.AuthorUrl != null && !IsWebUrl(vehicle.AuthorUrl)) throw Reject("invalid author url: " + vehicle.Id);
            if (vehicle.Skins.Count > MaxSkinsPerVehicle) throw Reject("too many skins: " + vehicle.Id);
            foreach (string skin in vehicle.Skins)
                if (!TextRules.IsValidIdentifier(skin)) throw Reject("invalid skin: " + vehicle.Id);
            if (vehicle.Visual == null) return;
            if (vehicle.Visual.Count != VisualLevels) throw Reject("invalid visual levels: " + vehicle.Id);
            foreach (CatalogItem level in vehicle.Visual) CheckManifestReference(level?.ManifestSha256 ?? "", level?.TotalBytes ?? -1);
        }

        /// <summary>LOD0, LOD1 e LOD2.</summary>
        public const int VisualLevels = 3;

        static void CheckManifestReference(string sha256, long totalBytes)
        {
            if (!ContentHash.IsWellFormed(sha256)) throw Reject("invalid manifest hash");
            if (totalBytes < 0 || totalBytes > ContentManifest.MaxTotalBytes) throw Reject("invalid item size");
        }

        /// <summary>
        /// Só http(s) absoluto: o cliente abre isso no navegador ou baixa dali, e <c>file:</c>, <c>javascript:</c> e afins
        /// ficam de fora.
        /// </summary>
        public static bool IsWebUrl(string value) =>
            value.Length <= MaxUrlChars
            && Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
            && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
            && TextRules.IsDisplayText(value, MaxUrlChars);

        /// <summary>
        /// <see cref="IsWebUrl"/> sem query, fragmento nem usuário: os caminhos de manifesto e bloco são anexados ao fim dela.
        /// </summary>
        public static bool IsContentBaseUrl(string value) =>
            IsWebUrl(value) && Uri.TryCreate(value, UriKind.Absolute, out Uri? uri)
            && uri.Query.Length == 0 && uri.Fragment.Length == 0 && uri.UserInfo.Length == 0;

        static void WriteVehicle(Utf8JsonWriter json, CatalogVehicle vehicle)
        {
            json.WriteStartObject();
            json.WriteString("id", vehicle.Id);
            json.WriteString("displayName", vehicle.DisplayName);
            json.WriteString("folder", vehicle.Folder);
            json.WriteString("manifestSha256", vehicle.ManifestSha256);
            json.WriteNumber("totalBytes", vehicle.TotalBytes);
            if (vehicle.Preview != null) json.WriteString("preview", vehicle.Preview);
            if (vehicle.AuthorUrl != null) json.WriteString("authorUrl", vehicle.AuthorUrl);
            json.WriteStartArray("skins");
            foreach (string skin in vehicle.Skins) json.WriteStringValue(skin);
            json.WriteEndArray();
            if (vehicle.Visual != null)
            {
                json.WriteStartArray("visual");
                foreach (CatalogItem level in vehicle.Visual)
                {
                    json.WriteStartObject();
                    json.WriteString("manifestSha256", level.ManifestSha256);
                    json.WriteNumber("totalBytes", level.TotalBytes);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
            }
            json.WriteEndObject();
        }

        static ContentCatalog FromJson(JsonElement root)
        {
            if (root.GetProperty("format").GetInt32() != FormatVersion) throw Reject("unsupported catalog format");
            JsonElement map = root.GetProperty("map");
            var vehicles = new List<CatalogVehicle>();
            foreach (JsonElement vehicle in root.GetProperty("vehicles").EnumerateArray())
            {
                if (vehicles.Count >= MaxVehicles) throw Reject("too many vehicles");
                vehicles.Add(VehicleFromJson(vehicle));
            }
            return new ContentCatalog(
                root.GetProperty("serverName").GetString()!,
                OptionalString(root, "contentBaseUrl"),
                DateTime.Parse(root.GetProperty("preparedUtc").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                new CatalogMap(map.GetProperty("mapFile").GetString()!, map.GetProperty("name").GetString()!,
                    map.GetProperty("manifestSha256").GetString()!, map.GetProperty("totalBytes").GetInt64()),
                vehicles);
        }

        static CatalogVehicle VehicleFromJson(JsonElement vehicle)
        {
            var skins = new List<string>();
            foreach (JsonElement skin in vehicle.GetProperty("skins").EnumerateArray())
            {
                if (skins.Count >= MaxSkinsPerVehicle) throw Reject("too many skins");
                skins.Add(skin.GetString()!);
            }
            return new CatalogVehicle(
                vehicle.GetProperty("id").GetString()!,
                vehicle.GetProperty("displayName").GetString()!,
                vehicle.GetProperty("folder").GetString()!,
                vehicle.GetProperty("manifestSha256").GetString()!,
                vehicle.GetProperty("totalBytes").GetInt64(),
                OptionalString(vehicle, "preview"),
                OptionalString(vehicle, "authorUrl"),
                skins,
                VisualFromJson(vehicle));
        }

        static List<CatalogItem>? VisualFromJson(JsonElement vehicle)
        {
            if (!vehicle.TryGetProperty("visual", out JsonElement visual)) return null;
            var levels = new List<CatalogItem>();
            foreach (JsonElement level in visual.EnumerateArray())
            {
                if (levels.Count >= VisualLevels) throw Reject("invalid visual levels");
                levels.Add(new CatalogItem(level.GetProperty("manifestSha256").GetString()!, level.GetProperty("totalBytes").GetInt64()));
            }
            return levels;
        }

        static string? OptionalString(JsonElement element, string name) =>
            element.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;

        static ContentRejectedException Reject(string reason) => new(reason);
    }
}
