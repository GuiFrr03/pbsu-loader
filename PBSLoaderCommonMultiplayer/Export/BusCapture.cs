using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using UnityEngine;
using UnityEngine.Rendering;

namespace PBSLoaderCommonMultiplayer.Export
{
    internal sealed class CaptureStats
    {
        public int Sections, Parts, LightParts, Meshes, Textures, LitTextures, Skinned;
        public int SkippedInactive, SkippedUnreadableMesh, SkippedOverlays, SkippedForeignPasses, SkippedLitTextures;
        public long TextureBytes;
    }

    /// <summary>
    /// Exporta o que o jogo montou para um ônibus (malhas, posições, materiais e texturas) como pacote bruto (LOD0). As
    /// texturas são lidas pela GPU e comprimidas em DXT com mips; malhas e texturas repetidas entram uma vez.
    /// </summary>
    internal sealed class BusCapture
    {
        sealed class MaterialDraft
        {
            public string Shader = "Standard";
            public float[] Color = { 1f, 1f, 1f, 1f };
            public readonly List<(string Property, IntPtr Texture, float[] ScaleOffset)> Slots = new();
            public int RenderQueue = 2000;
            public string[] Keywords = Array.Empty<string>();
            public readonly Dictionary<string, float> Floats = new(StringComparer.Ordinal);
            public readonly Dictionary<string, float[]> Vectors = new(StringComparer.Ordinal);
            public string? LitTexturePath;

            public MaterialDraft WithLitTexture(string path)
            {
                var copy = new MaterialDraft { Shader = Shader, Color = Color, RenderQueue = RenderQueue, Keywords = Keywords, LitTexturePath = path };
                copy.Slots.AddRange(Slots);
                foreach (KeyValuePair<string, float> p in Floats) copy.Floats[p.Key] = p.Value;
                foreach (KeyValuePair<string, float[]> p in Vectors) copy.Vectors[p.Key] = p.Value;
                return copy;
            }
        }

        sealed class TextureDraft
        {
            public TextureDraft(Texture2D texture) => Texture = texture;

            public Texture2D Texture { get; }
            public bool NeedsAlpha { get; set; }
        }

        readonly RawVisualExport _export;
        readonly Func<string, string?> _litTexturePath;
        readonly int _maxTextureSize;
        readonly bool _liveCapture;
        readonly CaptureStats _stats = new();
        readonly Dictionary<IntPtr, int> _meshIndex = new();
        readonly Dictionary<IntPtr, int> _materialIndex = new();
        readonly Dictionary<(int Material, string LitTexture), int> _litVariantIndex = new();
        readonly List<MaterialDraft> _materials = new();
        readonly Dictionary<IntPtr, TextureDraft> _textures = new();
        readonly List<IntPtr> _textureOrder = new();
        readonly List<VisualPart> _parts = new();
        int _fallbackMaterial = -1;

        sealed class PendingPart
        {
            public string Name = "";
            public int Section;
            public Renderer Renderer = null!;
            public SkinnedMeshRenderer? Skinned;
            public Mesh? SharedMesh;
            public Matrix4x4 Local;
            public string? Light;
            public WheelPart? Wheel;
        }

        BusCapture(RawVisualExport export, Func<string, string?> litTexturePath, int maxTextureSize, bool liveCapture)
        {
            _export = export;
            _litTexturePath = litTexturePath;
            _maxTextureSize = Math.Clamp(maxTextureSize, TextureMips.MinSize, TextureMips.MaxSize);
            _liveCapture = liveCapture;
        }

        /// <param name="litTexturePath">Caminho do PNG da textura acesa de uma marca de luz, ou null.</param>
        /// <param name="liveCapture">Verdadeiro na captura P2P em tempo real (alinha rodas esterçadas e filtra passageiros/helpers).</param>
        internal static (VisualPackage Package, CaptureStats Stats) Capture(
            GameObject root, RawVisualExport export, Func<string, string?> litTexturePath, int maxTextureSize = TextureMips.MaxSize, bool liveCapture = false)
        {
            var capture = new BusCapture(export, litTexturePath, maxTextureSize, liveCapture);
            return capture.Run(root);
        }

