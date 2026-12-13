using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Protocol.Validation;

namespace PBSLoaderCommonMultiplayer.Protocol.Servers
{
    /// <summary>Dados assinados pelo <c>mp-servidor</c> ao anunciar presença em <c>POST /v1/announce</c>.</summary>
    public sealed record DirectoryAnnounce(
        long Timestamp,
        int Port,
        string HostOverride,
        string Name,
        string Map,
        int Players,
        int MaxPlayers,
        bool PasswordRequired,
        ushort ProtocolVersion,
        string CatalogDigest);

    /// <summary>Dados assinados pelo <c>mp-servidor</c> ao sair da lista em <c>DELETE /v1/announce</c>.</summary>
    public sealed record DirectoryRemove(long Timestamp, int Port);

    /// <summary>Entrada validada recebida de <c>GET /v1/servers</c> do diretório público.</summary>
    public sealed record DirectoryServer(
        ServerAddress Address,
        string Fingerprint,
        string ShortFingerprint,
        byte[] PublicKey,
        string Name,
        string Map,
        int Players,
        int MaxPlayers,
        bool PasswordRequired,
        ushort ProtocolVersion,
        string CatalogDigest);

    /// <summary>
    /// Contrato compartilhado entre o diretório público (<c>pbs-loader-diretorio</c>), o <c>mp-servidor</c> e o cliente.
    /// O payload canônico em UTF-8 é assinado com a chave ECDSA P-256 do servidor (IEEE P1363, 64 bytes) para impedir
    /// falsificação de anúncios sem precisar de contas ou segredos pré-cadastrados.
    /// </summary>
    public static class DirectoryProtocol
    {
        public const string DefaultDirectoryUrl = "https://diretorio.pbs-loader.tech";
        public const int DefaultHeartbeatSeconds = 45;
        public const int MaxResponseBytes = 512 * 1024;
        public const int MaxServers = 128;

        const string AnnounceDomain = "pbsu-directory-announce-v1";
        const string RemoveDomain = "pbsu-directory-remove-v1";

        /// <summary>Payload UTF-8 canônico de <c>POST /v1/announce</c>; precisa bater bit a bit com <c>buildAnnouncePayload</c>.</summary>
        public static byte[] BuildAnnouncePayload(DirectoryAnnounce announce)
        {
            if (announce == null) throw new ArgumentNullException(nameof(announce));
            string canonical = string.Join("\n",
                AnnounceDomain,
                announce.Timestamp.ToString(CultureInfo.InvariantCulture),
                announce.Port.ToString(CultureInfo.InvariantCulture),
                (announce.HostOverride ?? "").Trim().ToLowerInvariant(),
                (announce.Name ?? "").Trim(),
                (announce.Map ?? "").Trim(),
                announce.Players.ToString(CultureInfo.InvariantCulture),
                announce.MaxPlayers.ToString(CultureInfo.InvariantCulture),
                announce.PasswordRequired ? "1" : "0",
                announce.ProtocolVersion.ToString(CultureInfo.InvariantCulture),
                (announce.CatalogDigest ?? "").Trim().ToLowerInvariant());
            return Encoding.UTF8.GetBytes(canonical);
        }

        /// <summary>Payload UTF-8 canônico de <c>DELETE /v1/announce</c>; precisa bater bit a bit com <c>buildRemovePayload</c>.</summary>
        public static byte[] BuildRemovePayload(DirectoryRemove remove)
        {
            if (remove == null) throw new ArgumentNullException(nameof(remove));
            string canonical = string.Join("\n",
                RemoveDomain,
                remove.Timestamp.ToString(CultureInfo.InvariantCulture),
                remove.Port.ToString(CultureInfo.InvariantCulture));
            return Encoding.UTF8.GetBytes(canonical);
        }

        public static byte[] SignAnnounce(ServerIdentity identity, DirectoryAnnounce announce)
        {
            if (identity == null) throw new ArgumentNullException(nameof(identity));
            return identity.SignRaw(BuildAnnouncePayload(announce));
        }

        public static bool VerifyAnnounce(ReadOnlySpan<byte> publicKey, DirectoryAnnounce announce, ReadOnlySpan<byte> signature) =>
            ServerIdentity.VerifyRaw(publicKey, BuildAnnouncePayload(announce), signature);

        public static byte[] SignRemove(ServerIdentity identity, DirectoryRemove remove)
        {
            if (identity == null) throw new ArgumentNullException(nameof(identity));
            return identity.SignRaw(BuildRemovePayload(remove));
        }

