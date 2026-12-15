using System;
using System.Collections.Generic;
using System.IO;
using MelonLoader;
using PBSLoaderCommonExtra.Core.Manifest;
using PBSLoaderCommonExtra.Core.Rendering;
using PBSLoaderCommonUtils.Veiculos;
using UnityEngine;

namespace PBSLoaderCommonExtra.Rendering;

/// <summary>
/// Quando o veículo do jogador é um ônibus Extra, troca os materiais do Piglet pelos shaders do Extra e mantém o
/// reflexo do ônibus. O modelo glTF termina de carregar alguns quadros depois de o veículo existir, e partes podem
/// chegar aos poucos, então a troca espera e continua varrendo por um tempo.
/// </summary>
internal sealed class ExtraBusRenderer
{
    const float SettleSeconds = 0.5f;
    const float SweepSeconds = 15f;
    static readonly int BusWorldToLocalId = Shader.PropertyToID("_ExtraBusWorldToLocal");
    static readonly int RainParamsId = Shader.PropertyToID("_ExtraRainParams");
    static readonly int RainTimeId = Shader.PropertyToID("_ExtraRainTime");

    readonly ShaderLibrary _shaders;
    readonly MelonLogger.Instance _log;
    string? _busId;
    float _changedAt;
    int _swappedTotal;
    bool _hasExtraMaterials;
    bool _steeringNormalized;
    bool _rainErrorLogged;
    float _rainWetness, _rainClock, _wiperPhase, _wiperBlend;
    IReadOnlyDictionary<string, MaterialPlan> _plans = new Dictionary<string, MaterialPlan>();
    BusReflection? _reflection;
    SkinFile? _skin;
    readonly Dictionary<string, Texture2D> _skinTextures = new(StringComparer.OrdinalIgnoreCase);

    public ExtraBusRenderer(ShaderLibrary shaders, MelonLogger.Instance log)
    {
        _shaders = shaders;
        _log = log;
    }

    public void OnSceneChanged()
    {
        if (_busId is null || !Veiculo.Existe) return;
        // Revalida shaders/reflexo depois de trocas de tile/rota em mapa contínuo.
        _changedAt = Time.unscaledTime;
    }

    public void OnVehicleChanged()
    {
        _reflection?.Dispose();
        _reflection = null;
        ClearSkin();
        _swappedTotal = 0;
        _hasExtraMaterials = false;
        _steeringNormalized = false;
        _busId = Veiculo.Existe ? ExtraShaders.ExtraBusId(Veiculo.Pasta) : null;
        _plans = _busId is null ? new Dictionary<string, MaterialPlan>() : MaterialPlanner.Load(Veiculo.Pasta);
        if (_busId is not null) LoadSelectedSkin();
        _changedAt = Time.unscaledTime;
        _rainWetness = 0f;
        _wiperBlend = 0f;
        Shader.SetGlobalVector(RainParamsId, Vector4.zero);
    }

