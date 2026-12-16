using System;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using PBSLoaderCommonMultiplayer.Protocol.Security;

namespace PBSLoaderCommonMultiplayer.Server.Update
{
    /// <summary>O que uma release do mp-servidor promete: produto, versão, protocolo e o zip pelo nome, hash e tamanho.</summary>
    internal sealed record ReleaseManifest(string Product, Version Version, ushort Protocol, string File, string Sha256, long Size)
    {
        public const string ProductName = "mp-servidor";
        public const long MaxZipBytes = 64L << 20;
        public const int MaxEnvelopeBytes = 64 << 10;

        static readonly Regex Sha256Pattern = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);

        public static string ZipName(Version version) => $"{ProductName}-{Format(version)}.zip";

        public static string EnvelopeName(Version version) => $"{ProductName}-{Format(version)}.release.json";

        public static string TagName(Version version) => $"{ProductName}-v{Format(version)}";

        public static string Format(Version version) => version.ToString(3);

        /// <summary>Versão no formato X.Y.Z (sem quarto número), ou null.</summary>
        public static Version? ParseVersion(string? text)
        {
            if (string.IsNullOrEmpty(text) || text.Split('.').Length != 3) return null;
            return Version.TryParse(text, out Version? v) && v.Major >= 0 && v.Minor >= 0 && v.Build >= 0 ? v : null;
        }

        /// <summary>Normaliza a versão do assembly (que tem quatro números) para X.Y.Z.</summary>
        public static Version Normalize(Version version) => new(version.Major, version.Minor, Math.Max(0, version.Build));

        public byte[] ToJson() => JsonSerializer.SerializeToUtf8Bytes(new Wire
        {
            Product = Product,
            Version = Format(Version),
            Protocol = Protocol,
            File = File,
            Sha256 = Sha256,
            Size = Size,
        });

        /// <summary>Lê e confere cada campo; devolve null com o motivo se algo não bater.</summary>
        public static ReleaseManifest? Parse(ReadOnlySpan<byte> json, out string reason)
        {
            Wire? wire;
            try
            {
                wire = JsonSerializer.Deserialize<Wire>(json);
            }
            catch (JsonException e)
            {
                reason = "manifesto não é JSON válido: " + e.Message;
                return null;
            }
            if (wire == null)
            {
                reason = "manifesto vazio";
                return null;
            }
            if (wire.Product != ProductName)
            {
                reason = "manifesto de outro produto";
                return null;
            }
            if (ParseVersion(wire.Version) is not Version version)
            {
                reason = "versão inválida no manifesto";
                return null;
            }
            if (wire.Protocol is not (>= 1 and <= ushort.MaxValue))
            {
                reason = "versão de protocolo inválida no manifesto";
                return null;
            }
            if (wire.File != ZipName(version))
            {
                reason = "nome do zip não confere com a versão";
                return null;
            }
            if (wire.Sha256 == null || !Sha256Pattern.IsMatch(wire.Sha256))
            {
                reason = "SHA-256 inválido no manifesto";
                return null;
            }
            if (wire.Size is not (> 0 and <= MaxZipBytes))
            {
                reason = string.Create(CultureInfo.InvariantCulture, $"tamanho do zip fora de 1..{MaxZipBytes}");
                return null;
            }
            reason = "";
            return new ReleaseManifest(ProductName, version, (ushort)wire.Protocol, wire.File, wire.Sha256, wire.Size);
        }

        sealed class Wire
        {
            [System.Text.Json.Serialization.JsonPropertyName("product")] public string? Product { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("version")] public string? Version { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("protocol")] public int Protocol { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("file")] public string? File { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("sha256")] public string? Sha256 { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("size")] public long Size { get; set; }
        }
    }

    /// <summary>
    /// O arquivo <c>.release.json</c> publicado ao lado do zip: os bytes exatos do manifesto e a assinatura sobre eles, os
    /// dois em base64, para a conferência não depender de como o JSON é formatado.
    /// </summary>
    internal static class ReleaseEnvelope
    {
        public static byte[] Create(ReleaseManifest manifest, ServerIdentity key)
        {
            byte[] json = manifest.ToJson();
            return JsonSerializer.SerializeToUtf8Bytes(new Wire
            {
                Manifest = Convert.ToBase64String(json),
                Signature = Convert.ToBase64String(ReleaseSignature.Sign(key, json)),
            });
        }

        /// <summary>
        /// Devolve o manifesto só se a assinatura bater com <paramref name="trustedPublicKey"/>; senão null com o motivo.
        /// Envelope acima de <see cref="ReleaseManifest.MaxEnvelopeBytes"/> é recusado sem ser lido.
        /// </summary>
        public static ReleaseManifest? Open(ReadOnlySpan<byte> envelope, ReadOnlySpan<byte> trustedPublicKey, out string reason)
        {
            if (envelope.Length == 0 || envelope.Length > ReleaseManifest.MaxEnvelopeBytes)
            {
                reason = "envelope da release com tamanho inválido";
                return null;
            }
            Wire? wire;
            try
            {
                wire = JsonSerializer.Deserialize<Wire>(envelope);
            }
            catch (JsonException)
            {
                reason = "envelope da release não é JSON válido";
                return null;
            }
            byte[] json, signature;
            try
            {
                json = Convert.FromBase64String(wire?.Manifest ?? "");
                signature = Convert.FromBase64String(wire?.Signature ?? "");
            }
            catch (FormatException)
            {
                reason = "envelope da release com base64 inválido";
                return null;
            }
            if (json.Length == 0 || !ReleaseSignature.Verify(trustedPublicKey, json, signature))
            {
                reason = "assinatura da release não confere com a chave do projeto";
                return null;
            }
            return ReleaseManifest.Parse(json, out reason);
        }

        sealed class Wire
        {
            [System.Text.Json.Serialization.JsonPropertyName("manifest")] public string? Manifest { get; set; }
            [System.Text.Json.Serialization.JsonPropertyName("signature")] public string? Signature { get; set; }
        }
    }
}
