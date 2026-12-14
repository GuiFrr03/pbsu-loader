using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;

namespace PBSLoaderCommonMultiplayer.Server.Visual
{
    /// <summary>
    /// Exporta o pacote visual bruto (LOD0) de um mod clássico de ônibus diretamente dos arquivos <c>.3ds</c> e texturas,
    /// sem precisar abrir o Proton Bus Simulator nem GPU. Peças de chuva e quadros extras de limpador já saem filtrados.
    /// </summary>
    internal static class HeadlessBusExporter
    {
        static readonly string[] TextureExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".tga" };
        static readonly Dictionary<string, float> DefaultStandardFloats = new(StringComparer.Ordinal)
        {
            ["_Glossiness"] = 0.25f,
            ["_Metallic"] = 0f,
        };
        static readonly Dictionary<string, float[]> EmptyVectors = new(StringComparer.Ordinal);
        static readonly string[] EmptyKeywords = Array.Empty<string>();
        static readonly float[] DefaultScaleOffset = { 1f, 1f, 0f, 0f };

        sealed class MaterialDraft
        {
            public string Shader = "Standard";
            public float[] Color = { 1f, 1f, 1f, 1f };
            public string? MainTexturePath;
            public bool ForceAlpha;
            public int RenderQueue = 2000;
            public string? LitTexturePath;

            public MaterialDraft WithLitTexture(string path) => new()
            {
                Shader = Shader,
                Color = Color,
                MainTexturePath = MainTexturePath,
                ForceAlpha = ForceAlpha,
                RenderQueue = RenderQueue,
                LitTexturePath = path,
            };
        }

