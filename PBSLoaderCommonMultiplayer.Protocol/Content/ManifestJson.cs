using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>
    /// Manifesto em JSON. A escrita é canônica (ordem fixa, sem espaços), então o SHA-256 dos bytes identifica o
    /// manifesto no catálogo.
    /// </summary>
    public static class ManifestJson
    {
        public const int MaxBytes = 32 << 20;

        static readonly JsonDocumentOptions ReadOptions = new() { MaxDepth = 8 };

        public static byte[] Write(ContentManifest manifest)
        {
            ManifestRules.Validate(manifest);
            using var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteNumber("format", ContentManifest.FormatVersion);
                json.WriteString("kind", KindName(manifest.Kind));
                json.WriteString("name", manifest.Name);
                json.WriteNumber("chunkSize", manifest.ChunkSize);
                json.WriteStartArray("files");
                foreach (ManifestFile file in manifest.Files) WriteFile(json, file);
                json.WriteEndArray();
                json.WriteEndObject();
            }
            return buffer.ToArray();
        }

        /// <summary>Lê e valida; qualquer problema vira <see cref="ContentRejectedException"/>.</summary>
        public static ContentManifest Read(ReadOnlyMemory<byte> data)
        {
            if (data.Length > MaxBytes) throw new ContentRejectedException("manifest too large");
            ContentManifest manifest;
            try
            {
                using JsonDocument document = JsonDocument.Parse(data, ReadOptions);
                manifest = FromJson(document.RootElement);
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or KeyNotFoundException)
            {
                throw new ContentRejectedException("malformed manifest");
            }
            ManifestRules.Validate(manifest);
            return manifest;
        }

        /// <summary>Hash que identifica o manifesto: SHA-256 da forma canônica.</summary>
        public static string HashOf(ContentManifest manifest) => ContentHash.Of(Write(manifest));

        static void WriteFile(Utf8JsonWriter json, ManifestFile file)
        {
            json.WriteStartObject();
            json.WriteString("path", file.Path);
            json.WriteNumber("size", file.Size);
            json.WriteString("sha256", file.Sha256);
            json.WriteStartArray("chunks");
            foreach (ManifestChunk chunk in file.Chunks)
            {
                json.WriteStartObject();
                json.WriteString("sha256", chunk.Sha256);
                json.WriteNumber("size", chunk.Size);
                json.WriteNumber("stored", chunk.StoredSize);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }

        static ContentManifest FromJson(JsonElement root)
        {
            if (root.GetProperty("format").GetInt32() != ContentManifest.FormatVersion)
                throw new ContentRejectedException("unsupported manifest format");
            var files = new List<ManifestFile>();
            foreach (JsonElement file in root.GetProperty("files").EnumerateArray())
            {
                if (files.Count >= ContentManifest.MaxFiles) throw new ContentRejectedException("too many files");
                files.Add(FileFromJson(file));
            }
            return new ContentManifest(KindFrom(root.GetProperty("kind").GetString()), root.GetProperty("name").GetString()!,
                root.GetProperty("chunkSize").GetInt32(), files);
        }

        static ManifestFile FileFromJson(JsonElement file)
        {
            var chunks = new List<ManifestChunk>();
            foreach (JsonElement chunk in file.GetProperty("chunks").EnumerateArray())
            {
                chunks.Add(new ManifestChunk(chunk.GetProperty("sha256").GetString()!, chunk.GetProperty("size").GetInt32(),
                    chunk.GetProperty("stored").GetInt32()));
            }
            return new ManifestFile(file.GetProperty("path").GetString()!, file.GetProperty("size").GetInt64(),
                file.GetProperty("sha256").GetString()!, chunks);
        }

        internal static string KindName(ContentKind kind) => kind switch
        {
            ContentKind.Bus => "bus",
            ContentKind.Map => "map",
            _ => "visual",
        };

        static ContentKind KindFrom(string? name) => name switch
        {
            "bus" => ContentKind.Bus,
            "map" => ContentKind.Map,
            "visual" => ContentKind.Visual,
            _ => throw new ContentRejectedException("unknown kind"),
        };
    }
}