        public static bool VerifyRemove(ReadOnlySpan<byte> publicKey, DirectoryRemove remove, ReadOnlySpan<byte> signature) =>
            ServerIdentity.VerifyRaw(publicKey, BuildRemovePayload(remove), signature);

        public static byte[] WriteSignedAnnounceJson(ServerIdentity identity, DirectoryAnnounce announce)
        {
            if (identity == null) throw new ArgumentNullException(nameof(identity));
            if (announce == null) throw new ArgumentNullException(nameof(announce));
            string hostOverride = (announce.HostOverride ?? "").Trim().ToLowerInvariant();
            string name = (announce.Name ?? "").Trim();
            string map = (announce.Map ?? "").Trim();
            string digest = (announce.CatalogDigest ?? "").Trim().ToLowerInvariant();
            DirectoryAnnounce normalized = announce with
            {
                HostOverride = hostOverride,
                Name = name,
                Map = map,
                CatalogDigest = digest,
            };
            byte[] signature = SignAnnounce(identity, normalized);

            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteString("publicKey", Convert.ToHexString(identity.PublicKey).ToLowerInvariant());
                json.WriteString("signature", Convert.ToHexString(signature).ToLowerInvariant());
                json.WriteNumber("timestamp", normalized.Timestamp);
                json.WriteNumber("port", normalized.Port);
                json.WriteString("hostOverride", normalized.HostOverride);
                json.WriteString("name", normalized.Name);
                json.WriteString("map", normalized.Map);
                json.WriteNumber("players", normalized.Players);
                json.WriteNumber("maxPlayers", normalized.MaxPlayers);
                json.WriteBoolean("passwordRequired", normalized.PasswordRequired);
                json.WriteNumber("protocolVersion", normalized.ProtocolVersion);
                json.WriteString("catalogDigest", normalized.CatalogDigest);
                json.WriteEndObject();
            }
            return buffer.ToArray();
        }