        /// <summary>
        /// Tenta gerar o pacote bruto em <paramref name="rawFolder"/> a partir do <c>.ini</c> do ônibus. Devolve true
        /// quando gerou, ou false com o motivo em <paramref name="reason"/> (ex.: mod usa modelo protegido <c>.c1</c> ou
        /// não declara <c>.3ds</c>).
        /// </summary>
        public static bool TryExport(string busesRoot, string iniFile, ClassicModIni ini, string baseFolder, string rawFolder, out string reason)
        {
            reason = "";
            List<string> modelFiles = ResolveModelFiles(busesRoot, ini, baseFolder, out string? unsupportedModel);
            if (unsupportedModel != null)
            {
                reason = $"modelo protegido ou não suportado sem o jogo ({unsupportedModel})";
                return false;
            }
            if (modelFiles.Count == 0)
            {
                reason = "nenhum arquivo .3ds encontrado em models1";
                return false;
            }

            // Lê todos os .3ds declarados em [part1_3ds] (model1, model2, ...).
            var combinedMaterials = new Dictionary<string, ThreeDsMaterial>(StringComparer.OrdinalIgnoreCase);
            var allObjects = new List<(ThreeDsObject Obj, string ModelDir)>();
            foreach (string modelPath in modelFiles)
            {
                ThreeDsScene scene = ThreeDsReader.ReadFile(modelPath);
                string modelDir = Path.GetDirectoryName(modelPath) ?? Path.Combine(busesRoot, baseFolder);
                foreach (KeyValuePair<string, ThreeDsMaterial> pair in scene.Materials)
                    combinedMaterials[pair.Key] = pair.Value;
                foreach (ThreeDsObject obj in scene.Objects)
                    allObjects.Add((obj, modelDir));
            }

            if (allObjects.Count == 0)
            {
                reason = "nenhuma malha válida encontrada nos .3ds";
                return false;
            }

            int sectionCount = SectionCountFromTemplate(ini.Get("data", "template"));
            (float? joint1Z, float? joint2Z) = ResolveJointSplits(ini, allObjects, sectionCount);
            var sections = new List<VisualSection>(sectionCount);
            sections.Add(new VisualSection(SafeName(iniFile, "secao_0"), MeshMerger.Identity));
            for (int s = 1; s < sectionCount; s++)
                sections.Add(new VisualSection($"BUS TRAILER T{s}", MeshMerger.Identity));

            List<string> textureSearchDirs = BuildTextureSearchDirs(busesRoot, ini, baseFolder, modelFiles);
            Dictionary<string, string> textureIndexOnDisk = IndexTextures(textureSearchDirs);
            var litPathCache = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

            string? LitTexturePath(string mark)
            {
                if (!litPathCache.TryGetValue(mark, out string? path))
                    litPathCache[mark] = path = ClassicBusLights.LitTexturePath(busesRoot, ini, mark);
                return path;
            }

            // Filtra chuva e quadros extras de limpador já na origem.
            Dictionary<int, int> wiperRest = ClassicBusParts.WiperRestFrames(allObjects.Select(o => o.Obj.Name));

            var materialDrafts = new List<MaterialDraft>();
            var materialKeyIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var litVariantIndex = new Dictionary<(int Material, string LitPath), int>();
            var parts = new List<VisualPart>();

            using var export = new RawVisualExport(rawFolder);
            foreach ((ThreeDsObject obj, _) in allObjects)
            {
                if (parts.Count >= VisualPackageJson.MaxParts || export.Meshes.Count >= VisualPackageJson.MaxMeshes) break;
                if (ClassicBusParts.ShouldHideOnPuppet(obj.Name, wiperRest) || IsRuntimeHiddenHelper(obj.Name)) continue;
                if (obj.Mesh.VertexCount == 0 || obj.Mesh.TriangleCount == 0) continue;

                string partName = SafeName(obj.Name, "peca_" + parts.Count);
                int section = ClassicBusParts.InferPartSection(obj.Name, MeshCenterZ(obj.Mesh), sectionCount, joint1Z, joint2Z);
                string? light = ClassicBusLights.MarkOf(obj.Name);
                bool partTransparent = IsTransparentName(obj.Name);
                bool partEmissive = obj.Name.Contains("emissive", StringComparison.OrdinalIgnoreCase);

                var partMaterials = new int[obj.MaterialNames.Count];
                for (int i = 0; i < obj.MaterialNames.Count; i++)
                {
                    string matName = obj.MaterialNames[i];
                    combinedMaterials.TryGetValue(matName, out ThreeDsMaterial? srcMat);
                    int baseIdx = GetOrCreateMaterial(srcMat, partTransparent, partEmissive, textureIndexOnDisk, materialDrafts, materialKeyIndex);
                    string? lit = light != null ? LitTexturePath(light) : null;
                    partMaterials[i] = lit != null ? GetOrCreateLitVariant(baseIdx, lit, materialDrafts, litVariantIndex) : baseIdx;
                }

                int meshId = export.AddMesh(obj.Mesh);
                parts.Add(new VisualPart(partName, section, meshId, partMaterials, MeshMerger.Identity, light));
            }

            if (parts.Count == 0)
            {
                reason = "nenhuma peça aproveitável após filtragem";
                return false;
            }

            // Deduplica e comprime em DXT1/DXT5 cada textura usada (albedo + acesas).
            var textureFlags = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (MaterialDraft draft in materialDrafts)
            {
                if (draft.MainTexturePath != null)
                {
                    textureFlags.TryGetValue(draft.MainTexturePath, out bool prev);
                    textureFlags[draft.MainTexturePath] = prev || draft.ForceAlpha;
                }
                if (draft.LitTexturePath != null && !textureFlags.ContainsKey(draft.LitTexturePath))
                    textureFlags[draft.LitTexturePath] = false;
            }

            var textureIdByPath = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, bool> pair in textureFlags)
            {
                if (export.Textures.Count >= VisualPackageJson.MaxTextures) break;
                try
                {
                    EncodedTexture encoded = DxtEncoder.EncodeFile(pair.Key, forceAlpha: pair.Value);
                    textureIdByPath[pair.Key] = export.AddTexture(encoded.Width, encoded.Height, encoded.Codec, encoded.Mips, encoded.Chain);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ContentRejectedException or InvalidOperationException)
                {
                    // Textura ilegível ou ausente cai no material sem mapa em vez de abortar o ônibus inteiro.
                }
            }