        (VisualPackage, CaptureStats) Run(GameObject root)
        {
            List<Transform> sections = PuppetRig.FindSections(root);
            Matrix4x4 toRoot = root.transform.worldToLocalMatrix;
            var sectionData = sections
                .Select((s, i) => new VisualSection(NameOr(s.name, "secao_" + i), ToArray(toRoot * s.localToWorldMatrix)))
                .ToList();
            _stats.Sections = sections.Count;

            Renderer[] renderers = root.GetComponentsInChildren<Renderer>(true);
            Dictionary<int, int> wiperRestFrames = ClassicBusParts.WiperRestFrames(
                renderers.Where(r => r.enabled && r.gameObject.activeInHierarchy)
                    .Select(r => ResolveEffectiveName(r.transform, sections[PuppetRig.SectionOf(r.transform, sections)])));

            var pending = new List<PendingPart>(renderers.Length);
            foreach (Renderer renderer in renderers) CollectPending(renderer, sections, wiperRestFrames, pending);

            if (_liveCapture) StraightenLiveWheels(pending);

            foreach (PendingPart item in pending) EmitPending(item);
            RequireWithinLimits(sections.Count);

            List<VisualMaterial> materials = FinishTextures();
            VisualPackage package = _export.Commit(sectionData, _parts, materials);
            _stats.Parts = _parts.Count;
            _stats.Meshes = _export.Meshes.Count;
            return (package, _stats);
        }

