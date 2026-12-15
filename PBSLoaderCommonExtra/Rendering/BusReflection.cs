using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace PBSLoaderCommonExtra.Rendering;

/// <summary>
/// Mapa de reflexo do ônibus: uma câmera no centro dele renderiza o ambiente num cubemap HDR com mipmaps, uma face por
/// quadro. Os shaders do Extra leem o mapa por <c>_ExtraReflection</c>; o cenário não usa e não muda.
/// </summary>
internal sealed class BusReflection : IDisposable
{
    const int Size = 512;

    static readonly int ReflectionId = Shader.PropertyToID("_ExtraReflection");
    static readonly int MipsId = Shader.PropertyToID("_ExtraReflectionMips");
    static readonly int IntensityId = Shader.PropertyToID("_ExtraReflectionIntensity");

    readonly Transform _bus;
    readonly Vector3 _localCenter;
    readonly GameObject _cameraObject;
    readonly Camera _camera;
    RenderTexture _cube;
    Renderer[] _busRenderers = Array.Empty<Renderer>();
    bool[] _wasHidden = Array.Empty<bool>();
    int _nextFace;

    /// <param name="bus">Raiz do ônibus.</param>
    /// <param name="localCenter">Centro do ônibus no espaço da raiz, onde a câmera fica.</param>
    /// <param name="reference">Câmera do jogo, de onde vêm céu, camadas e distâncias.</param>
    public BusReflection(Transform bus, Vector3 localCenter, Camera reference)
    {
        _bus = bus;
        _localCenter = localCenter;
        _cube = CreateCube();

        _cameraObject = new GameObject("ExtraReflectionCamera");
        _camera = _cameraObject.AddComponent<Camera>();
        _camera.CopyFrom(reference);
        _camera.enabled = false;
        _camera.renderingPath = RenderingPath.Forward;
        _camera.allowMSAA = false;
        _camera.nearClipPlane = 0.1f;
        _camera.farClipPlane = 500f;

        BindGlobals();
        RenderAllFaces();
    }

    static RenderTexture CreateCube()
    {
        var cube = new RenderTexture(Size, Size, 16, RenderTextureFormat.ARGBHalf)
        {
            dimension = TextureDimension.Cube,
            useMipMap = true,
            autoGenerateMips = false,
            filterMode = FilterMode.Trilinear,
            name = "ExtraReflection",
            // Protege contra Resources.UnloadUnusedAssets() nas trocas de rota/tile (senão o vidro fica preto).
            hideFlags = HideFlags.DontUnloadUnusedAsset,
        };
        cube.Create();
        return cube;
    }

    void BindGlobals()
    {
        Shader.SetGlobalTexture(ReflectionId, _cube);
        // Mesma proporção do Standard da Unity (6 níveis de rugosidade num mapa de 128): o mip mais borrado fica com 2 px.
        Shader.SetGlobalFloat(MipsId, Mathf.Log(Size, 2) - 1);
        Shader.SetGlobalFloat(IntensityId, 1f);
    }

    void RenderAllFaces()
    {
        if (_bus == null || _bus.WasCollected || !_bus.gameObject.activeInHierarchy) return;
        for (int face = 0; face < 6; face++) RenderFace(face);
        _cube.GenerateMips();
    }

    /// <summary>Atualiza uma face; chamado uma vez por quadro.</summary>
    public void Tick()
    {
        if (_bus == null || _bus.WasCollected || _camera == null || _camera.WasCollected) return;
        if (!_bus.gameObject.activeInHierarchy) return;
        if (_cube == null || _cube.WasCollected || !_cube.IsCreated())
        {
            _cube = CreateCube();
            BindGlobals();
            RenderAllFaces();
            return;
        }
        RenderFace(_nextFace);
        _nextFace = (_nextFace + 1) % 6;
        if (_nextFace == 0) _cube.GenerateMips();
    }

    void RenderFace(int face)
    {
        // A cada volta completa a lista de peças é refeita: partes podem ser ligadas ou importadas depois.
        if (face == 0 || _busRenderers.Length == 0) _busRenderers = _bus.GetComponentsInChildren<Renderer>(true);
        _cameraObject.transform.position = _bus.TransformPoint(_localCenter);
        HideBus();
        try
        {
            _camera.RenderToCubemap(_cube, 1 << face);
        }
        finally
        {
            RestoreBus();
        }
    }

    // A câmera fica dentro do ônibus; ele não pode aparecer no próprio reflexo. Cada peça volta ao estado que tinha,
    // porque o jogo ou outro mod pode ter escondido alguma.
    void HideBus()
    {
        if (_wasHidden.Length != _busRenderers.Length) _wasHidden = new bool[_busRenderers.Length];
        for (int i = 0; i < _busRenderers.Length; i++)
        {
            Renderer renderer = _busRenderers[i];
            if (renderer == null || renderer.WasCollected) continue;
            _wasHidden[i] = renderer.forceRenderingOff;
            renderer.forceRenderingOff = true;
        }
    }

    void RestoreBus()
    {
        for (int i = 0; i < _busRenderers.Length; i++)
        {
            Renderer renderer = _busRenderers[i];
            if (renderer != null && !renderer.WasCollected) renderer.forceRenderingOff = _wasHidden[i];
        }
    }

    public void Dispose()
    {
        Shader.SetGlobalFloat(IntensityId, 0f);
        if (_cameraObject != null && !_cameraObject.WasCollected) Object.Destroy(_cameraObject);
        if (_cube != null && !_cube.WasCollected)
        {
            _cube.Release();
            Object.Destroy(_cube);
        }
    }
}