            var finalMaterials = new List<VisualMaterial>(materialDrafts.Count);
            foreach (MaterialDraft draft in materialDrafts)
            {
                var slots = new List<VisualTextureSlot>();
                if (draft.MainTexturePath != null && textureIdByPath.TryGetValue(draft.MainTexturePath, out int texId))
                    slots.Add(new VisualTextureSlot("_MainTex", texId, DefaultScaleOffset));
                int litId = draft.LitTexturePath != null && textureIdByPath.TryGetValue(draft.LitTexturePath, out int litTex) ? litTex : -1;
                IReadOnlyDictionary<string, float> floats = draft.Shader == "Standard"
                    ? DefaultStandardFloats
                    : new Dictionary<string, float>(StringComparer.Ordinal);
                finalMaterials.Add(new VisualMaterial(draft.Shader, draft.Color, slots, draft.RenderQueue, EmptyKeywords, floats, EmptyVectors, litId));
            }

            export.Commit(sections, parts, finalMaterials);
            return true;
        }

        static int GetOrCreateMaterial(ThreeDsMaterial? src, bool partTransparent, bool partEmissive,
            Dictionary<string, string> textureIndex, List<MaterialDraft> drafts, Dictionary<string, int> cache)
        {
            bool transparent = partTransparent || (src != null && src.Opacity < 0.99f);
            string shader = transparent
                ? "Legacy Shaders/Transparent/Diffuse"
                : partEmissive
                    ? "Legacy Shaders/Self-Illumin/Diffuse"
                    : "Standard";
            int queue = transparent ? 3000 : 2000;
            string? texPath = ResolveTexturePath(src?.TextureFile, textureIndex);
            float[] color = src != null
                ? (float[])src.DiffuseColor.Clone()
                : new[] { 1f, 1f, 1f, transparent && texPath == null ? 0.45f : 1f };
            if (partTransparent && texPath == null && color[3] > 0.95f) color[3] = 0.45f;
            string key = string.Format(CultureInfo.InvariantCulture, "{0}|{1:0.00},{2:0.00},{3:0.00},{4:0.00}|{5}",
                shader, color[0], color[1], color[2], color[3], texPath ?? "");
            if (cache.TryGetValue(key, out int existing)) return existing;
            if (drafts.Count >= VisualPackageJson.MaxMaterials) return 0;

            int index = drafts.Count;
            drafts.Add(new MaterialDraft
            {
                Shader = shader,
                Color = color,
                MainTexturePath = texPath,
                ForceAlpha = transparent,
                RenderQueue = queue,
            });
            cache[key] = index;
            return index;
        }

        static int GetOrCreateLitVariant(int baseIndex, string litPath, List<MaterialDraft> drafts, Dictionary<(int, string), int> cache)
        {
            if (cache.TryGetValue((baseIndex, litPath), out int existing)) return existing;
            if (drafts.Count >= VisualPackageJson.MaxMaterials) return baseIndex;
            int index = drafts.Count;
            drafts.Add(drafts[baseIndex].WithLitTexture(litPath));
            cache[(baseIndex, litPath)] = index;
            return index;
        }

        static List<string> ResolveModelFiles(string busesRoot, ClassicModIni ini, string baseFolder, out string? unsupportedModel)
        {
            unsupportedModel = null;
            var result = new List<string>();
            string? models1 = ini.Get("config", "models1");
            if (models1 == null) return result;
            string? models1Rel = ContentPaths.NormalizeFilePath(baseFolder + "/" + models1);
            if (models1Rel == null) return result;
            string models1Path = ContentPaths.ResolveInside(busesRoot, models1Rel);
            if (!File.Exists(models1Path)) return result;

            ClassicModIni modelsIni = ClassicModIni.Load(models1Path);
            for (int n = 1; n <= 32; n++)
            {
                string? raw = modelsIni.Get("part1_3ds", "model" + n.ToString(CultureInfo.InvariantCulture));
                if (raw == null) continue;
                if (raw.EndsWith(".c1", StringComparison.OrdinalIgnoreCase) || raw.EndsWith(".c2", StringComparison.OrdinalIgnoreCase))
                {
                    unsupportedModel = raw;
                    return result;
                }
                if (!raw.EndsWith(".3ds", StringComparison.OrdinalIgnoreCase)) continue;
                string? rel = ContentPaths.NormalizeFilePath(baseFolder + "/" + raw);
                if (rel == null) continue;
                string full = ContentPaths.ResolveInside(busesRoot, rel);
                if (File.Exists(full)) result.Add(full);
            }
            return result;
        }

        static List<string> BuildTextureSearchDirs(string busesRoot, ClassicModIni ini, string baseFolder, List<string> modelFiles)
        {
            var dirs = new List<string>();
            void Add(string? rel)
            {
                if (rel == null) return;
                string full = Path.GetFullPath(Path.Combine(busesRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
                if (Directory.Exists(full) && !dirs.Contains(full, StringComparer.OrdinalIgnoreCase)) dirs.Add(full);
            }

            string? configured = ContentPaths.NormalizeFolderPath(ini.Get("folders", "textures"));
            if (configured != null) Add(baseFolder + "/" + configured);
            Add(baseFolder + "/textures");
            Add(baseFolder + "/Texturas");
            Add(baseFolder + "/models");
            foreach (string modelFile in modelFiles)
            {
                string? dir = Path.GetDirectoryName(modelFile);
                if (dir != null && Directory.Exists(dir) && !dirs.Contains(dir, StringComparer.OrdinalIgnoreCase)) dirs.Add(dir);
            }
            string? skinsConfigured = ContentPaths.NormalizeFolderPath(ini.Get("folders", "skins"));
            if (skinsConfigured != null) Add(baseFolder + "/" + skinsConfigured);
            Add(baseFolder + "/skins");
            return dirs;
        }

        // Indexa texturas por nome de arquivo e por nome sem extensão (o formato .3ds trunca nomes a 8.3 em alguns exportadores).
        static Dictionary<string, string> IndexTextures(List<string> dirs)
        {
            var index = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string dir in dirs)
            {
                foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    string ext = Path.GetExtension(file);
                    if (!TextureExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) continue;
                    string name = Path.GetFileName(file);
                    index.TryAdd(name, file);
                    string stem = Path.GetFileNameWithoutExtension(file);
                    index.TryAdd(stem, file);
                }
            }
            return index;
        }

        static string? ResolveTexturePath(string? rawName, Dictionary<string, string> index)
        {
            if (string.IsNullOrWhiteSpace(rawName)) return null;
            string clean = Path.GetFileName(rawName.Replace('\\', '/').Trim());
            if (clean.Length == 0) return null;
            if (index.TryGetValue(clean, out string? exact)) return exact;
            string stem = Path.GetFileNameWithoutExtension(clean);
            return stem.Length > 0 && index.TryGetValue(stem, out string? byStem) ? byStem : null;
        }

        static int SectionCountFromTemplate(string? template)
        {
            if (string.IsNullOrWhiteSpace(template)) return 1;
            if (template.Contains("biarticulat", StringComparison.OrdinalIgnoreCase)) return 3;
            if (template.Contains("articulat", StringComparison.OrdinalIgnoreCase)) return 2;
            return 1;
        }

        static (float? Joint1Z, float? Joint2Z) ResolveJointSplits(ClassicModIni ini, List<(ThreeDsObject Obj, string ModelDir)> allObjects, int sectionCount)
        {
            if (sectionCount <= 1) return (null, null);
            float? joint1Z = TryParseFloat(ini.Get("posJoint1", "posZ"));
            float? joint2Z = sectionCount >= 3 ? TryParseFloat(ini.Get("posJoint2", "posZ")) : null;

            // Se o .ini omitiu posJoint, estima o plano da junta a partir dos limites Z das carrocerias de cada seção.
            if (!joint1Z.HasValue || (sectionCount >= 3 && !joint2Z.HasValue))
            {
                float[] minZ = { float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity };
                float[] maxZ = { float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity };
                foreach ((ThreeDsObject obj, _) in allObjects)
                {
                    if (obj.Mesh.VertexCount == 0 || ClassicBusParts.IsWheelRelated(obj.Name) || ClassicBusParts.ArticulationOf(obj.Name) != null)
                        continue;
                    int s = sectionCount >= 3 && obj.Name.Contains("_t2_", StringComparison.OrdinalIgnoreCase) ? 2
                        : obj.Name.Contains("_t1_", StringComparison.OrdinalIgnoreCase) ? 1
                        : 0;
                    float[] pos = obj.Mesh.Positions;
                    for (int i = 2; i < pos.Length; i += 3)
                    {
                        float z = pos[i];
                        if (z < minZ[s]) minZ[s] = z;
                        if (z > maxZ[s]) maxZ[s] = z;
                    }
                }
                if (!joint1Z.HasValue && float.IsFinite(minZ[0]) && float.IsFinite(maxZ[1]))
                    joint1Z = (minZ[0] + maxZ[1]) * 0.5f;
                if (sectionCount >= 3 && !joint2Z.HasValue && float.IsFinite(minZ[1]) && float.IsFinite(maxZ[2]))
                    joint2Z = (minZ[1] + maxZ[2]) * 0.5f;
            }
            return (joint1Z, joint2Z);
        }

        static float? TryParseFloat(string? raw) =>
            raw != null && float.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out float value) && float.IsFinite(value)
                ? value
                : null;

        static float MeshCenterZ(MeshData mesh)
        {
            float[] pos = mesh.Positions;
            if (pos.Length < 3) return float.NaN;
            float min = float.PositiveInfinity, max = float.NegativeInfinity;
            for (int i = 2; i < pos.Length; i += 3)
            {
                float z = pos[i];
                if (z < min) min = z;
                if (z > max) max = z;
            }
            return float.IsFinite(min) ? (min + max) * 0.5f : float.NaN;
        }

        static readonly System.Text.RegularExpressions.Regex RouteNodePattern = new(
            @"_[rl]\d+[a-z]\d+",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Compiled);

        static readonly System.Text.RegularExpressions.Regex HiddenTogglePattern = new(
            @"_(?:anim\d+_on|click\d+_on|vent\d+_on|manualgear[1-6r]|autogear_[rnd]_on|blinkers_button_[lr])(?:_|\b)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant | System.Text.RegularExpressions.RegexOptions.Compiled);

        // Objetos auxiliares que o Proton Bus oculta ao carregar o .3ds: colisores, pontos de passageiros e estados "_on_" desligados.
        internal static bool IsRuntimeHiddenHelper(string name)
        {
            if (name.Contains("_meshcollider", StringComparison.OrdinalIgnoreCase)
                || name.Contains("_stand_", StringComparison.OrdinalIgnoreCase)
                || name.Contains("_sit_", StringComparison.OrdinalIgnoreCase)
                || name.Contains("_before_", StringComparison.OrdinalIgnoreCase)
                || name.Contains("_teleport_", StringComparison.OrdinalIgnoreCase)
                || name.Contains("_waitdoor_", StringComparison.OrdinalIgnoreCase)
                || name.Contains("_ramp_on_", StringComparison.OrdinalIgnoreCase)
                || name.Contains("_sunshade_on_", StringComparison.OrdinalIgnoreCase)
                || name.Contains("driver_window_on_", StringComparison.OrdinalIgnoreCase)
                || name.Contains("passenger_windows_front_on_", StringComparison.OrdinalIgnoreCase)
                || name.Contains("passenger_windows_back_on_", StringComparison.OrdinalIgnoreCase)
                || name.Contains("passenger_windows_on_", StringComparison.OrdinalIgnoreCase)
                || name.Contains("_key_off_", StringComparison.OrdinalIgnoreCase)
                || name.Contains("_key_stage2_", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return RouteNodePattern.IsMatch(name) || HiddenTogglePattern.IsMatch(name);
        }

        static bool IsTransparentName(string name) =>
            name.Contains("_transparent_", StringComparison.OrdinalIgnoreCase)
            || name.Contains("transparent_", StringComparison.OrdinalIgnoreCase)
            || name.Contains("_glass0", StringComparison.OrdinalIgnoreCase);

        static string SafeName(string? value, string fallback) =>
            VisualPackageJson.IsValidName(value) ? value! : fallback;
    }
}