        // Antes da leitura das texturas pela GPU, que é a parte cara: um ônibus fora dos limites falha logo, com o motivo.
        void RequireWithinLimits(int sections)
        {
            int textures = _textureOrder.Count + _materials.Select(m => m.LitTexturePath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count();
            if (sections > VisualPackageJson.MaxSections) throw TooLarge("seções", sections, VisualPackageJson.MaxSections);
            if (_parts.Count > VisualPackageJson.MaxParts) throw TooLarge("peças", _parts.Count, VisualPackageJson.MaxParts);
            if (_materials.Count > VisualPackageJson.MaxMaterials) throw TooLarge("materiais", _materials.Count, VisualPackageJson.MaxMaterials);
            if (textures > VisualPackageJson.MaxTextures) throw TooLarge("texturas", textures, VisualPackageJson.MaxTextures);
        }

        static ContentRejectedException TooLarge(string what, int count, int limit) =>
            new($"o ônibus tem {count} {what}; o pacote aceita até {limit}");

        void CollectPending(Renderer renderer, List<Transform> sections, IReadOnlyDictionary<int, int> wiperRestFrames, List<PendingPart> pending)
        {
            SkinnedMeshRenderer? skinned = renderer.TryCast<SkinnedMeshRenderer>();
            if (skinned == null && renderer.TryCast<MeshRenderer>() == null) return;
            if (!renderer.enabled || !renderer.gameObject.activeInHierarchy)
            {
                _stats.SkippedInactive++;
                return;
            }
            int section = PuppetRig.SectionOf(renderer.transform, sections);
            Transform sectionRoot = sections[section];
            if (HasSkippedAncestor(renderer.transform, sectionRoot, wiperRestFrames))
            {
                _stats.SkippedOverlays++;
                return;
            }
            string effectiveName = ResolveEffectiveName(renderer.transform, sectionRoot);
            if (IsGameOverlay(effectiveName) || ClassicBusParts.ShouldHideOnPuppet(effectiveName, wiperRestFrames))
            {
                _stats.SkippedOverlays++;
                return;
            }

            Mesh? sharedMesh = null;
            if (skinned == null)
            {
                MeshFilter? filter = renderer.GetComponent<MeshFilter>();
                sharedMesh = filter != null ? filter.sharedMesh : null;
                if (sharedMesh == null) return;
                if (!sharedMesh.isReadable)
                {
                    _stats.SkippedUnreadableMesh++;
                    return;
                }
            }
            else if (skinned.sharedMesh == null)
            {
                return;
            }

            Transform t = renderer.transform;
            // BakeMesh já aplica a escala do skinned; a peça leva só posição e rotação.
            Matrix4x4 world = skinned != null ? Matrix4x4.TRS(t.position, t.rotation, Vector3.one) : t.localToWorldMatrix;
            Matrix4x4 local = sectionRoot.worldToLocalMatrix * world;

            pending.Add(new PendingPart
            {
                Name = effectiveName,
                Section = section,
                Renderer = renderer,
                Skinned = skinned,
                SharedMesh = sharedMesh,
                Local = local,
                Light = ClassicBusLights.MarkOf(effectiveName),
                Wheel = ClassicBusParts.WheelOf(effectiveName),
            });
        }

        void EmitPending(PendingPart item)
        {
            int[] materials = AddMaterials(item.Renderer, item.Light);
            if (materials.Length == 0) return;

            bool bakeIntoMesh = item.Skinned == null && HasShear(item.Local);
            int? mesh = item.Skinned != null
                ? AddSkinnedMesh(item.Skinned)
                : bakeIntoMesh
                    ? AddBakedMesh(item.SharedMesh!, item.Local)
                    : AddSharedMesh(item.SharedMesh!);
            if (mesh == null) return;

            float[] matrix = bakeIntoMesh ? ToArray(Matrix4x4.identity) : ToArray(item.Local);
            _parts.Add(new VisualPart(NameOr(item.Name, "peca_" + _parts.Count), item.Section, mesh.Value, materials, matrix, item.Light));
            if (item.Light != null) _stats.LightParts++;
        }

        // Na captura P2P em tempo real, o jogador pode já ter esterçado o volante ou parado em terreno inclinado.
        // Alinha o eixo geométrico de cada grupo de roda (pneu + aro + calota) para ±X da seção em torno do centro do cubo,
        // eliminando qualquer esterço ou cambagem gravados no pacote antes da rotação do PuppetWheels.
        static void StraightenLiveWheels(List<PendingPart> pending)
        {
            var groups = new Dictionary<(int Section, string Slot), List<PendingPart>>();
            foreach (PendingPart p in pending)
            {
                if (p.Wheel is not { IsSuspension: false } w || p.SharedMesh == null) continue;
                (int, string) key = (p.Section, w.Slot);
                if (!groups.TryGetValue(key, out List<PendingPart>? list))
                    groups[key] = list = new List<PendingPart>();
                list.Add(p);
            }

            foreach (List<PendingPart> group in groups.Values)
            {
                bool hasBounds = false;
                Vector3 min = Vector3.zero, max = Vector3.zero;
                PendingPart? largest = null;
                float bestDiameter = 0f;

                foreach (PendingPart p in group)
                {
                    Bounds b = p.SharedMesh!.bounds;
                    Vector3 sx = p.Local.MultiplyVector(new Vector3(b.size.x, 0f, 0f));
                    Vector3 sy = p.Local.MultiplyVector(new Vector3(0f, b.size.y, 0f));
                    Vector3 sz = p.Local.MultiplyVector(new Vector3(0f, 0f, b.size.z));
                    float diameter = Math.Max(sx.magnitude, Math.Max(sy.magnitude, sz.magnitude));
                    if (diameter > bestDiameter)
                    {
                        bestDiameter = diameter;
                        largest = p;
                    }

                    Vector3 bMin = b.min, bMax = b.max;
                    for (int cx = 0; cx < 2; cx++)
                    for (int cy = 0; cy < 2; cy++)
                    for (int cz = 0; cz < 2; cz++)
                    {
                        var corner = new Vector3(cx == 0 ? bMin.x : bMax.x, cy == 0 ? bMin.y : bMax.y, cz == 0 ? bMin.z : bMax.z);
                        Vector3 pt = p.Local.MultiplyPoint3x4(corner);
                        if (!hasBounds) { min = max = pt; hasBounds = true; }
                        else { min = Vector3.Min(min, pt); max = Vector3.Max(max, pt); }
                    }
                }
                if (!hasBounds || largest == null) continue;

                // O eixo de rotação de um pneu é sempre a menor dimensão do seu bounding box local (largura do pneu << diâmetro).
                Bounds lb = largest.SharedMesh!.bounds;
                Vector3 ax = largest.Local.MultiplyVector(new Vector3(lb.size.x, 0f, 0f));
                Vector3 ay = largest.Local.MultiplyVector(new Vector3(0f, lb.size.y, 0f));
                Vector3 az = largest.Local.MultiplyVector(new Vector3(0f, 0f, lb.size.z));
                float lx = ax.magnitude, ly = ay.magnitude, lz = az.magnitude;
                Vector3 axle = (lx <= ly && lx <= lz) ? ax : (ly <= lx && ly <= lz) ? ay : az;
                if (axle.sqrMagnitude < 1e-6f) continue;
                axle.Normalize();

                // Se já está praticamente alinhado com ±X (menos de 0,5°), não mexe.
                Vector3 target = axle.x >= 0f ? Vector3.right : Vector3.left;
                float angle = Vector3.Angle(axle, target);
                if (angle < 0.5f || angle > 55f) continue;

                Vector3 center = (min + max) * 0.5f;
                Quaternion fix = Quaternion.FromToRotation(axle, target);
                Matrix4x4 delta = Matrix4x4.Translate(center) * Matrix4x4.Rotate(fix) * Matrix4x4.Translate(-center);
                foreach (PendingPart p in group)
                    p.Local = delta * p.Local;
            }
        }

        // Herda marcação funcional do ancestral até a seção quando o mod coloca peças (ex.: calota, vidro da porta,
        // luz) como filhos de um pivô nomeado (_wheel_fl_, _rdoor_1x1_, _articulation1_, _tex_...).
        static string ResolveEffectiveName(Transform t, Transform sectionRoot)
        {
            string own = t.name ?? "";
            if (HasFunctionalTag(own)) return own;
            for (Transform? cur = t.parent; cur != null && cur != sectionRoot; cur = cur.parent)
            {
                string parentName = cur.name ?? "";
                if (HasFunctionalTag(parentName))
                {
                    string combined = string.IsNullOrEmpty(own) ? parentName : $"{parentName}__{own}";
                    return VisualPackageJson.IsValidName(combined) ? combined : parentName;
                }
            }
            return own;
        }

        static bool HasFunctionalTag(string name) =>
            ClassicBusParts.WheelOf(name) != null
            || ClassicBusParts.DoorOf(name) != null
            || ClassicBusParts.ArticulationOf(name) != null
            || ClassicBusLights.MarkOf(name) != null
            || ClassicBusParts.DisplayOf(name) != DisplaySlot.None
            || ClassicBusParts.SkinSlotOf(name) != null
            || ClassicBusParts.IsRainOverlay(name)
            || ClassicBusParts.TryParseWiperFrame(name, out _, out _);

        bool HasSkippedAncestor(Transform t, Transform sectionRoot, IReadOnlyDictionary<int, int> wiperRestFrames)
        {
            for (Transform? cur = t; cur != null && cur != sectionRoot; cur = cur.parent)
            {
                string n = cur.name ?? "";
                if (IsGameOverlay(n) || ClassicBusParts.ShouldHideOnPuppet(n, wiperRestFrames)) return true;
                if (_liveCapture && IsLiveTransientObject(n)) return true;
            }
            return false;
        }

        // Passageiros, cobrador, motorista e objetos auxiliares invisíveis/dinâmicos que não pertencem à carroceria.
        static bool IsLiveTransientObject(string name) =>
            name.Contains("passageiro", StringComparison.OrdinalIgnoreCase)
            || name.Contains("pedestre", StringComparison.OrdinalIgnoreCase)
            || name.Contains("cobrador", StringComparison.OrdinalIgnoreCase)
            || name.Contains("motorista", StringComparison.OrdinalIgnoreCase)
            || name.Contains("PedsMEP", StringComparison.OrdinalIgnoreCase)
            || name.Contains("AndarAPe", StringComparison.OrdinalIgnoreCase)
            || name.Contains("_meshcollider", StringComparison.OrdinalIgnoreCase)
            || name.Contains("_sit_", StringComparison.OrdinalIgnoreCase)
            || name.Contains("_stand_", StringComparison.OrdinalIgnoreCase)
            || name.Contains("_before_", StringComparison.OrdinalIgnoreCase)
            || name.Contains("_teleport_", StringComparison.OrdinalIgnoreCase)
            || name.Contains("_waitdoor_", StringComparison.OrdinalIgnoreCase);

        // Detecta cisalhamento (escala não uniforme num ancestral + rotação num filho), que TRS (ApplyMatrix) não representa.
        static bool HasShear(Matrix4x4 m)
        {
            var c0 = new Vector3(m[0], m[1], m[2]);
            var c1 = new Vector3(m[4], m[5], m[6]);
            var c2 = new Vector3(m[8], m[9], m[10]);
            float l0 = c0.magnitude, l1 = c1.magnitude, l2 = c2.magnitude;
            if (l0 < 1e-6f || l1 < 1e-6f || l2 < 1e-6f) return false;
            c0 /= l0; c1 /= l1; c2 /= l2;
            return MathF.Abs(Vector3.Dot(c0, c1)) > 0.01f
                || MathF.Abs(Vector3.Dot(c1, c2)) > 0.01f
                || MathF.Abs(Vector3.Dot(c0, c2)) > 0.01f;
        }

        // O marcador do GPS do minimapa vem junto com o ônibus, mas é do jogador local, não do veículo.
        static bool IsGameOverlay(string name) => name.Equals("setaGPS", StringComparison.OrdinalIgnoreCase);

        // Passadas extras postas por mods de gráfico (ex.: verniz do BetterGraphics) não são do ônibus, e quem recebe o pacote
        // pode não ter o shader.
        static bool IsForeignShader(Material m) =>
            m.shader != null && m.shader.name.StartsWith("BetterGraphics/", StringComparison.OrdinalIgnoreCase);

        int? AddSkinnedMesh(SkinnedMeshRenderer skinned)
        {
            if (skinned.sharedMesh == null) return null;
            // Sanfonas e afins: a malha deformada é congelada na pose de repouso e vira peça rígida da seção.
            var baked = new Mesh();
            try
            {
                skinned.BakeMesh(baked, true);
                _stats.Skinned++;
                return _export.AddMesh(ToMeshData(baked));
            }
            finally
            {
                UnityEngine.Object.Destroy(baked);
            }
        }

        int? AddSharedMesh(Mesh mesh)
        {
            if (!_meshIndex.TryGetValue(mesh.Pointer, out int index))
            {
                index = _export.AddMesh(ToMeshData(mesh));
                _meshIndex[mesh.Pointer] = index;
            }
            return index;
        }

        int AddBakedMesh(Mesh mesh, Matrix4x4 transform)
        {
            MeshData raw = ToMeshData(mesh);
            var positions = new float[raw.Positions.Length];
            int count = positions.Length / 3;
            for (int i = 0; i < count; i++)
            {
                Vector3 p = transform.MultiplyPoint3x4(new Vector3(raw.Positions[i * 3], raw.Positions[i * 3 + 1], raw.Positions[i * 3 + 2]));
                positions[i * 3] = p.x;
                positions[i * 3 + 1] = p.y;
                positions[i * 3 + 2] = p.z;
            }

            float[]? normals = null;
            if (raw.Normals != null)
            {
                Matrix4x4 normalMat = transform.inverse.transpose;
                normals = new float[raw.Normals.Length];
                for (int i = 0; i < count; i++)
                {
                    Vector3 n = normalMat.MultiplyVector(new Vector3(raw.Normals[i * 3], raw.Normals[i * 3 + 1], raw.Normals[i * 3 + 2]));
                    if (n.sqrMagnitude > 1e-8f) n.Normalize();
                    normals[i * 3] = n.x;
                    normals[i * 3 + 1] = n.y;
                    normals[i * 3 + 2] = n.z;
                }
            }

            bool flipWinding = transform.determinant < 0f;
            var subMeshes = new List<int[]>(raw.SubMeshes.Count);
            foreach (int[] tris in raw.SubMeshes)
            {
                if (!flipWinding)
                {
                    subMeshes.Add(tris);
                    continue;
                }
                var flipped = new int[tris.Length];
                for (int i = 0; i + 2 < tris.Length; i += 3)
                {
                    flipped[i] = tris[i];
                    flipped[i + 1] = tris[i + 2];
                    flipped[i + 2] = tris[i + 1];
                }
                subMeshes.Add(flipped);
            }

            return _export.AddMesh(new MeshData(positions, normals, raw.Uvs, subMeshes));
        }

        static MeshData ToMeshData(Mesh mesh)
        {
            Vector3[] vertices = mesh.vertices;
            Vector3[] normals = mesh.normals;
            Vector2[] uv = mesh.uv;
            var positions = new float[vertices.Length * 3];
            for (int i = 0; i < vertices.Length; i++) (positions[i * 3], positions[i * 3 + 1], positions[i * 3 + 2]) = (vertices[i].x, vertices[i].y, vertices[i].z);
            float[]? normalValues = null;
            if (normals.Length == vertices.Length)
            {
                normalValues = new float[normals.Length * 3];
                for (int i = 0; i < normals.Length; i++) (normalValues[i * 3], normalValues[i * 3 + 1], normalValues[i * 3 + 2]) = (normals[i].x, normals[i].y, normals[i].z);
            }
            float[]? uvValues = null;
            if (uv.Length == vertices.Length)
            {
                uvValues = new float[uv.Length * 2];
                for (int i = 0; i < uv.Length; i++) (uvValues[i * 2], uvValues[i * 2 + 1]) = (uv[i].x, uv[i].y);
            }
            int subMeshes = Math.Clamp(mesh.subMeshCount, 1, MeshBinary.MaxSubMeshes);
            var indices = new List<int[]>(subMeshes);
            for (int s = 0; s < subMeshes; s++)
                indices.Add(s < mesh.subMeshCount && mesh.GetTopology(s) == MeshTopology.Triangles ? (int[])mesh.GetTriangles(s) : Array.Empty<int>());
            return new MeshData(positions, normalValues, uvValues, indices);
        }

        int[] AddMaterials(Renderer renderer, string? light)
        {
            var result = new List<int>();
            foreach (Material? m in renderer.sharedMaterials)
            {
                if (result.Count >= MeshBinary.MaxSubMeshes) break;
                if (m != null && IsForeignShader(m))
                {
                    _stats.SkippedForeignPasses++;
                    continue;
                }
                int index = m == null ? FallbackMaterial() : AddMaterial(m);
                string? lit = light != null ? _litTexturePath(light) : null;
                result.Add(lit != null ? LitVariant(index, lit) : index);
            }
            return result.ToArray();
        }

        // A peça de luz troca a textura pela acesa da marca dela; o mesmo material numa peça comum ou noutra marca continua
        // sem ela (ou com a sua), então cada par (material, textura acesa) vira um material próprio.
        int LitVariant(int material, string litTexture)
        {
            if (_litVariantIndex.TryGetValue((material, litTexture), out int index)) return index;
            index = _materials.Count;
            _materials.Add(_materials[material].WithLitTexture(litTexture));
            _litVariantIndex[(material, litTexture)] = index;
            return index;
        }

        int FallbackMaterial()
        {
            if (_fallbackMaterial < 0)
            {
                _fallbackMaterial = _materials.Count;
                _materials.Add(new MaterialDraft { Color = new[] { 0.5f, 0.5f, 0.5f, 1f } });
            }
            return _fallbackMaterial;
        }

        int AddMaterial(Material m)
        {
            if (_materialIndex.TryGetValue(m.Pointer, out int index)) return index;
            index = _materials.Count;
            _materialIndex[m.Pointer] = index;
            var draft = new MaterialDraft
            {
                Shader = NameOr(m.shader != null ? m.shader.name : null, "Standard"),
                RenderQueue = Math.Clamp(m.renderQueue, 0, 5000),
                Keywords = m.shaderKeywords.Where(VisualPackageJson.IsValidName).Take(VisualPackageJson.MaxProperties).ToArray(),
            };
            if (m.HasProperty("_Color")) draft.Color = Finite(m.color);
            CopyScalarProperties(m, draft);
            bool alpha = NeedsAlpha(m);
            foreach (string property in m.GetTexturePropertyNames())
            {
                if (draft.Slots.Count >= VisualPackageJson.MaxProperties) break;
                Texture? any = m.GetTexture(property);
                Texture2D? texture = any != null ? any.TryCast<Texture2D>() : null;
                if (texture == null || !VisualPackageJson.IsValidName(property)) continue;
                if (!_textures.TryGetValue(texture.Pointer, out TextureDraft? textureDraft))
                {
                    _textures[texture.Pointer] = textureDraft = new TextureDraft(texture);
                    _textureOrder.Add(texture.Pointer);
                }
                textureDraft.NeedsAlpha |= alpha;
                Vector2 scale = m.GetTextureScale(property), offset = m.GetTextureOffset(property);
                draft.Slots.Add((property, texture.Pointer, FiniteOrZero(scale.x, scale.y, offset.x, offset.y)));
            }
            _materials.Add(draft);
            return index;
        }

        static void CopyScalarProperties(Material m, MaterialDraft draft)
        {
            Shader? shader = m.shader;
            if (shader == null) return;
            for (int i = 0; i < shader.GetPropertyCount(); i++)
            {
                string name = shader.GetPropertyName(i);
                if (!VisualPackageJson.IsValidName(name)) continue;
                switch (shader.GetPropertyType(i))
                {
                    case ShaderPropertyType.Float:
                    case ShaderPropertyType.Range:
                        float value = m.GetFloat(name);
                        if (draft.Floats.Count < VisualPackageJson.MaxProperties && float.IsFinite(value)) draft.Floats[name] = value;
                        break;
                    case ShaderPropertyType.Color:
                    case ShaderPropertyType.Vector:
                        Vector4 v = m.GetVector(name);
                        if (draft.Vectors.Count < VisualPackageJson.MaxProperties) draft.Vectors[name] = FiniteOrZero(v.x, v.y, v.z, v.w);
                        break;
                }
            }
        }

        // Transparência e recorte precisam de alfa (DXT5); o resto vai em DXT1, que ocupa metade.
        static bool NeedsAlpha(Material m)
        {
            string shader = m.shader != null ? m.shader.name : "";
            return m.renderQueue >= 2450
                || shader.Contains("Transparent", StringComparison.OrdinalIgnoreCase)
                || shader.Contains("Cutout", StringComparison.OrdinalIgnoreCase)
                || shader.Contains("Fade", StringComparison.OrdinalIgnoreCase);
        }

        // As texturas acesas entram depois das normais, porque só se sabe quais são ao fim das peças.
        List<VisualMaterial> FinishTextures()
        {
            var textureIndex = new Dictionary<IntPtr, int>();
            foreach (IntPtr pointer in _textureOrder)
            {
                TextureDraft draft = _textures[pointer];
                textureIndex[pointer] = WriteTexture(draft.Texture, draft.NeedsAlpha);
            }
            _stats.Textures = textureIndex.Count;

            var litIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in _materials.Select(m => m.LitTexturePath).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                int? index = WriteLitTexture(path);
                if (index != null) litIndex[path] = index.Value;
                else _stats.SkippedLitTextures++;
            }
            _stats.LitTextures = litIndex.Count;

            return _materials.Select(m => new VisualMaterial(
                m.Shader,
                m.Color,
                m.Slots.Select(s => new VisualTextureSlot(s.Property, textureIndex[s.Texture], s.ScaleOffset)).ToList(),
                m.RenderQueue,
                m.Keywords,
                m.Floats,
                m.Vectors,
                m.LitTexturePath != null && litIndex.TryGetValue(m.LitTexturePath, out int lit) ? lit : -1)).ToList();
        }