    /// <summary>Recarrega a skin selecionada e reaplica nos materiais PBR do ônibus (hot-reload).</summary>
    public void ReloadSkin()
    {
        if (_busId is null || Veiculo.Raiz == null) return;
        ClearSkin();
        LoadSelectedSkin();
        if (_skin is null) return;
        foreach (Renderer renderer in Veiculo.Raiz.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null || renderer.WasCollected) continue;
            if (renderer.sharedMaterials is not { } materials) continue;
            foreach (Material material in materials)
                if (IsValidMaterial(material, out string shaderName))
                    ApplySkin(material, shaderName);
        }
    }

    void ClearSkin()
    {
        foreach (Texture2D tex in _skinTextures.Values)
            if (tex != null) UnityEngine.Object.Destroy(tex);
        _skinTextures.Clear();
        _skin = null;
    }

    void LoadSelectedSkin()
    {
        string selected = "";
        try { selected = Il2Cpp.MepPrefs.GetString("skinDoMod", "") ?? ""; } catch { }
        if (string.IsNullOrWhiteSpace(selected)) return;

        string? packageDir = Path.GetDirectoryName(Veiculo.Pasta.TrimEnd('/', '\\'));
        if (string.IsNullOrEmpty(packageDir)) return;

        string skinsFolder = PackageManifestReader.Read(packageDir).Manifest?.Skins?.Folder ?? SkinFile.DefaultFolder;
        string skinsDir = Path.Combine(packageDir, skinsFolder);
        if (!Directory.Exists(skinsDir)) return;

        string skinFile = Path.Combine(skinsDir, Path.GetFileName(selected));
        SkinFile? parsed = SkinFile.Read(skinFile, skinsDir);
        if (parsed is null || (parsed.PaintTexture is null && parsed.MaterialTextures.Count == 0)) return;
        _skin = parsed;
        _log.Msg($"{_busId}: skin \"{Path.GetFileName(skinFile)}\" carregada (pintura={(parsed.PaintTexture is not null ? Path.GetFileName(parsed.PaintTexture) : "-")}, materiais={parsed.MaterialTextures.Count})");
    }

    public void Tick()
    {
        if (_busId is null) return;
        float elapsed = Time.unscaledTime - _changedAt;
        if (elapsed >= SettleSeconds && elapsed < SweepSeconds) Sweep();
        else if (elapsed >= SweepSeconds && _swappedTotal == 0 && !_hasExtraMaterials) GiveUp();
        _reflection?.Tick();
        UpdateRain();
    }

    void UpdateRain()
    {
        if (Veiculo.Raiz == null || Veiculo.Raiz.WasCollected) return;
        float dt = Time.deltaTime;
        float rainLevel = PBSLoaderCommonUtils.Mundo.Clima.Chuva switch
        {
            PBSLoaderCommonUtils.Mundo.Chuva.Pesada => 1f,
            PBSLoaderCommonUtils.Mundo.Chuva.Media => 0.66f,
            PBSLoaderCommonUtils.Mundo.Chuva.Leve => 0.33f,
            _ => PBSLoaderCommonUtils.Mundo.Clima.Chovendo ? 0.5f : 0f,
        };
        float targetWet = Mathf.Max(rainLevel, PBSLoaderCommonUtils.Mundo.Clima.Molhado);
        float speedNorm = Mathf.Clamp(Veiculo.VelocidadeSinalKmh / 80f, -0.5f, 1.5f);
        float rate = targetWet > _rainWetness ? 0.18f + rainLevel * 0.25f : 0.04f + Mathf.Abs(speedNorm) * 0.08f;
        _rainWetness = Mathf.MoveTowards(_rainWetness, targetWet, dt * rate);

        int wipers = Veiculo.Cabine.Limpadores;
        _wiperBlend = Mathf.MoveTowards(_wiperBlend, wipers > 0 ? 1f : 0f, dt * 2.5f);
        if (wipers > 0) _wiperPhase = (_wiperPhase + dt * (wipers >= 2 ? 1.6f : 0.9f)) % 1f;
        if (_rainWetness > 0.001f) _rainClock += dt * (0.85f + rainLevel * 0.65f);

        try
        {
            Shader.SetGlobalMatrix(BusWorldToLocalId, Veiculo.Raiz.worldToLocalMatrix);
            Shader.SetGlobalVector(RainParamsId, new Vector4(_rainWetness, rainLevel, speedNorm, _wiperBlend));
            Shader.SetGlobalVector(RainTimeId, new Vector4(_rainClock, _wiperPhase, 0f, 0f));
        }
        catch (Exception e)
        {
            if (!_rainErrorLogged) { _rainErrorLogged = true; _log.Warning($"chuva: falha ao enviar parâmetros ao shader ({e.GetType().Name}: {e.Message})"); }
        }
    }

    void Sweep()
    {
        if (Veiculo.Raiz == null || Veiculo.Raiz.WasCollected) return;

        if (!_steeringNormalized) _steeringNormalized = NormalizeSteeringWheel(Veiculo.Raiz);

        // Os shaders do Extra dependem do mapa de reflexo; sem ele, o material fica como o jogo carregou.
        if (_reflection is null)
        {
            if (FindSceneCamera() is not { } main) return;
            _reflection = new BusReflection(Veiculo.Raiz, Veiculo.Caixa.center, main);
        }

        int swapped = SwapMaterials(Veiculo.Raiz);
        if (swapped == 0) return;
        _swappedTotal += swapped;
        _log.Msg($"{_busId}: {swapped} material(is) com shader do Extra (total {_swappedTotal})");
    }

    static Camera? FindSceneCamera()
    {
        Camera? main = Camera.main;
        if (main != null && !main.WasCollected) return main;
        foreach (Camera cam in Camera.allCameras)
            if (cam != null && !cam.WasCollected && cam.enabled && cam.gameObject.activeInHierarchy && cam.targetTexture == null)
                return cam;
        return null;
    }

    // CarregaModBusV1 cria "Volante" na origem mundial, faz SetParent(baseDoBus1) sem zerar localRotation (herdando
    // Inverse(busRot) do spawn do mapa), reparenta _steering_wheel_ para dentro dele com worldPositionStays=true e só
    // depois aplica Volante.localEulerAngles = rotSteeringWheel — somando o ângulo do spawn + rotação duplicada do GLB.
    // Zerar localPosition/localRotation do filho sob Volante/VolanteQueGira deixa o volante exatamente na posição e
    // inclinação do pivô Volante, girando limpo no eixo Y de VolanteQueGira.
    bool NormalizeSteeringWheel(Transform root)
    {
        Transform pivot = root.Find("Volante/VolanteQueGira");
        if (pivot == null || pivot.childCount == 0) return false;
        for (int i = 0; i < pivot.childCount; i++)
        {
            Transform child = pivot.GetChild(i);
            Vector3 oldPos = child.localPosition;
            Vector3 oldRot = child.localEulerAngles;
            child.localPosition = Vector3.zero;
            child.localRotation = Quaternion.identity;
            _log.Msg($"{_busId}: volante \"{child.name}\" alinhado no pivô (antes localPos={oldPos}, localRot={oldRot}, localScale={child.localScale})");
        }

        return true;
    }

    void GiveUp()
    {
        bool noRoot = Veiculo.Raiz == null || Veiculo.Raiz.WasCollected;
        int rendererCount = noRoot ? 0 : Veiculo.Raiz!.GetComponentsInChildren<Renderer>(true).Count;
        _log.Warning($"{_busId}: nenhum material do Piglet encontrado em {SweepSeconds} s (reflexo={_reflection is not null}, cam={FindSceneCamera() != null}, root={(noRoot ? "null" : "ok")}, renderers={rendererCount}); o ônibus fica com os materiais do jogo");
        _reflection?.Dispose();
        _reflection = null;
        _busId = null;
    }

    int SwapMaterials(Transform root)
    {
        if (root == null || root.WasCollected) return 0;
        int swapped = 0;
        foreach (Renderer renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            if (renderer == null || renderer.WasCollected) continue;
            if (renderer.sharedMaterials is not { } materials) continue;
            foreach (Material material in materials)
            {
                if (material == null || material.WasCollected) continue;
                Shader? current = material.shader;
                if (current != null && !current.WasCollected)
                {
                    string currentShaderName = current.name ?? "";
                    if (currentShaderName.StartsWith("Extra/", StringComparison.OrdinalIgnoreCase))
                    {
                        _hasExtraMaterials = true;
                        if (current.isSupported) continue;
                        Shader? repaired = _shaders.Find(currentShaderName);
                        if (repaired != null && !repaired.WasCollected)
                        {
                            material.shader = repaired;
                            swapped++;
                        }
                        continue;
                    }
                    if (ExtraShaders.ReplacementFor(currentShaderName) is not { } fallback) continue;
                    MaterialPlan? plan = PlanFor(material, fallback);
                    Shader? shader = (plan is null ? null : _shaders.Find(plan.Shader)) ?? _shaders.Find(fallback);
                    if (shader == null || shader.WasCollected) continue;
                    string targetShaderName = shader.name ?? "";
                    bool planned = plan is not null && targetShaderName == plan.Shader;
                    material.shader = shader;
                    if (planned) ApplyFloats(material, plan!);
                    ApplySkin(material, targetShaderName);
                    DisablePlaceholderNormal(material);
                    FallbackEmissiveTexture(material);
                    _hasExtraMaterials = true;
                    swapped++;
                }
            }
        }

        return swapped;
    }

    static bool IsValidMaterial(Material? material, out string shaderName)
    {
        shaderName = "";
        if (material == null || material.WasCollected) return false;
        Shader? shader = material.shader;
        if (shader == null || shader.WasCollected) return false;
        shaderName = shader.name ?? "";
        return shaderName.Length > 0;
    }

    void ApplySkin(Material material, string shaderName)
    {
        if (_skin is null) return;
        string matName = material.name ?? "";
        if (matName.EndsWith(" (Instance)", StringComparison.Ordinal))
            matName = matName.Substring(0, matName.Length - " (Instance)".Length);

        string? imagePath = null;
        if (!_skin.MaterialTextures.TryGetValue(matName, out imagePath) && shaderName == ExtraShaders.Paint)
            imagePath = _skin.PaintTexture;
        if (imagePath is null) return;

        Texture2D? texture = LoadSkinTexture(imagePath);
        if (texture == null) return;
        if (material.HasProperty("_baseColorTexture")) material.SetTexture("_baseColorTexture", texture);
        if (material.HasProperty("_MainTex")) material.SetTexture("_MainTex", texture);
    }

    Texture2D? LoadSkinTexture(string imagePath)
    {
        if (_skinTextures.TryGetValue(imagePath, out Texture2D? cached) && cached != null) return cached;
        try
        {
            byte[] bytes = File.ReadAllBytes(imagePath);
            Texture2D? tex = imagePath.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)
                ? LoadDdsTexture(imagePath, bytes)
                : LoadEncodedImageTexture(imagePath, bytes);
            if (tex == null) return null;
            _skinTextures[imagePath] = tex;
            return tex;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _log.Warning($"{_busId}: não foi possível carregar textura de skin \"{Path.GetFileName(imagePath)}\": {e.Message}");
            return null;
        }
    }

    Texture2D? LoadDdsTexture(string imagePath, byte[] bytes)
    {
        DdsImage? dds = DdsReader.Read(bytes, out string? error);
        if (dds is null)
        {
            _log.Warning($"{_busId}: skin DDS \"{Path.GetFileName(imagePath)}\" ignorada: {error}");
            return null;
        }

        TextureFormat unityFormat = dds.Format switch
        {
            DdsFormat.Dxt1 => TextureFormat.DXT1,
            DdsFormat.Dxt5 => TextureFormat.DXT5,
            DdsFormat.Bgra32 => TextureFormat.BGRA32,
            _ => TextureFormat.RGBA32,
        };
        var tex = new Texture2D(dds.Width, dds.Height, unityFormat, dds.HasMipMaps)
        {
            filterMode = dds.HasMipMaps ? FilterMode.Trilinear : FilterMode.Bilinear,
            anisoLevel = 8,
            name = Path.GetFileName(imagePath),
        };
        tex.LoadRawTextureData(dds.Data);
        tex.Apply(false, true);
        return tex;
    }

    static Texture2D? LoadEncodedImageTexture(string imagePath, byte[] bytes)
    {
        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true)
        {
            filterMode = FilterMode.Trilinear,
            anisoLevel = 8,
            name = Path.GetFileName(imagePath),
        };
        if (!ImageConversion.LoadImage(tex, bytes, false))
        {
            UnityEngine.Object.Destroy(tex);
            return null;
        }

        // Comprime PNG/JPG para DXT1/DXT5 na GPU (4x-8x menos VRAM) e libera a cópia na RAM da CPU.
        if ((tex.width & 3) == 0 && (tex.height & 3) == 0) tex.Compress(true);
        tex.Apply(false, true);
        return tex;
    }

    // O plano só vale se for do mesmo tipo que o Piglet importou: vidro para material transparente, opaco para opaco.
    MaterialPlan? PlanFor(Material material, string fallback)
    {
        if (!_plans.TryGetValue(material.name ?? "", out MaterialPlan? plan)) return null;
        bool planIsGlass = plan.Shader == ExtraShaders.Glass;
        return planIsGlass == (fallback == ExtraShaders.Glass) ? plan : null;
    }

    // Sem mapa de normal no glTF, o Piglet põe a RuntimeDefaultNormalTexture da Unity, que é sRGB e codificada para o
    // UnpackNormal; lida como normal RGB do glTF ela entorta a superfície uns 45°.
    static void DisablePlaceholderNormal(Material material)
    {
        if (!material.HasProperty("_normalTexture")) return;
        Texture normal = material.GetTexture("_normalTexture");
        if (normal == null || normal.WasCollected || (normal.name ?? "").StartsWith("RuntimeDefault", System.StringComparison.Ordinal))
            material.SetFloat("_normalScale", 0f);
    }

    // Sem emissiveTexture no glTF, o Piglet põe a textura branca padrão da Unity; se o material tiver textura na cor
    // base, a emissão deve iluminar a própria textura do material em vez de somar branco puro por cima dela.
    static void FallbackEmissiveTexture(Material material)
    {
        if (!material.HasProperty("_emissiveTexture") || !material.HasProperty("_baseColorTexture")) return;
        Texture emissive = material.GetTexture("_emissiveTexture");
        if (emissive != null && !emissive.WasCollected && !(emissive.name ?? "").StartsWith("RuntimeDefault", System.StringComparison.Ordinal)) return;
        Texture baseColor = material.GetTexture("_baseColorTexture");
        if (baseColor == null || baseColor.WasCollected || (baseColor.name ?? "").StartsWith("RuntimeDefault", System.StringComparison.Ordinal)) return;
        material.SetTexture("_emissiveTexture", baseColor);
        material.SetTextureScale("_emissiveTexture", material.GetTextureScale("_baseColorTexture"));
        material.SetTextureOffset("_emissiveTexture", material.GetTextureOffset("_baseColorTexture"));
    }

    static void ApplyFloats(Material material, MaterialPlan plan)
    {
        foreach ((string property, float value) in plan.Floats)
            if (material.HasProperty(property)) material.SetFloat(property, value);
    }
}
