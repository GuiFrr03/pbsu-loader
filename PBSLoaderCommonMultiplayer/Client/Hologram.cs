using System;
using System.Collections.Generic;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// O fantoche enquanto o pacote não está montado: contorno de ônibus em arame na cor do jogador, um volume translúcido
    /// que enche com o download e um anel no nível dele. Sem progresso conhecido, o anel sobe e desce devagar; com a
    /// animação desligada, fica parado.
    /// </summary>
    internal sealed class Hologram
    {
        const float BeamMetres = 0.045f;
        const float WireAlpha = 0.85f;
        const float FillAlpha = 0.10f;
        const float RingAlpha = 1f;
        const float SweepSeconds = 3f;
        const float FadeSeconds = 0.35f;

        static Shader? _shader;
        static bool _shaderLogged;

        readonly List<GameObject> _objects = new();
        readonly List<Material> _owned = new();
        readonly List<Mesh> _meshes = new();
        readonly List<(Transform Fill, Transform Ring, SectionBox Box)> _levels = new();
        readonly Material _wire;
        readonly Material _fill;
        readonly Material _ring;
        readonly Color _color;
        float _shown;
        float _fadeStart = -1f;

        internal Hologram(Color color, IReadOnlyList<Transform> sections, IReadOnlyList<SectionBox> boxes)
        {
            _color = color;
            _wire = Own(new Material(Shader));
            _fill = Own(new Material(Shader));
            _ring = Own(new Material(Shader));
            Build(sections, boxes);
            Tint(color, 1f);
        }

        /// <summary>Terminou de sumir depois de <see cref="FadeOut"/>.</summary>
        internal bool Gone { get; private set; }

        static Shader Shader
        {
            get
            {
                // Trocas de cena podem descarregar o shader em cache; conferir objeto vivo via == do Unity, sem usar ??.
                if (_shader == null || _shader.WasCollected)
                {
                    string[] candidates = { "Sprites/Default", "UI/Default", "Hidden/Internal-Colored", "Standard", "Legacy Shaders/Diffuse" };
                    _shader = null;
                    foreach (string name in candidates)
                    {
                        Shader? found = UnityEngine.Shader.Find(name);
                        if (found != null && !found.WasCollected)
                        {
                            _shader = found;
                            break;
                        }
                    }
                    if (!_shaderLogged)
                    {
                        _shaderLogged = true;
                        MelonLogger.Msg($"[Multiplayer] holograma com o shader {(_shader != null ? _shader.name : "nenhum")}");
                    }
                }
                return _shader!;
            }
        }

        /// <summary>Troca as caixas (as medidas reais chegam com o pacote) mantendo o nível e a cor.</summary>
        internal void Rebuild(IReadOnlyList<Transform> sections, IReadOnlyList<SectionBox> boxes)
        {
            DestroyObjects();
            Build(sections, boxes);
        }

        void Build(IReadOnlyList<Transform> sections, IReadOnlyList<SectionBox> boxes)
        {
            for (int s = 0; s < sections.Count; s++)
            {
                SectionBox box = s < boxes.Count ? boxes[s] : PuppetBounds.Default;
                Part(sections[s], "Holograma", HologramShape.Beams(HologramShape.Bus(box), BeamMetres), _wire);
                Transform fill = Part(sections[s], "Holograma_Volume", HologramShape.FillBox(box), _fill);
                Transform ring = Part(sections[s], "Holograma_Nivel", HologramShape.Beams(HologramShape.Ring(box), BeamMetres * 1.5f), _ring);
                fill.localPosition = new Vector3(0, box.Min.Y, 0);
                _levels.Add((fill, ring, box));
            }
            Place(_shown);
        }

        Transform Part(Transform section, string name, WireMeshData data, Material material)
        {
            var go = new GameObject(name);
            go.transform.SetParent(section, false);
            _objects.Add(go);
            var mesh = new Mesh { hideFlags = HideFlags.DontUnloadUnusedAsset };
            _meshes.Add(mesh);
            int count = data.Positions.Length / 3;
            var vertices = new Vector3[count];
            for (int i = 0; i < count; i++) vertices[i] = new Vector3(data.Positions[i * 3], data.Positions[i * 3 + 1], data.Positions[i * 3 + 2]);
            mesh.vertices = vertices;
            mesh.subMeshCount = data.Lines.Length > 0 ? 2 : 1;
            mesh.SetTriangles(data.Triangles, 0);
            if (data.Lines.Length > 0) mesh.SetIndices(data.Lines, MeshTopology.Lines, 1);
            mesh.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = data.Lines.Length > 0 ? new[] { material, material } : new[] { material };
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            return go.transform;
        }

        Material Own(Material material)
        {
            material.hideFlags = HideFlags.DontUnloadUnusedAsset;
            _owned.Add(material);
            return material;
        }

        /// <summary>
        /// Um quadro. <paramref name="progress"/> é de 0 a 1, ou null sem progresso conhecido; <paramref name="failed"/>
        /// apaga a cor, para o jogador ver que aquele ônibus não vai carregar.
        /// </summary>
        internal void Update(float? progress, bool failed, bool animate, float timeSeconds, float deltaSeconds)
        {
            if (_fadeStart >= 0f)
            {
                float t = Math.Clamp((timeSeconds - _fadeStart) / FadeSeconds, 0f, 1f);
                Tint(_color, 1f - t);
                if (t >= 1f) Destroy();
                return;
            }
            float target = progress ?? 0f;
            _shown = Mathf.MoveTowards(_shown, target, Math.Max(0.5f * deltaSeconds, (target - _shown) * Math.Min(1f, 6f * deltaSeconds)));
            Tint(failed ? Color.gray : _color, failed ? 0.5f : 1f);
            float ring = progress == null && animate && !failed ? 0.5f - 0.5f * Mathf.Cos(timeSeconds * Mathf.PI * 2f / SweepSeconds) : _shown;
            Place(_shown, ring);
        }

        void Place(float fill) => Place(fill, fill);

        void Place(float fill, float ring)
        {
            foreach ((Transform fillPart, Transform ringPart, SectionBox box) in _levels)
            {
                float height = box.Size.Y;
                fillPart.localScale = new Vector3(1f, Math.Max(0.001f, fill * height), 1f);
                ringPart.localPosition = new Vector3(0, ring * height, 0);
            }
        }

        void Tint(Color color, float alpha)
        {
            _wire.color = new Color(color.r, color.g, color.b, WireAlpha * alpha);
            _fill.color = new Color(color.r, color.g, color.b, FillAlpha * alpha);
            _ring.color = new Color(Mathf.Lerp(color.r, 1f, 0.5f), Mathf.Lerp(color.g, 1f, 0.5f), Mathf.Lerp(color.b, 1f, 0.5f), RingAlpha * alpha);
        }

        /// <summary>Começa a sumir: o modelo de verdade aparece por baixo.</summary>
        internal void FadeOut(float timeSeconds)
        {
            if (_fadeStart < 0f) _fadeStart = timeSeconds;
        }

        void DestroyObjects()
        {
            foreach (GameObject go in _objects)
                if (go != null && !go.WasCollected) UnityEngine.Object.Destroy(go);
            _objects.Clear();
            _levels.Clear();
            foreach (Mesh mesh in _meshes)
                if (mesh != null && !mesh.WasCollected) UnityEngine.Object.Destroy(mesh);
            _meshes.Clear();
        }

        internal void Destroy()
        {
            Gone = true;
            DestroyObjects();
            foreach (Material material in _owned)
                if (material != null && !material.WasCollected) UnityEngine.Object.Destroy(material);
            _owned.Clear();
        }
    }
}