        int? WriteLitTexture(string path)
        {
            byte[] png;
            try
            {
                png = File.ReadAllBytes(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
            var image = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                return ImageConversion.LoadImage(image, png, false) ? WriteTexture(image, false) : null;
            }
            finally
            {
                UnityEngine.Object.Destroy(image);
            }
        }

        // Lê a textura pela GPU (Blit), porque a do jogo pode não estar legível na CPU.
        int WriteTexture(Texture2D source, bool alpha)
        {
            float scale = Mathf.Min(1f, (float)_maxTextureSize / Mathf.Max(source.width, source.height));
            int width = Math.Max(TextureMips.MinSize, (int)(source.width * scale) / 4 * 4);
            int height = Math.Max(TextureMips.MinSize, (int)(source.height * scale) / 4 * 4);

            RenderTexture rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
            RenderTexture previous = RenderTexture.active;
            Texture2D? readable = null;
            try
            {
                Graphics.Blit(source, rt);
                RenderTexture.active = rt;
                alpha |= HasTransparentPixels(width, height);
                readable = new Texture2D(width, height, alpha ? TextureFormat.RGBA32 : TextureFormat.RGB24, true);
                readable.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                readable.Apply(true);
                readable.Compress(true);
                TextureCodec codec = readable.format switch
                {
                    TextureFormat.DXT1 => TextureCodec.Dxt1,
                    TextureFormat.DXT5 => TextureCodec.Dxt5,
                    _ => throw new ContentRejectedException("texture did not compress to DXT: " + readable.format),
                };
                byte[] chain = readable.GetRawTextureData();
                _stats.TextureBytes += chain.LongLength;
                return _export.AddTexture(width, height, codec, readable.mipmapCount, chain);
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
                if (readable != null) UnityEngine.Object.Destroy(readable);
            }
        }

        // Lê da RenderTexture ativa. A pintura dos mods clássicos usa alfa como máscara mesmo em material opaco.
        static bool HasTransparentPixels(int width, int height)
        {
            var probe = new Texture2D(width, height, TextureFormat.RGBA32, false);
            try
            {
                probe.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                Color32[] pixels = probe.GetPixels32();
                for (int i = 0; i < pixels.Length; i += 7)
                {
                    if (pixels[i].a < 250) return true;
                }
                return false;
            }
            finally
            {
                UnityEngine.Object.Destroy(probe);
            }
        }

        static string NameOr(string? value, string fallback) => VisualPackageJson.IsValidName(value) ? value! : fallback;

        static float[] Finite(Color c) => FiniteOrZero(c.r, c.g, c.b, c.a);

        static float[] FiniteOrZero(params float[] values) => values.Select(v => float.IsFinite(v) ? v : 0f).ToArray();

        static float[] ToArray(Matrix4x4 m)
        {
            var values = new float[16];
            for (int k = 0; k < 16; k++) values[k] = m[k];
            return values;
        }
    }
}
