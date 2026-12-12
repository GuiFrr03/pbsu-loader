using System;
using System.Collections.Generic;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using UnityEngine;
using UnityEngine.Rendering;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Texturas, materiais e malhas de um pacote, criados um por passo da fila de quadros e divididos por todos os fantoches
    /// do mesmo ônibus. Tudo leva <see cref="HideFlags.DontUnloadUnusedAsset"/>: o jogo descarrega recursos sem dono ao
    /// trocar de ônibus.
    /// </summary>
    internal sealed class PuppetAssets
    {
        const string MainTexture = "_MainTex";

        // O shader vem do pacote, escrito por quem montou o servidor: só nomes conhecidos são procurados.
        static readonly HashSet<string> AllowedShaders = new(StringComparer.Ordinal)
        {
            "Standard",
            "Standard (Specular setup)",
            "Legacy Shaders/Diffuse",
            "Legacy Shaders/Bumped Diffuse",
            "Legacy Shaders/Specular",
            "Legacy Shaders/Bumped Specular",
            "Legacy Shaders/Transparent/Diffuse",
            "Legacy Shaders/Transparent/Cutout/Diffuse",
            "Legacy Shaders/Transparent/Specular",
            "Legacy Shaders/Self-Illumin/Diffuse",
            "Unlit/Texture",
            "Unlit/Color",
            "Unlit/Transparent",
            "Unlit/Transparent Cutout",
            "Piglet/MetallicRoughnessOpaque",
            "Piglet/MetallicRoughnessBlend",
            "Piglet/MetallicRoughnessMask",
            "Glass Reflective",
            "Mobile/Particles/Additive",
        };

        static readonly string[] FallbackShaders =
        {
            "Standard",
            "Legacy Shaders/Diffuse",
            "Sprites/Default",
            "UI/Default",
        };

        static readonly Dictionary<string, Shader> FoundShaders = new(StringComparer.Ordinal);
        static readonly HashSet<string> LoggedMissingShaders = new(StringComparer.Ordinal);

        LoadedVisualPackage? _loaded;
        readonly int _lod;
        readonly List<UnityEngine.Object> _owned = new();
        readonly Texture2D?[] _textures;
        int _next;
        bool _destroyed;

        internal PuppetAssets(LoadedVisualPackage loaded, int lod = 0)
        {
            _loaded = loaded;
            _lod = lod;
            Package = loaded.Package;
            _textures = new Texture2D?[Package.Textures.Count];
            Materials = new Material[Package.Materials.Count];
            Meshes = new Mesh[Package.Meshes.Count];
        }

        internal VisualPackage Package { get; }

        internal Material[] Materials { get; }

        internal Mesh[] Meshes { get; }

        /// <summary>Textura acesa do material, ou null.</summary>
        internal Texture2D? LitTexture(int material)
        {
            int index = Package.Materials[material].LitTexture;
            return index >= 0 ? _textures[index] : null;
        }

        /// <summary>Passo da fila: um recurso por chamada; chama <paramref name="ready"/> no fim ou <paramref name="failed"/> se der erro.</summary>
        internal Func<bool> BuildStep(Action ready, Action failed) => () =>
        {
            if (_destroyed) return false;
            try
            {
                if (BuildNext()) return true;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                MelonLogger.Warning($"[Multiplayer] montagem do LOD{_lod} falhou: {e.GetType().Name}: {e.Message}");
                Destroy();
                failed();
                return false;
            }
            _loaded = null;
            ready();
            return false;
        };

        bool BuildNext()
        {
            LoadedVisualPackage? loaded = _loaded;
            if (loaded == null) return false;
            int at = _next++;
            if (at < _textures.Length)
            {
                _textures[at] = BuildTexture(Package.Textures[at], loaded.Textures[at]);
                return true;
            }
            at -= _textures.Length;
            if (at < Materials.Length)
            {
                Materials[at] = BuildMaterial(Package.Materials[at]);
                return true;
            }
            at -= Materials.Length;
            if (at < Meshes.Length)
            {
                Meshes[at] = BuildMesh(loaded.Meshes[at]);
                return at + 1 < Meshes.Length;
            }
            return false;
        }

        T Own<T>(T asset) where T : UnityEngine.Object
        {
            asset.hideFlags = HideFlags.DontUnloadUnusedAsset;
            _owned.Add(asset);
            return asset;
        }

        Texture2D BuildTexture(VisualTexture info, byte[] chain)
        {
            var format = info.Codec == TextureCodec.Dxt1 ? TextureFormat.DXT1 : TextureFormat.DXT5;
            // O jogo não traz o construtor com número de mips: só a cadeia inteira ou nenhuma. Cadeia parcial fica só no mip 0.
            bool fullChain = info.Mips > 1 && info.Mips == TextureMips.MaxMips(info.Width, info.Height);
            var texture = Own(new Texture2D(info.Width, info.Height, format, fullChain, false));
            texture.filterMode = fullChain ? FilterMode.Trilinear : FilterMode.Bilinear;
            if (!fullChain && info.Mips > 1) Array.Resize(ref chain, (int)TextureMips.MipBytes(info.Width, info.Height, info.Codec));
            texture.LoadRawTextureData((Il2CppStructArray<byte>)chain);
            texture.Apply(false, true);
            return texture;
        }

        Material BuildMaterial(VisualMaterial info)
        {
            var material = Own(new Material(ShaderFor(info.Shader)));
            if (material.HasProperty("_Color")) material.color = new Color(info.Color[0], info.Color[1], info.Color[2], info.Color[3]);
            foreach (KeyValuePair<string, float> property in info.Floats)
                if (material.HasProperty(property.Key)) material.SetFloat(property.Key, property.Value);
            foreach (KeyValuePair<string, float[]> property in info.Vectors)
            {
                if (material.HasProperty(property.Key))
                    material.SetVector(property.Key, new Vector4(property.Value[0], property.Value[1], property.Value[2], property.Value[3]));
                else if (property.Key == "_baseColorFactor" && material.HasProperty("_Color"))
                    material.color = new Color(property.Value[0], property.Value[1], property.Value[2], property.Value[3]);
            }
            foreach (string keyword in info.Keywords) material.EnableKeyword(keyword);
            material.renderQueue = info.RenderQueue;
            foreach (VisualTextureSlot slot in info.Textures)
            {
                Texture2D? texture = _textures[slot.Texture];
                if (texture == null) continue;
                string? targetProp = ResolveTextureProperty(material, slot.Property);
                if (targetProp == null) continue;
                material.SetTexture(targetProp, texture);
                material.SetTextureScale(targetProp, new Vector2(slot.ScaleOffset[0], slot.ScaleOffset[1]));
                material.SetTextureOffset(targetProp, new Vector2(slot.ScaleOffset[2], slot.ScaleOffset[3]));
            }
            return material;
        }

        static string? ResolveTextureProperty(Material material, string property)
        {
            if (material.HasProperty(property)) return property;
            // Quando um shader Piglet (glTF) cai no Standard, reaproveita as texturas nos slots equivalentes.
            string? fallback = property switch
            {
                "_baseColorTexture" => MainTexture,
                "_emissiveTexture" => "_EmissionMap",
                "_normalTexture" => "_BumpMap",
                _ => null,
            };
            return fallback != null && material.HasProperty(fallback) ? fallback : null;
        }

        static Shader ShaderFor(string name)
        {
            string wanted = AllowedShaders.Contains(name) ? name : "Standard";
            Shader? found = FindLiveShader(wanted);
            if (IsAlive(found)) return found!;
            if (LoggedMissingShaders.Add(wanted))
                MelonLogger.Warning($"[Multiplayer] shader {wanted} não encontrado na cena; usando substituto");
            foreach (string candidate in FallbackShaders)
            {
                if (candidate == wanted) continue;
                Shader? fallback = FindLiveShader(candidate);
                if (IsAlive(fallback)) return fallback!;
            }
            foreach (Shader? loaded in Resources.FindObjectsOfTypeAll<Shader>())
                if (IsAlive(loaded)) return loaded!;
            throw new InvalidOperationException($"nenhum shader disponível para {wanted}");
        }

        // Trocas de cena podem descarregar shaders guardados em cache estático; sempre conferir se o objeto nativo segue vivo.
        static Shader? FindLiveShader(string name)
        {
            if (FoundShaders.TryGetValue(name, out Shader? cached))
            {
                if (IsAlive(cached)) return cached;
                FoundShaders.Remove(name);
            }
            Shader? shader = Shader.Find(name);
            if (!IsAlive(shader))
            {
                foreach (Shader? candidate in Resources.FindObjectsOfTypeAll<Shader>())
                {
                    if (IsAlive(candidate) && candidate!.name == name)
                    {
                        shader = candidate;
                        break;
                    }
                }
            }
            if (IsAlive(shader))
            {
                FoundShaders[name] = shader!;
                return shader;
            }
            return null;
        }

        static bool IsAlive(Shader? shader) => shader != null && !shader.WasCollected;

        Mesh BuildMesh(MeshData data)
        {
            var mesh = Own(new Mesh());
            int vertices = data.VertexCount;
            if (vertices > 65535) mesh.indexFormat = IndexFormat.UInt32;
            mesh.vertices = Vectors3(data.Positions, vertices);
            if (data.Normals != null) mesh.normals = Vectors3(data.Normals, vertices);
            if (data.Uvs != null)
            {
                var uv = new Vector2[vertices];
                for (int i = 0; i < vertices; i++) uv[i] = new Vector2(data.Uvs[i * 2], data.Uvs[i * 2 + 1]);
                mesh.uv = uv;
            }
            mesh.subMeshCount = data.SubMeshes.Count;
            for (int s = 0; s < data.SubMeshes.Count; s++) mesh.SetTriangles(data.SubMeshes[s], s);
            if (data.Normals == null) mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            return mesh;
        }

        static Vector3[] Vectors3(float[] values, int count)
        {
            var result = new Vector3[count];
            for (int i = 0; i < count; i++) result[i] = new Vector3(values[i * 3], values[i * 3 + 1], values[i * 3 + 2]);
            return result;
        }

        /// <summary>Destrói cada recurso; malhas, materiais e texturas criados em runtime não somem com os objetos.</summary>
        internal void Destroy()
        {
            _destroyed = true;
            _loaded = null;
            foreach (UnityEngine.Object asset in _owned)
                if (asset != null && !asset.WasCollected) UnityEngine.Object.Destroy(asset);
            _owned.Clear();
        }
    }
}
