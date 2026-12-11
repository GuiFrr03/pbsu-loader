using System;
using System.Collections.Generic;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Passageiros genéricos leves mostrados dentro do fantoche em LOD0 conforme a contagem recebida no snapshot. Usa uma
    /// única malha procedural e poucos materiais compartilhados (com <see cref="HideFlags.DontUnloadUnusedAsset"/>), sem
    /// depender de assets externos do jogo.
    /// </summary>
    internal sealed class GenericPassengers : IDisposable
    {
        const int MaxPerSection = 24;
        const int CreatePerFrame = 4;
        const float SeatHeightFromFloor = 1.05f;

        static readonly Color[] Palette =
        {
            new(0.24f, 0.30f, 0.42f, 1f),
            new(0.45f, 0.28f, 0.24f, 1f),
            new(0.26f, 0.38f, 0.30f, 1f),
            new(0.42f, 0.40f, 0.34f, 1f),
            new(0.32f, 0.26f, 0.38f, 1f),
        };

        static Mesh? _sharedMesh;
        static Material[]? _sharedMaterials;

        readonly ushort _seed;
        readonly List<GameObject> _figures = new();
        int _shownCount = -1;
        bool _shownVisible;

        internal GenericPassengers(ushort seed) => _seed = seed;

        internal int VisibleCount => _shownVisible ? Math.Max(0, _shownCount) : 0;

        internal void Update(int count, bool visible, IReadOnlyList<Transform> sections, IReadOnlyList<SectionBox>? boxes)
        {
            int limit = sections.Count * MaxPerSection;
            int clamped = visible ? Math.Clamp(count, 0, limit) : 0;
            bool needMore = clamped > _figures.Count && boxes != null && boxes.Count > 0;
            if (!needMore && clamped == _shownCount && visible == _shownVisible) return;
            _shownVisible = visible;

            if (needMore) EnsureFigures(Math.Min(clamped, _figures.Count + CreatePerFrame), sections, boxes!);
            _shownCount = Math.Min(clamped, _figures.Count);
            for (int i = 0; i < _figures.Count; i++)
            {
                GameObject figure = _figures[i];
                if (figure != null && !figure.WasCollected) figure.SetActive(i < _shownCount);
            }
        }

        void EnsureFigures(int needed, IReadOnlyList<Transform> sections, IReadOnlyList<SectionBox> boxes)
        {
            Mesh mesh = SharedMesh();
            Material[] materials = SharedMaterials();
            int sectionCount = Math.Min(sections.Count, boxes.Count);
            if (sectionCount == 0) return;

            while (_figures.Count < needed)
            {
                int idx = _figures.Count;
                int section = idx % sectionCount;
                int slot = idx / sectionCount;
                SectionBox box = boxes[section];
                var go = new GameObject($"Passageiro_{idx}");
                go.transform.SetParent(sections[section], false);
                go.transform.localPosition = SeatPosition(box, slot);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var renderer = go.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = materials[(_seed + idx * 3) % materials.Length];
                renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                _figures.Add(go);
            }
        }

        static Vector3 SeatPosition(SectionBox box, int slot)
        {
            Vector3 size = LocalVehicleCapture.ToUnity(box.Size);
            Vector3 min = LocalVehicleCapture.ToUnity(box.Min);
            bool alongZ = size.z >= size.x;
            float length = alongZ ? size.z : size.x;
            float width = alongZ ? size.x : size.z;

            int row = slot / 2;
            int side = slot % 2;
            float t = (row + 0.5f) / (MaxPerSection / 2f);
            float along = length * (0.16f + 0.68f * Math.Clamp(t, 0f, 1f));
            float across = width * (side == 0 ? 0.22f : 0.78f);
            float y = min.y + Math.Min(SeatHeightFromFloor, size.y * 0.45f);
            return alongZ ? new Vector3(min.x + across, y, min.z + along) : new Vector3(min.x + along, y, min.z + across);
        }

        static Mesh SharedMesh()
        {
            if (_sharedMesh != null && !_sharedMesh.WasCollected) return _sharedMesh;
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            // Tronco sentado + cabeça simples (2 caixas = 24 triângulos).
            AddBox(vertices, triangles, new Vector3(0f, 0.25f, 0f), new Vector3(0.36f, 0.48f, 0.24f));
            AddBox(vertices, triangles, new Vector3(0f, 0.62f, 0f), new Vector3(0.20f, 0.22f, 0.20f));
            var mesh = new Mesh { hideFlags = HideFlags.DontUnloadUnusedAsset };
            mesh.vertices = vertices.ToArray();
            mesh.triangles = triangles.ToArray();
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            mesh.UploadMeshData(true);
            _sharedMesh = mesh;
            return mesh;
        }

        static Material[] SharedMaterials()
        {
            if (_sharedMaterials != null && _sharedMaterials[0] != null && !_sharedMaterials[0].WasCollected) return _sharedMaterials;
            Shader shader = Shader.Find("Standard") ?? Shader.Find("Sprites/Default")!;
            var materials = new Material[Palette.Length];
            for (int i = 0; i < Palette.Length; i++)
            {
                var mat = new Material(shader) { hideFlags = HideFlags.DontUnloadUnusedAsset };
                if (mat.HasProperty("_Color")) mat.color = Palette[i];
                if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0.1f);
                materials[i] = mat;
            }
            _sharedMaterials = materials;
            return materials;
        }

        static void AddBox(List<Vector3> vertices, List<int> triangles, Vector3 center, Vector3 size)
        {
            Vector3 h = size * 0.5f;
            int b = vertices.Count;
            vertices.Add(center + new Vector3(-h.x, -h.y, -h.z));
            vertices.Add(center + new Vector3(h.x, -h.y, -h.z));
            vertices.Add(center + new Vector3(h.x, -h.y, h.z));
            vertices.Add(center + new Vector3(-h.x, -h.y, h.z));
            vertices.Add(center + new Vector3(-h.x, h.y, -h.z));
            vertices.Add(center + new Vector3(h.x, h.y, -h.z));
            vertices.Add(center + new Vector3(h.x, h.y, h.z));
            vertices.Add(center + new Vector3(-h.x, h.y, h.z));
            int[] idx =
            {
                0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7,
                0, 1, 5, 0, 5, 4, 1, 2, 6, 1, 6, 5,
                2, 3, 7, 2, 7, 6, 3, 0, 4, 3, 4, 7,
            };
            foreach (int i in idx) triangles.Add(b + i);
        }

        public void Dispose()
        {
            foreach (GameObject figure in _figures)
                if (figure != null && !figure.WasCollected) UnityEngine.Object.Destroy(figure);
            _figures.Clear();
            _shownCount = -1;
            _shownVisible = false;
        }
    }
}