        public static byte[] WriteSignedRemoveJson(ServerIdentity identity, DirectoryRemove remove)
        {
            if (identity == null) throw new ArgumentNullException(nameof(identity));
            if (remove == null) throw new ArgumentNullException(nameof(remove));
            byte[] signature = SignRemove(identity, remove);

            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteString("publicKey", Convert.ToHexString(identity.PublicKey).ToLowerInvariant());
                json.WriteString("signature", Convert.ToHexString(signature).ToLowerInvariant());
                json.WriteNumber("timestamp", remove.Timestamp);
                json.WriteNumber("port", remove.Port);
                json.WriteEndObject();
            }
            return buffer.ToArray();
        }

        public static bool IsValidDirectoryUrl(string? url) =>
            !string.IsNullOrWhiteSpace(url) && CatalogJson.IsContentBaseUrl(url.Trim());
    }

    /// <summary>Cliente HTTP seguro para consultar <c>GET /v1/servers</c> de um diretório público.</summary>
    public static class DirectoryClient
    {
        static readonly JsonDocumentOptions ReadOptions = new() { MaxDepth = 8 };

        /// <summary>Consulta o diretório público e devolve apenas as entradas bem-formadas.</summary>
        public static async Task<IReadOnlyList<DirectoryServer>> FetchAsync(
            HttpClient http,
            string baseUrl,
            CancellationToken cancellationToken = default)
        {
            if (http == null) throw new ArgumentNullException(nameof(http));
            if (!DirectoryProtocol.IsValidDirectoryUrl(baseUrl))
                throw new InvalidDataException("URL do diretório inválida");

            string endpoint = baseUrl.Trim().TrimEnd('/') + "/v1/servers";
            using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
            request.Headers.Accept.ParseAdd("application/json");

            using HttpResponseMessage response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            long? contentLength = response.Content.Headers.ContentLength;
            if (contentLength.HasValue && contentLength.Value > DirectoryProtocol.MaxResponseBytes)
                throw new InvalidDataException("resposta do diretório grande demais");

            await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            byte[] chunk = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(chunk, 0, chunk.Length, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > DirectoryProtocol.MaxResponseBytes)
                    throw new InvalidDataException("resposta do diretório grande demais");
                buffer.Write(chunk, 0, read);
            }

            return ParseServerList(buffer.ToArray());
        }

        /// <summary>
        /// Lê o JSON retornado por <c>GET /v1/servers</c>. Entradas individuais malformadas são ignoradas para que um
        /// registro ruim não quebre a lista inteira; JSON corrompido ou grande demais lança <see cref="InvalidDataException"/>.
        /// </summary>
        public static IReadOnlyList<DirectoryServer> ParseServerList(ReadOnlyMemory<byte> data)
        {
            if (data.Length > DirectoryProtocol.MaxResponseBytes)
                throw new InvalidDataException("resposta do diretório grande demais");

            try
            {
                using JsonDocument doc = JsonDocument.Parse(data, ReadOptions);
                if (doc.RootElement.ValueKind != JsonValueKind.Object
                    || !doc.RootElement.TryGetProperty("servers", out JsonElement serversEl)
                    || serversEl.ValueKind != JsonValueKind.Array)
                {
                    throw new InvalidDataException("formato de diretório inválido");
                }

                var result = new List<DirectoryServer>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (JsonElement item in serversEl.EnumerateArray())
                {
                    if (result.Count >= DirectoryProtocol.MaxServers) break;
                    if (TryParseServer(item, out DirectoryServer? server) && server != null && seen.Add(server.Fingerprint))
                        result.Add(server);
                }
                return result;
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
            {
                throw new InvalidDataException("JSON do diretório inválido", e);
            }
        }

        static bool TryParseServer(JsonElement item, out DirectoryServer? server)
        {
            server = null;
            if (item.ValueKind != JsonValueKind.Object) return false;

            string? host = OptionalString(item, "host");
            if (string.IsNullOrWhiteSpace(host)) return false;
            if (!TryGetInt(item, "port", out int port) || port < 1024 || port > 65535) return false;

            string formatted = host.Contains(':') && !host.StartsWith("[", StringComparison.Ordinal)
                ? $"[{host}]:{port.ToString(CultureInfo.InvariantCulture)}"
                : $"{host}:{port.ToString(CultureInfo.InvariantCulture)}";
            if (!ServerAddress.TryParse(formatted, out ServerAddress? address, out _) || address == null) return false;

            string? pubKeyHex = OptionalString(item, "publicKey");
            if (!TryDecodeFixedHex(pubKeyHex, ServerIdentity.PublicKeyBytes, out byte[]? pubKey) || pubKey == null)
                return false;

            string fingerprint = ServerIdentity.FingerprintOf(pubKey);
            string? declaredFp = OptionalString(item, "fingerprint");
            if (!string.IsNullOrEmpty(declaredFp) && !string.Equals(declaredFp, fingerprint, StringComparison.OrdinalIgnoreCase))
                return false;

            string? name = OptionalString(item, "name")?.Trim();
            string? map = OptionalString(item, "map")?.Trim();
            if (string.IsNullOrEmpty(name) || !TextRules.IsDisplayText(name, ProtocolLimits.MaxServerTextBytes)) return false;
            if (string.IsNullOrEmpty(map) || !TextRules.IsDisplayText(map, ProtocolLimits.MaxServerTextBytes)) return false;

            if (!TryGetInt(item, "maxPlayers", out int maxPlayers) || maxPlayers < 1 || maxPlayers > 64) return false;
            if (!TryGetInt(item, "players", out int players) || players < 0 || players > maxPlayers) return false;
            if (!TryGetBool(item, "passwordRequired", out bool passwordRequired)) return false;
            if (!TryGetInt(item, "protocolVersion", out int protoInt) || protoInt < 1 || protoInt > ushort.MaxValue) return false;

            string catalogDigest = (OptionalString(item, "catalogDigest") ?? "").Trim().ToLowerInvariant();
            if (catalogDigest.Length > 0 && !ContentHash.IsWellFormed(catalogDigest)) return false;

            server = new DirectoryServer(
                address,
                fingerprint,
                ServerIdentity.ShortFingerprintOf(fingerprint),
                pubKey,
                name,
                map,
                players,
                maxPlayers,
                passwordRequired,
                (ushort)protoInt,
                catalogDigest);
            return true;
        }

        static string? OptionalString(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        static bool TryGetInt(JsonElement obj, string name, out int value)
        {
            value = 0;
            return obj.TryGetProperty(name, out JsonElement el)
                && el.ValueKind == JsonValueKind.Number
                && el.TryGetInt32(out value);
        }

        static bool TryGetBool(JsonElement obj, string name, out bool value)
        {
            value = false;
            if (!obj.TryGetProperty(name, out JsonElement el)) return false;
            if (el.ValueKind == JsonValueKind.True) { value = true; return true; }
            if (el.ValueKind == JsonValueKind.False) { value = false; return true; }
            return false;
        }

        static bool TryDecodeFixedHex(string? hex, int expectedBytes, out byte[]? bytes)
        {
            bytes = null;
            if (string.IsNullOrEmpty(hex) || hex.Length != expectedBytes * 2) return false;
            try
            {
                bytes = Convert.FromHexString(hex);
                return bytes.Length == expectedBytes;
            }
            catch (FormatException)
            {
                return false;
            }
        }
    }
}
