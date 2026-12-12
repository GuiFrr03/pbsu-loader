using System;
using MelonLoader;
using UnityEngine;
using UnityEngine.Rendering;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Seta colorida posicionada na camada do GPS do jogo em cima da primeira seção de um fantoche remoto,
    /// visível apenas na câmera ortográfica do minimapa/radar (nunca na câmera principal 3D).
    /// </summary>
    internal sealed class PuppetMapMarker : IDisposable
    {
        const float ArrowHalfWidth = 5.4f;
        const float ArrowLength = 13.5f;
        const float DefaultHeight = 25f;

        static int _cachedLayer = -2;
        static float _cachedHeight = DefaultHeight;
        static float _nextProbeTime;
        static bool _logged;

        readonly Transform _parent;
        readonly Color _color;
        GameObject? _root;
        Mesh? _mesh;
        Material? _fillMaterial;
        Material? _outlineMaterial;

        internal PuppetMapMarker(Transform parent, Color color)
        {
            _parent = parent;
            _color = color;
        }

        internal void Ensure()
        {
            if (_root != null && !_root.WasCollected) return;
            if (!TryResolveGpsLayer(out int layer, out float height)) return;

            _mesh = BuildArrowMesh();
            Shader? shader = FindMarkerShader();
            if (shader == null) return;

            _fillMaterial = new Material(shader) { color = _color, hideFlags = HideFlags.DontUnloadUnusedAsset };
            _outlineMaterial = new Material(shader) { color = new Color(0.05f, 0.06f, 0.08f, 0.95f), hideFlags = HideFlags.DontUnloadUnusedAsset };

            _root = new GameObject("PBSLoaderCommonMultiplayer_MarcadorGPS") { layer = layer };
            _root.transform.SetParent(_parent, false);
            _root.transform.localPosition = new Vector3(0f, height, 0f);
            _root.transform.localRotation = Quaternion.identity;

            CreateLayerChild(_root.transform, "Contorno", layer, _mesh, _outlineMaterial, new Vector3(1.22f, 1f, 1.18f), -0.15f);
            CreateLayerChild(_root.transform, "Seta", layer, _mesh, _fillMaterial, Vector3.one, 0f);
        }

        static void CreateLayerChild(Transform parent, string name, int layer, Mesh mesh, Material material, Vector3 scale, float yOffset)
        {
            var go = new GameObject(name) { layer = layer };
            go.transform.SetParent(parent, false);
            go.transform.localPosition = new Vector3(0f, yOffset, 0f);
            go.transform.localScale = scale;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
        }

        static bool TryResolveGpsLayer(out int layer, out float height)
        {
            if (_cachedLayer >= 0)
            {
                layer = _cachedLayer;
                height = _cachedHeight;
                return true;
            }
            if (Time.unscaledTime < _nextProbeTime)
            {
                layer = -1;
                height = DefaultHeight;
                return false;
            }
            _nextProbeTime = Time.unscaledTime + 1f;

            Camera? mainCam = Camera.main;
            int mainMask = mainCam != null && !mainCam.WasCollected ? mainCam.cullingMask : -1;

            GameObject? playerArrow = GameObject.Find("setaGPS");
            if (playerArrow != null && !playerArrow.WasCollected)
            {
                int candidate = playerArrow.layer;
                // Só usa a camada se a câmera principal 3D não a renderizar (evita seta flutuando no céu em 3D).
                if (candidate >= 0 && (mainMask & (1 << candidate)) == 0)
                {
                    _cachedLayer = candidate;
                    float y = playerArrow.transform.localPosition.y;
                    _cachedHeight = y >= 4f && y <= 120f ? y : DefaultHeight;
                    LogOnce(_cachedLayer, _cachedHeight, "setaGPS");
                    layer = _cachedLayer;
                    height = _cachedHeight;
                    return true;
                }
            }

            Il2Cpp.camGPSsemFog? gpsScript = UnityEngine.Object.FindObjectOfType<Il2Cpp.camGPSsemFog>();
            Camera? gpsCam = gpsScript != null && !gpsScript.WasCollected ? gpsScript.GetComponent<Camera>() : null;
            if (gpsCam != null && !gpsCam.WasCollected)
            {
                int exclusive = gpsCam.cullingMask & ~mainMask;
                for (int bit = 31; bit >= 0; bit--)
                {
                    if ((exclusive & (1 << bit)) != 0)
                    {
                        _cachedLayer = bit;
                        _cachedHeight = DefaultHeight;
                        LogOnce(_cachedLayer, _cachedHeight, "camGPS");
                        layer = _cachedLayer;
                        height = _cachedHeight;
                        return true;
                    }
                }
            }

            layer = -1;
            height = DefaultHeight;
            return false;
        }

        static void LogOnce(int layer, float height, string source)
        {
            if (_logged) return;
            _logged = true;
            MelonLogger.Msg($"[Multiplayer] marcadores no mapa GPS na camada {layer} (y={height:0.#} m, origem {source})");
        }

        internal static void ResetCache()
        {
            _cachedLayer = -2;
            _cachedHeight = DefaultHeight;
            _nextProbeTime = 0f;
        }

        // Seta/chevron horizontal no plano XZ apontando para +Z (frente do ônibus).
        static Mesh BuildArrowMesh()
        {
            var mesh = new Mesh { hideFlags = HideFlags.DontUnloadUnusedAsset };
            float w = ArrowHalfWidth;
            float tip = ArrowLength * 0.58f;
            float back = -ArrowLength * 0.42f;
            float notch = -ArrowLength * 0.16f;
            mesh.vertices = new[]
            {
                new Vector3(0f, 0f, tip),
                new Vector3(w, 0f, back),
                new Vector3(0f, 0f, notch),
                new Vector3(-w, 0f, back),
            };
            // Normais para +Y (viradas para a câmera ortográfica olhando de cima).
            mesh.normals = new[] { Vector3.up, Vector3.up, Vector3.up, Vector3.up };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateBounds();
            return mesh;
        }

        static Shader? FindMarkerShader()
        {
            foreach (string name in new[] { "Sprites/Default", "UI/Default", "Unlit/Color", "Standard" })
            {
                Shader? shader = Shader.Find(name);
                if (shader != null && !shader.WasCollected) return shader;
            }
            return null;
        }

        public void Dispose()
        {
            if (_root != null && !_root.WasCollected) UnityEngine.Object.Destroy(_root);
            _root = null;
            if (_mesh != null && !_mesh.WasCollected) UnityEngine.Object.Destroy(_mesh);
            _mesh = null;
            if (_fillMaterial != null && !_fillMaterial.WasCollected) UnityEngine.Object.Destroy(_fillMaterial);
            _fillMaterial = null;
            if (_outlineMaterial != null && !_outlineMaterial.WasCollected) UnityEngine.Object.Destroy(_outlineMaterial);
            _outlineMaterial = null;
        }
    }
}
