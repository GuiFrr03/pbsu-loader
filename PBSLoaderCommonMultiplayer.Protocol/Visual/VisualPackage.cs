using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Validation;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>
    /// Seção rígida (cabine, T1, T2). A rede move cada seção; <see cref="RestMatrix"/> é a pose de repouso. Toda matriz do
    /// pacote são 16 floats na ordem do <c>Matrix4x4[i]</c> do Unity, coluna a coluna, com a translação em 12, 13 e 14.
    /// </summary>
    public sealed record VisualSection(string Name, float[] RestMatrix);

    /// <summary>
    /// Peça: uma malha presa a uma seção, com um material por submalha. <see cref="Matrix"/> leva a peça ao espaço da seção.
    /// <see cref="Light"/> é a marca de luz tirada do nome (<c>brake</c>, <c>left_blinker</c>...), ou null.
    /// </summary>
    public sealed record VisualPart(string Name, int Section, int Mesh, int[] Materials, float[] Matrix, string? Light);

    /// <summary>Textura ligada a uma propriedade do shader; <see cref="ScaleOffset"/> são 4 floats.</summary>
    public sealed record VisualTextureSlot(string Property, int Texture, float[] ScaleOffset);

    /// <summary>
    /// Material como o Unity o descreve: shader pelo nome, cor, texturas, fila de render, keywords e propriedades.
    /// <see cref="LitTexture"/> é a textura "acesa" de uma peça de luz, ou -1.
    /// </summary>
    public sealed record VisualMaterial(string Shader, float[] Color, IReadOnlyList<VisualTextureSlot> Textures, int RenderQueue,
        IReadOnlyList<string> Keywords, IReadOnlyDictionary<string, float> Floats, IReadOnlyDictionary<string, float[]> Vectors, int LitTexture);

    public sealed record VisualTexture(int Width, int Height, TextureCodec Codec, int Mips);

    public sealed record VisualMeshInfo(int Vertices, int Triangles);

    /// <summary>
    /// O <c>pacote.json</c> de um nível de detalhe. As malhas e texturas ficam ao lado, com nome tirado do índice
    /// (<see cref="VisualPackageFiles"/>): nenhum caminho vem do arquivo.
    /// </summary>
    public sealed record VisualPackage(int Lod, IReadOnlyList<VisualSection> Sections, IReadOnlyList<VisualPart> Parts,
        IReadOnlyList<VisualMaterial> Materials, IReadOnlyList<VisualTexture> Textures, IReadOnlyList<VisualMeshInfo> Meshes);

    public static class VisualPackageFiles
    {
        public const string Description = "pacote.json";

        /// <summary>Pasta, dentro da pasta preparada do servidor, onde o jogo grava os pacotes brutos (LOD0).</summary>
        public const string RawRoot = "visual-bruto";

        /// <summary>
        /// <c>visual-bruto/&lt;sha do item completo&gt;/&lt;id sem .ini&gt;</c>: se o mod mudar, o hash muda e a exportação velha
        /// deixa de ser achada. Recusa id sem <c>.ini</c> ou cujo nome sem a extensão não seja um nome de pasta seguro, para
        /// duas variantes nunca caírem na mesma pasta, e caminho que passe por junção ou link abaixo da pasta preparada, porque
        /// a exportação apaga e regrava essa pasta.
        /// </summary>
        public static string RawFolder(string preparedFolder, string busManifestSha256, string vehicleId)
        {
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(preparedFolder));
            string folder = Path.Combine(root, RawRoot, busManifestSha256, VehicleStem(busManifestSha256, vehicleId));
            if (ContentPaths.PassesThroughLink(root, folder)) throw new ContentRejectedException("raw visual folder goes through a link");
            return folder;
        }

        static string VehicleStem(string busManifestSha256, string vehicleId)
        {
            const string IniExtension = ".ini";
            if (!ContentHash.IsWellFormed(busManifestSha256) || !TextRules.IsValidIdentifier(vehicleId)
                || !vehicleId.EndsWith(IniExtension, StringComparison.OrdinalIgnoreCase))
                throw new ContentRejectedException("bad raw visual folder");
            string stem = vehicleId.Substring(0, vehicleId.Length - IniExtension.Length);
            if (!TextRules.IsSafeFileName(stem)) throw new ContentRejectedException("bad raw visual folder");
            return stem;
        }

        public static string Mesh(int index) => "malha_" + index.ToString(CultureInfo.InvariantCulture) + MeshBinary.Extension;

        public static string Texture(int index) => "textura_" + index.ToString(CultureInfo.InvariantCulture) + TextureMips.Extension;

        /// <summary>Os arquivos que a descrição pede, e só eles: sobra de uma exportação anterior não entra no item.</summary>
        public static IReadOnlyList<string> All(VisualPackage package) =>
            new[] { Description }
                .Concat(Enumerable.Range(0, package.Meshes.Count).Select(Mesh))
                .Concat(Enumerable.Range(0, package.Textures.Count).Select(Texture))
                .ToList();
    }

    /// <summary>Descrição em JSON, com as mesmas regras na escrita (exportação e preparar) e na leitura (cliente).</summary>
    public static class VisualPackageJson
    {
        public const int FormatVersion = 1;
        public const int MaxLod = 2;
        public const int MaxBytes = 16 << 20;
        public const int MaxSections = 8;
        public const int MaxParts = 8192;
        public const int MaxMaterials = 2048;
        public const int MaxTextures = 1024;
        public const int MaxMeshes = 4096;
        public const int MaxNameBytes = 128;
        public const int MaxProperties = 64;

        public static byte[] Write(VisualPackage package)
        {
            Validate(package);
            using var stream = new MemoryStream();
            using (var json = new Utf8JsonWriter(stream))
            {
                json.WriteStartObject();
                json.WriteNumber("format", FormatVersion);
                json.WriteNumber("lod", package.Lod);
                WriteArray(json, "sections", package.Sections, (w, s) =>
                {
                    w.WriteString("name", s.Name);
                    WriteFloats(w, "rest", s.RestMatrix);
                });
                WriteArray(json, "meshes", package.Meshes, (w, m) =>
                {
                    w.WriteNumber("vertices", m.Vertices);
                    w.WriteNumber("triangles", m.Triangles);
                });
                WriteArray(json, "textures", package.Textures, (w, t) =>
                {
                    w.WriteNumber("width", t.Width);
                    w.WriteNumber("height", t.Height);
                    w.WriteString("codec", t.Codec == TextureCodec.Dxt1 ? "dxt1" : "dxt5");
                    w.WriteNumber("mips", t.Mips);
                });
                WriteArray(json, "materials", package.Materials, WriteMaterial);
                WriteArray(json, "parts", package.Parts, (w, p) =>
                {
                    w.WriteString("name", p.Name);
                    w.WriteNumber("section", p.Section);
                    w.WriteNumber("mesh", p.Mesh);
                    w.WriteStartArray("materials");
                    foreach (int material in p.Materials) w.WriteNumberValue(material);
                    w.WriteEndArray();
                    WriteFloats(w, "matrix", p.Matrix);
                    if (p.Light != null) w.WriteString("light", p.Light);
                });
                json.WriteEndObject();
            }
            return stream.ToArray();
        }

        /// <summary>Lê e valida; qualquer problema vira <see cref="ContentRejectedException"/>.</summary>
        public static VisualPackage Read(byte[] data)
        {
            if (data.Length > MaxBytes) throw Reject("package description too large");
            try
            {
                using JsonDocument document = JsonDocument.Parse(data, new JsonDocumentOptions { MaxDepth = 8 });
                JsonElement root = document.RootElement;
                if (root.GetProperty("format").GetInt32() != FormatVersion) throw Reject("unsupported package format");
                var package = new VisualPackage(
                    root.GetProperty("lod").GetInt32(),
                    ReadArray(root, "sections", MaxSections, s => new VisualSection(s.GetProperty("name").GetString()!, ReadFloats(s, "rest"))),
                    ReadArray(root, "parts", MaxParts, ReadPart),
                    ReadArray(root, "materials", MaxMaterials, ReadMaterial),
                    ReadArray(root, "textures", MaxTextures, t => new VisualTexture(t.GetProperty("width").GetInt32(), t.GetProperty("height").GetInt32(),
                        CodecFrom(t.GetProperty("codec").GetString()), t.GetProperty("mips").GetInt32())),
                    ReadArray(root, "meshes", MaxMeshes, m => new VisualMeshInfo(m.GetProperty("vertices").GetInt32(), m.GetProperty("triangles").GetInt32())));
                Validate(package);
                return package;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or KeyNotFoundException or ArgumentException)
            {
                throw Reject("malformed package description");
            }
        }

        /// <summary>Confere limites, índices e números; lança <see cref="ContentRejectedException"/>.</summary>
        public static void Validate(VisualPackage package)
        {
            if (package.Lod < 0 || package.Lod > MaxLod) throw Reject("bad lod");
            if (package.Sections.Count < 1 || package.Sections.Count > MaxSections) throw Reject("bad section count");
            if (package.Parts.Count > MaxParts || package.Materials.Count > MaxMaterials || package.Textures.Count > MaxTextures
                || package.Meshes.Count > MaxMeshes) throw Reject("package too large");
            foreach (VisualSection section in package.Sections)
            {
                RequireName(section.Name);
                RequireFloats(section.RestMatrix, 16);
            }
            foreach (VisualMeshInfo mesh in package.Meshes)
            {
                if (mesh.Vertices < 0 || mesh.Vertices > MeshBinary.MaxVertices || mesh.Triangles < 0 || mesh.Triangles > MeshBinary.MaxIndicesPerMesh / 3)
                    throw Reject("bad mesh info");
            }
            foreach (VisualTexture texture in package.Textures) TextureMips.Validate(texture.Width, texture.Height, texture.Codec, texture.Mips);
            foreach (VisualMaterial material in package.Materials) ValidateMaterial(material, package.Textures.Count);
            foreach (VisualPart part in package.Parts) ValidatePart(part, package);
        }

        static void ValidateMaterial(VisualMaterial material, int textures)
        {
            RequireName(material.Shader);
            RequireFloats(material.Color, 4);
            if (material.RenderQueue < 0 || material.RenderQueue > 5000) throw Reject("bad render queue");
            if (material.LitTexture < -1 || material.LitTexture >= textures) throw Reject("bad lit texture");
            if (material.Textures.Count > MaxProperties || material.Keywords.Count > MaxProperties || material.Floats.Count > MaxProperties
                || material.Vectors.Count > MaxProperties) throw Reject("too many material properties");
            foreach (VisualTextureSlot slot in material.Textures)
            {
                RequireName(slot.Property);
                if (slot.Texture < 0 || slot.Texture >= textures) throw Reject("texture index out of range");
                RequireFloats(slot.ScaleOffset, 4);
            }
            foreach (string keyword in material.Keywords) RequireName(keyword);
            foreach (KeyValuePair<string, float> property in material.Floats)
            {
                RequireName(property.Key);
                if (!float.IsFinite(property.Value)) throw Reject("non-finite number");
            }
            foreach (KeyValuePair<string, float[]> property in material.Vectors)
            {
                RequireName(property.Key);
                RequireFloats(property.Value, 4);
            }
        }

        static void ValidatePart(VisualPart part, VisualPackage package)
        {
            RequireName(part.Name);
            if (part.Section < 0 || part.Section >= package.Sections.Count) throw Reject("section index out of range");
            if (part.Mesh < 0 || part.Mesh >= package.Meshes.Count) throw Reject("mesh index out of range");
            if (part.Materials.Length < 1 || part.Materials.Length > MeshBinary.MaxSubMeshes) throw Reject("bad material count");
            if (part.Materials.Any(m => m < 0 || m >= package.Materials.Count)) throw Reject("material index out of range");
            RequireFloats(part.Matrix, 16);
            if (part.Light != null && !IsLightMark(part.Light)) throw Reject("bad light mark");
        }

        /// <summary>Marca de luz: minúsculas, dígitos e <c>_</c>, até 32 caracteres.</summary>
        public static bool IsLightMark(string value) =>
            value.Length is > 0 and <= 32 && value.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_');

        /// <summary>Nome de seção, peça, shader ou propriedade: não vazio, até <see cref="MaxNameBytes"/>, sem caractere invisível.</summary>
        public static bool IsValidName(string? value) => !string.IsNullOrEmpty(value) && TextRules.IsDisplayText(value, MaxNameBytes);

        static void RequireName(string? value)
        {
            if (!IsValidName(value)) throw Reject("bad name");
        }

        static void RequireFloats(float[]? values, int count)
        {
            if (values == null || values.Length != count || values.Any(v => !float.IsFinite(v))) throw Reject("bad number array");
        }

        static void WriteMaterial(Utf8JsonWriter w, VisualMaterial m)
        {
            w.WriteString("shader", m.Shader);
            WriteFloats(w, "color", m.Color);
            w.WriteNumber("queue", m.RenderQueue);
            if (m.LitTexture >= 0) w.WriteNumber("lit", m.LitTexture);
            w.WriteStartArray("keywords");
            foreach (string keyword in m.Keywords) w.WriteStringValue(keyword);
            w.WriteEndArray();
            w.WriteStartObject("floats");
            foreach (KeyValuePair<string, float> property in m.Floats.OrderBy(p => p.Key, StringComparer.Ordinal)) w.WriteNumber(property.Key, property.Value);
            w.WriteEndObject();
            w.WriteStartObject("vectors");
            foreach (KeyValuePair<string, float[]> property in m.Vectors.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                w.WriteStartArray(property.Key);
                foreach (float value in property.Value) w.WriteNumberValue(value);
                w.WriteEndArray();
            }
            w.WriteEndObject();
            WriteArray(w, "textures", m.Textures, (tw, slot) =>
            {
                tw.WriteString("property", slot.Property);
                tw.WriteNumber("texture", slot.Texture);
                WriteFloats(tw, "scaleOffset", slot.ScaleOffset);
            });
        }

        static VisualMaterial ReadMaterial(JsonElement m)
        {
            var floats = new Dictionary<string, float>(StringComparer.Ordinal);
            foreach (JsonProperty property in m.GetProperty("floats").EnumerateObject())
            {
                if (floats.Count >= MaxProperties) throw Reject("too many material properties");
                floats[property.Name] = property.Value.GetSingle();
            }
            var vectors = new Dictionary<string, float[]>(StringComparer.Ordinal);
            foreach (JsonProperty property in m.GetProperty("vectors").EnumerateObject())
            {
                if (vectors.Count >= MaxProperties) throw Reject("too many material properties");
                vectors[property.Name] = FloatsOf(property.Value, 4);
            }
            return new VisualMaterial(
                m.GetProperty("shader").GetString()!,
                ReadFloats(m, "color"),
                ReadArray(m, "textures", MaxProperties, t => new VisualTextureSlot(t.GetProperty("property").GetString()!, t.GetProperty("texture").GetInt32(),
                    ReadFloats(t, "scaleOffset"))),
                m.GetProperty("queue").GetInt32(),
                ReadArray(m, "keywords", MaxProperties, k => k.GetString()!),
                floats,
                vectors,
                m.TryGetProperty("lit", out JsonElement lit) ? lit.GetInt32() : -1);
        }

        static VisualPart ReadPart(JsonElement p) => new(
            p.GetProperty("name").GetString()!,
            p.GetProperty("section").GetInt32(),
            p.GetProperty("mesh").GetInt32(),
            ReadArray(p, "materials", MeshBinary.MaxSubMeshes, m => m.GetInt32()).ToArray(),
            ReadFloats(p, "matrix"),
            p.TryGetProperty("light", out JsonElement light) ? light.GetString() : null);

        static TextureCodec CodecFrom(string? name) => name switch
        {
            "dxt1" => TextureCodec.Dxt1,
            "dxt5" => TextureCodec.Dxt5,
            _ => throw Reject("unknown texture codec"),
        };

        static List<T> ReadArray<T>(JsonElement parent, string name, int max, Func<JsonElement, T> read)
        {
            var items = new List<T>();
            foreach (JsonElement element in parent.GetProperty(name).EnumerateArray())
            {
                if (items.Count >= max) throw Reject("too many " + name);
                items.Add(read(element));
            }
            return items;
        }

        static float[] ReadFloats(JsonElement parent, string name) => FloatsOf(parent.GetProperty(name), 16);

        static float[] FloatsOf(JsonElement array, int max)
        {
            var values = new List<float>();
            foreach (JsonElement value in array.EnumerateArray())
            {
                if (values.Count >= max) throw Reject("bad number array");
                values.Add(value.GetSingle());
            }
            return values.ToArray();
        }

        static void WriteArray<T>(Utf8JsonWriter json, string name, IEnumerable<T> items, Action<Utf8JsonWriter, T> write)
        {
            json.WriteStartArray(name);
            foreach (T item in items)
            {
                json.WriteStartObject();
                write(json, item);
                json.WriteEndObject();
            }
            json.WriteEndArray();
        }

        static void WriteFloats(Utf8JsonWriter json, string name, float[] values)
        {
            json.WriteStartArray(name);
            foreach (float value in values) json.WriteNumberValue(value);
            json.WriteEndArray();
        }

        static ContentRejectedException Reject(string reason) => new(reason);
    }
}
