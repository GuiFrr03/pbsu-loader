using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2Cpp;
using Il2CppMep;
using MelonLoader;
using UnityEngine;

namespace PBSLoaderCommonUtils.Veiculos
{
    // Protege os shaders, texturas, cubemaps e materiais de vidro dos ônibus clássicos contra
    // descarte em Resources.UnloadUnusedAssets() durante trocas de rota
    // (MepMobileControls.ConfiguraNovaLinha / MoveOBusaoNoMapaContinuo / TrocaItinerario.DestroyLetreiros /
    //  DicCacheMods.ClearCache / cenaEscolhaLinha).
    //
    // Causas raiz no jogo original que causam vidros roxos ou para-brisa frontal totalmente preto:
    //   1. CarregaModBusV1, CarregaModBusV1Nativo, MEPControlesBus e MepControlesLuzesBusao fazem
    //      Shader.Find(...) em Awake e aplicam em materiais sem checar null (AplicaShaderTransparente /
    //      AjeitaShadersVertexLit). Se UnloadUnusedAssets() descarregar o shader entre rotas, os vidros ficam roxos.
    //   2. Durante MoveOBusaoNoMapaContinuo o jogo desativa o ônibus (SetActive(false)) e chama
    //      Resources.UnloadUnusedAssets() antes de reativá-lo. Materiais de vidro reflexivo (_glass001_ /
    //      DicCacheMods.glassReflective), texturas de vidro ou camadas de chuva (ZTWC / ZTWC2 / ZTWN /
    //      MepChuvaVidrosJogadorUltra._mat) podem perder shader, _Cube ou _MainTex, deixando o para-brisa preto.
    internal static class ReparoVidros
    {
        static readonly string[] ShadersBase =
        {
            "Legacy Shaders/Transparent/Diffuse",
            "Transparent/Diffuse",
            "Legacy Shaders/Transparent/Cutout/Diffuse",
            "Transparent/Cutout/Diffuse",
            "Legacy Shaders/Diffuse",
            "Diffuse",
            "Standard",
            "Legacy Shaders/Self-Illumin/Diffuse",
            "Self-Illumin/Diffuse",
            "Legacy Shaders/VertexLit",
            "VertexLit",
            "Glass Reflective",
            "Mobile/Particles/Additive",
            "Particles/Additive",
            "Piglet/MetallicRoughnessOpaque",
        };

        static readonly Dictionary<string, Shader> _cache = new(StringComparer.Ordinal);
        static readonly float[] _atrasos = { 0.35f, 1.5f, 4.0f, 7.5f };

        static Shader _shaderVidroReflexivo;
        static Texture _cubeVidroReflexivo;
        static Shader _shaderChuva;

        // Materiais/texturas protegidos apenas para o ônibus atual — liberados ao trocar de veículo
        // para não vazar memória entre ônibus diferentes.
        static int _geracaoProtegida = -1;
        static readonly List<UnityEngine.Object> _protegidosDoOnibus = new();
        static readonly HashSet<IntPtr> _ptrsProtegidosDoOnibus = new();

        static int _passo = -1;
        static float _proximoEm;

        internal static void Iniciar()
        {
            Sdk.VeiculoTrocou += () =>
            {
                ProtegerCacheDoJogo();
                ProtegerVidrosDoVeiculoAtual();
                Agendar();
            };
            Sdk.CenaCarregou += _ =>
            {
                ProtegerCacheDoJogo();
                if (Veiculo.Existe)
                {
                    ProtegerVidrosDoVeiculoAtual();
                    Agendar();
                }
            };
        }

        internal static void Agendar()
        {
            ProtegerCacheDoJogo();
            _passo = 0;
            _proximoEm = Time.unscaledTime + _atrasos[0];
        }

        internal static void Quadro()
        {
            if (_passo < 0 || Time.unscaledTime < _proximoEm) return;

            ProtegerCacheDoJogo();
            if (Veiculo.Existe && Veiculo.Raiz != null && !Veiculo.Raiz.WasCollected)
            {
                GarantirShadersDoControle(MEPControlesBus.instance);
                VerificarVeiculo(Veiculo.Raiz);
            }

            _passo++;
            if (_passo < _atrasos.Length)
                _proximoEm = Time.unscaledTime + _atrasos[_passo];
            else
                _passo = -1;
        }

        static void ProtegerAntesDaLimpeza()
        {
            ProtegerCacheDoJogo();
            ProtegerVidrosDoVeiculoAtual();
        }

        internal static void ProtegerCacheDoJogo()
        {
            try
            {
                foreach (var nome in ShadersBase)
                    AcharShaderVivo(nome);

                var dic = DicCacheMods.instance;
                if (dic != null && !dic.WasCollected)
                {
                    ProtegerMaterialGlobal(dic.glassReflective, ehGlassReflective: true);
                    ProtegerMaterialGlobal(dic.matEspelhoEsq);
                    ProtegerMaterialGlobal(dic.matEspelhoDir);
                    ProtegerMaterialGlobal(dic.matEspelhoMeio);
                    ProtegerMaterialGlobal(dic.matCameraRe);
                    ProtegerShader(dic.shaderAdditive);
                    ProtegerShader(dic.shaderAdditiveDesktop);
                    ProtegerShader(dic.shaderAdditiveMobile);
                }

                ProtegerChuvaDoJogador();
            }
            catch { }
        }

        static void ProtegerChuvaDoJogador()
        {
            try
            {
                var chuva = UnityEngine.Object.FindObjectOfType<MepChuvaVidrosJogadorUltra>();
                if (chuva == null || chuva.WasCollected) return;

                var mat = chuva._mat;
                if (mat != null && !mat.WasCollected)
                {
                    mat.hideFlags |= HideFlags.DontUnloadUnusedAsset;
                    var sh = mat.shader;
                    if (Vivo(sh))
                    {
                        ProtegerShader(sh);
                        _shaderChuva = sh;
                    }
                    else
                    {
                        var substituto = Vivo(_shaderChuva)
                            ? _shaderChuva
                            : AcharShaderVivo("Legacy Shaders/Transparent/Diffuse", "Transparent/Diffuse");
                        if (substituto != null) mat.shader = substituto;
                    }
                }

                var texs = chuva._texture;
                if (texs != null)
                {
                    for (int i = 0; i < texs.Length; i++)
                    {
                        var t = texs[i];
                        if (t != null && !t.WasCollected)
                            t.hideFlags |= HideFlags.DontUnloadUnusedAsset;
                    }
                }
            }
            catch { }
        }

        static void LimparProtegidosDoOnibusAnterior()
        {
            for (int i = 0; i < _protegidosDoOnibus.Count; i++)
            {
                try
                {
                    var obj = _protegidosDoOnibus[i];
                    if (obj != null && !obj.WasCollected)
                        obj.hideFlags &= ~HideFlags.DontUnloadUnusedAsset;
                }
                catch { }
            }
            _protegidosDoOnibus.Clear();
            _ptrsProtegidosDoOnibus.Clear();
        }

        static void ProtegerObjetoDoOnibus(UnityEngine.Object obj)
        {
            if (obj == null || obj.WasCollected) return;
            if ((obj.hideFlags & HideFlags.DontUnloadUnusedAsset) != 0) return;
            if (!_ptrsProtegidosDoOnibus.Add(obj.Pointer)) return;
            obj.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            _protegidosDoOnibus.Add(obj);
        }

        static void ProtegerVidrosDoVeiculoAtual()
        {
            try
            {
                if (!Veiculo.Existe || Veiculo.Raiz == null || Veiculo.Raiz.WasCollected)
                {
                    if (_protegidosDoOnibus.Count > 0)
                    {
                        LimparProtegidosDoOnibusAnterior();
                        _geracaoProtegida = -1;
                    }
                    return;
                }

                if (_geracaoProtegida != Veiculo.Geracao)
                {
                    LimparProtegidosDoOnibusAnterior();
                    _geracaoProtegida = Veiculo.Geracao;
                }

                var vistos = new HashSet<IntPtr>();
                foreach (var r in Veiculo.Raiz.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null || r.WasCollected) continue;
                    var mats = r.sharedMaterials;
                    if (mats == null || mats.Length == 0) continue;
                    bool objVidro = PareceVidro(r.name);

                    for (int i = 0; i < mats.Length; i++)
                    {
                        var m = mats[i];
                        if (m == null || m.WasCollected || !vistos.Add(m.Pointer)) continue;

                        var sh = m.shader;
                        if (Vivo(sh)) ProtegerShader(sh);

                        bool ehVidro = objVidro || PareceVidro(m.name) || m.renderQueue >= 2500;
                        if (!ehVidro) continue;

                        ProtegerObjetoDoOnibus(m);
                        if (m.HasProperty("_Cube"))
                        {
                            var cube = m.GetTexture("_Cube");
                            if (cube != null && !cube.WasCollected)
                            {
                                ProtegerObjetoDoOnibus(cube);
                                if (_cubeVidroReflexivo == null || _cubeVidroReflexivo.WasCollected)
                                {
                                    cube.hideFlags |= HideFlags.DontUnloadUnusedAsset;
                                    _cubeVidroReflexivo = cube;
                                }
                            }
                        }
                        if (m.HasProperty("_MainTex"))
                        {
                            var tex = m.GetTexture("_MainTex");
                            if (tex != null && !tex.WasCollected)
                                ProtegerObjetoDoOnibus(tex);
                        }
                    }
                }
            }
            catch { }
        }

        static void ProtegerShader(Shader s)
        {
            if (s != null && !s.WasCollected)
                s.hideFlags |= HideFlags.DontUnloadUnusedAsset;
        }

        static void ProtegerMaterialGlobal(Material m, bool ehGlassReflective = false)
        {
            if (m == null || m.WasCollected) return;
            m.hideFlags |= HideFlags.DontUnloadUnusedAsset;
            var sh = m.shader;
            if (Vivo(sh))
            {
                ProtegerShader(sh);
                if (ehGlassReflective) _shaderVidroReflexivo = sh;
            }
            else if (ehGlassReflective && Vivo(_shaderVidroReflexivo))
            {
                m.shader = _shaderVidroReflexivo;
            }

            try
            {
                if (m.HasProperty("_Cube"))
                {
                    var cube = m.GetTexture("_Cube");
                    if (cube != null && !cube.WasCollected)
                    {
                        cube.hideFlags |= HideFlags.DontUnloadUnusedAsset;
                        if (ehGlassReflective) _cubeVidroReflexivo = cube;
                    }
                    else if (ehGlassReflective && _cubeVidroReflexivo != null && !_cubeVidroReflexivo.WasCollected)
                    {
                        m.SetTexture("_Cube", _cubeVidroReflexivo);
                    }
                }
                if (m.HasProperty("_MainTex"))
                {
                    var tex = m.GetTexture("_MainTex");
                    if (tex != null && !tex.WasCollected) tex.hideFlags |= HideFlags.DontUnloadUnusedAsset;
                }
            }
            catch { }
        }

        internal static Shader AcharShaderVivo(params string[] nomes)
        {
            foreach (var nome in nomes)
            {
                if (string.IsNullOrEmpty(nome)) continue;
                if (_cache.TryGetValue(nome, out var cached) && Vivo(cached)) return cached;
                _cache.Remove(nome);

                Shader s = null;
                try { s = Shader.Find(nome); } catch { }
                if (!Vivo(s))
                {
                    try
                    {
                        foreach (var cand in Resources.FindObjectsOfTypeAll<Shader>())
                        {
                            if (Vivo(cand) && string.Equals(cand.name, nome, StringComparison.Ordinal))
                            {
                                s = cand;
                                break;
                            }
                        }
                    }
                    catch { }
                }
                if (Vivo(s))
                {
                    s.hideFlags |= HideFlags.DontUnloadUnusedAsset;
                    _cache[nome] = s;
                    return s;
                }
            }
            return null;
        }

        static bool Vivo(Shader s) =>
            s != null && !s.WasCollected && s.isSupported && !string.Equals(s.name, "Hidden/InternalErrorShader", StringComparison.Ordinal);

        static void GarantirShadersDoControle(MEPControlesBus ctrl)
        {
            if (ctrl == null || ctrl.WasCollected) return;
            try
            {
                if (!Vivo(ctrl.shaderDiffuse))
                    ctrl.shaderDiffuse = AcharShaderVivo("Legacy Shaders/Diffuse", "Diffuse", "Standard");
                if (!Vivo(ctrl.shaderTransparentDiffuse))
                    ctrl.shaderTransparentDiffuse = AcharShaderVivo("Legacy Shaders/Transparent/Diffuse", "Transparent/Diffuse", "Standard");
                if (!Vivo(ctrl.shaderStandard))
                    ctrl.shaderStandard = AcharShaderVivo("Standard", "Legacy Shaders/Diffuse", "Diffuse");
                if (!Vivo(ctrl.shaderEmissive))
                    ctrl.shaderEmissive = AcharShaderVivo("Legacy Shaders/Self-Illumin/Diffuse", "Self-Illumin/Diffuse", "Standard");
                if (!Vivo(ctrl.shaderAdditive))
                    ctrl.shaderAdditive = AcharShaderVivo("Mobile/Particles/Additive", "Particles/Additive", "Legacy Shaders/Transparent/Diffuse");
                if (!Vivo(ctrl.shaderVertexLit))
                    ctrl.shaderVertexLit = AcharShaderVivo("Legacy Shaders/VertexLit", "VertexLit", "Legacy Shaders/Diffuse", "Diffuse");

                var luz = ctrl.scriptLuzBusao;
                if (luz != null && !luz.WasCollected)
                    GarantirShadersLuzes(luz);
            }
            catch { }
        }

        static void GarantirShadersLuzes(MepControlesLuzesBusao luz)
        {
            if (luz == null || luz.WasCollected) return;
            try
            {
                if (!Vivo(luz.shaderDiffuse))
                    luz.shaderDiffuse = AcharShaderVivo("Legacy Shaders/Diffuse", "Diffuse", "Standard");
                if (!Vivo(luz.shaderTransparentDiffuse))
                    luz.shaderTransparentDiffuse = AcharShaderVivo("Legacy Shaders/Transparent/Diffuse", "Transparent/Diffuse", "Standard");
                if (!Vivo(luz.shaderStandard))
                    luz.shaderStandard = AcharShaderVivo("Standard", "Legacy Shaders/Diffuse", "Diffuse");
                if (!Vivo(luz.shaderEmissive))
                    luz.shaderEmissive = AcharShaderVivo("Legacy Shaders/Self-Illumin/Diffuse", "Self-Illumin/Diffuse", "Standard");
                if (!Vivo(luz.shaderAdditive))
                    luz.shaderAdditive = AcharShaderVivo("Mobile/Particles/Additive", "Particles/Additive", "Legacy Shaders/Transparent/Diffuse");
                if (!Vivo(luz.shaderVertexLit))
                    luz.shaderVertexLit = AcharShaderVivo("Legacy Shaders/VertexLit", "VertexLit", "Legacy Shaders/Diffuse", "Diffuse");
                if (!Vivo(luz.shaderEncaralhado))
                    luz.shaderEncaralhado = AcharShaderVivo("Piglet/MetallicRoughnessOpaque", "Standard");
            }
            catch { }
        }

        static int DesativarVidrosDeChuvaSemChuva()
        {
            int corrigidos = 0;
            try
            {
                if (MepMobileControls.TahChovendo) return 0;
                var ctrl = MEPControlesBus.instance;
                if (ctrl == null || ctrl.WasCollected) return 0;

                corrigidos += DesativarRenderers(ctrl.vidroChuvaSmpMolhadaZTWN);
                corrigidos += DesativarRenderers(ctrl.vidroChuvaLimpoZTWC);
                corrigidos += DesativarRenderers(ctrl.vidroChuvaLimpoZTWC2);
            }
            catch { }
            return corrigidos;
        }

        static int DesativarRenderers(MeshRenderer[] arr)
        {
            if (arr == null) return 0;
            int n = 0;
            for (int i = 0; i < arr.Length; i++)
            {
                var r = arr[i];
                if (r != null && !r.WasCollected && r.enabled)
                {
                    r.enabled = false;
                    n++;
                }
            }
            return n;
        }

        static Texture ObterCubemapFallback()
        {
            if (_cubeVidroReflexivo != null && !_cubeVidroReflexivo.WasCollected)
                return _cubeVidroReflexivo;
            try
            {
                var dic = DicCacheMods.instance;
                if (dic != null && !dic.WasCollected && dic.glassReflective != null && !dic.glassReflective.WasCollected
                    && dic.glassReflective.HasProperty("_Cube"))
                {
                    var c = dic.glassReflective.GetTexture("_Cube");
                    if (c != null && !c.WasCollected)
                    {
                        c.hideFlags |= HideFlags.DontUnloadUnusedAsset;
                        _cubeVidroReflexivo = c;
                        return c;
                    }
                }
            }
            catch { }
            try
            {
                var custom = RenderSettings.customReflection;
                if (custom != null && !custom.WasCollected) return custom;
            }
            catch { }
            return null;
        }

        static void VerificarVeiculo(Transform raiz)
        {
            int roxos = 0, pretos = 0;
            int chuvaTravada = DesativarVidrosDeChuvaSemChuva();
            Shader transparent = null;
            Shader opaco = null;
            var vistos = new HashSet<IntPtr>();

            if (_geracaoProtegida != Veiculo.Geracao)
            {
                LimparProtegidosDoOnibusAnterior();
                _geracaoProtegida = Veiculo.Geracao;
            }

            foreach (var r in raiz.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || r.WasCollected) continue;
                var mats = r.sharedMaterials;
                if (mats == null || mats.Length == 0) continue;
                string nomeObj = r.name ?? "";
                bool objVidro = PareceVidro(nomeObj);

                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats[i];
                    if (m == null || m.WasCollected || !vistos.Add(m.Pointer)) continue;
                    string nomeMat = m.name ?? "";
                    bool nomeVidro = objVidro || PareceVidro(nomeMat);
                    bool ehVidro = nomeVidro || m.renderQueue >= 2500;
                    var sh = m.shader;

                    // Caso 1: shader nulo, descarregado ou de erro (vidro/peça roxa magenta).
                    if (!Vivo(sh))
                    {
                        Shader substituto = null;
                        if (ehVidro && m.HasProperty("_ReflectColor") && Vivo(_shaderVidroReflexivo) && ObterCubemapFallback() != null)
                        {
                            substituto = _shaderVidroReflexivo;
                            m.shader = substituto;
                            if (m.HasProperty("_Cube")) m.SetTexture("_Cube", ObterCubemapFallback());
                            ProtegerObjetoDoOnibus(m);
                            roxos++;
                            continue;
                        }

                        substituto = ehVidro
                            ? (transparent ??= AcharShaderVivo("Legacy Shaders/Transparent/Diffuse", "Transparent/Diffuse", "Standard"))
                            : (opaco ??= AcharShaderVivo("Standard", "Legacy Shaders/Diffuse", "Diffuse"));
                        if (substituto != null)
                        {
                            m.shader = substituto;
                            if (ehVidro) AjustarCorVidro(m);
                            if (ehVidro) ProtegerObjetoDoOnibus(m);
                            roxos++;
                        }
                        continue;
                    }

                    string shName = sh.name ?? "";
                    // Não interfere em shaders PBR do PBSLoaderCommonExtra (eles têm sua própria recuperação).
                    if (shName.StartsWith("Extra/", StringComparison.OrdinalIgnoreCase)) continue;

                    ProtegerShader(sh);
                    if (ehVidro) ProtegerObjetoDoOnibus(m);

                    // Caso 2: vidro/para-brisa reflexivo (_glass001_ / Glass Reflective / Reflective) cujo
                    // cubemap (_Cube) foi descarregado, deixando o para-brisa frontal totalmente preto.
                    bool pareceReflexivo = shName.IndexOf("Glass", StringComparison.OrdinalIgnoreCase) >= 0
                        || shName.IndexOf("Reflect", StringComparison.OrdinalIgnoreCase) >= 0
                        || (m.HasProperty("_Cube") && m.HasProperty("_ReflectColor"));
                    if (ehVidro && pareceReflexivo && m.HasProperty("_Cube"))
                    {
                        var cube = m.GetTexture("_Cube");
                        if (cube == null || cube.WasCollected)
                        {
                            var fallbackCube = ObterCubemapFallback();
                            if (fallbackCube != null)
                            {
                                m.SetTexture("_Cube", fallbackCube);
                                pretos++;
                            }
                            else
                            {
                                transparent ??= AcharShaderVivo("Legacy Shaders/Transparent/Diffuse", "Transparent/Diffuse");
                                if (transparent != null)
                                {
                                    m.shader = transparent;
                                    AjustarCorVidro(m);
                                    pretos++;
                                }
                            }
                        }
                        else
                        {
                            ProtegerObjetoDoOnibus(cube);
                        }
                    }

                    // Caso 3: para-brisa/vidro explícito sem textura e com cor opaca preta (alfa travado em 1).
                    if (nomeVidro && m.HasProperty("_Color") && m.HasProperty("_MainTex"))
                    {
                        var tex = m.GetTexture("_MainTex");
                        if (tex != null && !tex.WasCollected)
                        {
                            ProtegerObjetoDoOnibus(tex);
                        }
                        else
                        {
                            var c = m.color;
                            if (c.r < 0.05f && c.g < 0.05f && c.b < 0.05f && c.a >= 0.90f)
                            {
                                bool ehStandard = string.Equals(shName, "Standard", StringComparison.Ordinal);
                                if (ehStandard || shName.IndexOf("Transparent", StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    if (ehStandard)
                                    {
                                        transparent ??= AcharShaderVivo("Legacy Shaders/Transparent/Diffuse", "Transparent/Diffuse");
                                        if (transparent != null) m.shader = transparent;
                                    }
                                    m.color = new Color(0.12f, 0.16f, 0.20f, 0.22f);
                                    if (m.renderQueue < 3000) m.renderQueue = 3000;
                                    pretos++;
                                }
                            }
                        }
                    }
                }
            }

            if (roxos > 0 || pretos > 0 || chuvaTravada > 0)
                MelonLogger.Msg($"[ReparoVidros] recuperados {roxos} sem shader, {pretos} vidro(s)/para-brisa(s) pretos e {chuvaTravada} camada(s) de chuva travadas");
        }

        static void AjustarCorVidro(Material m)
        {
            if (!m.HasProperty("_Color")) return;
            var c = m.color;
            bool semTex = !m.HasProperty("_MainTex") || m.GetTexture("_MainTex") == null;
            if (semTex && c.a > 0.75f)
                m.color = new Color(0.12f, 0.16f, 0.20f, 0.22f);
            if (m.renderQueue < 3000) m.renderQueue = 3000;
        }

        static bool PareceVidro(string nome)
        {
            if (string.IsNullOrEmpty(nome)) return false;
            return nome.IndexOf("vidro", StringComparison.OrdinalIgnoreCase) >= 0
                || nome.IndexOf("glass", StringComparison.OrdinalIgnoreCase) >= 0
                || nome.IndexOf("parabrisa", StringComparison.OrdinalIgnoreCase) >= 0
                || nome.IndexOf("para-brisa", StringComparison.OrdinalIgnoreCase) >= 0
                || nome.IndexOf("windshield", StringComparison.OrdinalIgnoreCase) >= 0
                || nome.IndexOf("_transparent", StringComparison.OrdinalIgnoreCase) >= 0
                || nome.IndexOf("window", StringComparison.OrdinalIgnoreCase) >= 0
                || nome.IndexOf("chuva", StringComparison.OrdinalIgnoreCase) >= 0
                || nome.IndexOf("ztwn", StringComparison.OrdinalIgnoreCase) >= 0
                || nome.IndexOf("ztwc", StringComparison.OrdinalIgnoreCase) >= 0
                || nome.IndexOf("ztr", StringComparison.OrdinalIgnoreCase) >= 0
                || nome.IndexOf("_wet", StringComparison.OrdinalIgnoreCase) >= 0
                || nome.IndexOf("wetorclear", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Garante que CarregaModBusV1 nunca fique com shaders nulos depois de Resources.UnloadUnusedAssets() na troca de rota.
        [HarmonyPatch(typeof(CarregaModBusV1), nameof(CarregaModBusV1.Awake))]
        static class PatchCarregaModBusV1Awake
        {
            static void Postfix(CarregaModBusV1 __instance)
            {
                if (__instance == null || __instance.WasCollected) return;
                ProtegerCacheDoJogo();
                if (!Vivo(__instance.shaderDiffuse))
                    __instance.shaderDiffuse = AcharShaderVivo("Legacy Shaders/Diffuse", "Diffuse", "Standard");
                if (!Vivo(__instance.shaderTransparentDiffuse))
                    __instance.shaderTransparentDiffuse = AcharShaderVivo("Legacy Shaders/Transparent/Diffuse", "Transparent/Diffuse", "Standard");
                if (!Vivo(__instance.shaderStandard))
                    __instance.shaderStandard = AcharShaderVivo("Standard", "Legacy Shaders/Diffuse", "Diffuse");
                if (!Vivo(__instance.shaderEmissive))
                    __instance.shaderEmissive = AcharShaderVivo("Legacy Shaders/Self-Illumin/Diffuse", "Self-Illumin/Diffuse", "Standard");
                if (!Vivo(__instance.shaderAdditive))
                    __instance.shaderAdditive = AcharShaderVivo("Mobile/Particles/Additive", "Particles/Additive", "Legacy Shaders/Transparent/Diffuse");
            }
        }

        [HarmonyPatch(typeof(CarregaModBusV1Nativo), nameof(CarregaModBusV1Nativo.Awake))]
        static class PatchCarregaModBusV1NativoAwake
        {
            static void Postfix(CarregaModBusV1Nativo __instance)
            {
                if (__instance == null || __instance.WasCollected) return;
                ProtegerCacheDoJogo();
                if (!Vivo(__instance.shaderDiffuse))
                    __instance.shaderDiffuse = AcharShaderVivo("Legacy Shaders/Diffuse", "Diffuse", "Standard");
                if (!Vivo(__instance.shaderTransparentDiffuse))
                    __instance.shaderTransparentDiffuse = AcharShaderVivo("Legacy Shaders/Transparent/Diffuse", "Transparent/Diffuse", "Standard");
                if (!Vivo(__instance.shaderStandard))
                    __instance.shaderStandard = AcharShaderVivo("Standard", "Legacy Shaders/Diffuse", "Diffuse");
                if (!Vivo(__instance.shaderEmissive))
                    __instance.shaderEmissive = AcharShaderVivo("Legacy Shaders/Self-Illumin/Diffuse", "Self-Illumin/Diffuse", "Standard");
                if (!Vivo(__instance.shaderAdditive))
                    __instance.shaderAdditive = AcharShaderVivo("Mobile/Particles/Additive", "Particles/Additive", "Legacy Shaders/Transparent/Diffuse");
            }
        }

        [HarmonyPatch(typeof(MEPControlesBus), nameof(MEPControlesBus.Awake))]
        static class PatchMEPControlesBusAwake
        {
            static void Postfix(MEPControlesBus __instance)
            {
                ProtegerCacheDoJogo();
                GarantirShadersDoControle(__instance);
            }
        }

        [HarmonyPatch(typeof(MEPControlesBus), nameof(MEPControlesBus.AjeitaShadersVertexLit))]
        static class PatchMEPControlesBusAjeitaShaders
        {
            static void Prefix(MEPControlesBus __instance)
            {
                ProtegerCacheDoJogo();
                GarantirShadersDoControle(__instance);
            }
        }

        [HarmonyPatch(typeof(MepControlesLuzesBusao), nameof(MepControlesLuzesBusao.Awake))]
        static class PatchMepControlesLuzesBusaoAwake
        {
            static void Postfix(MepControlesLuzesBusao __instance)
            {
                ProtegerCacheDoJogo();
                GarantirShadersLuzes(__instance);
            }
        }

        // Troca de rota dentro da partida: protege os vidros antes do SetActive(false)+UnloadUnusedAssets
        // e agenda verificações depois que o mapa contínuo terminar de recarregar os tiles.
        [HarmonyPatch(typeof(MepMobileControls), nameof(MepMobileControls.ConfiguraNovaLinha))]
        static class PatchConfiguraNovaLinha
        {
            static void Prefix() => ProtegerAntesDaLimpeza();
            static void Postfix() => Agendar();
        }

        // DestroyLetreiros roda Resources.UnloadUnusedAssets() em toda troca de itinerário/rota.
        [HarmonyPatch(typeof(TrocaItinerario), nameof(TrocaItinerario.DestroyLetreiros))]
        static class PatchDestroyLetreiros
        {
            static void Prefix() => ProtegerAntesDaLimpeza();
            static void Postfix() => Agendar();
        }

        // ClearCache limpa o cache de mods e chama Resources.UnloadUnusedAssets() na troca de linha.
        [HarmonyPatch(typeof(DicCacheMods), nameof(DicCacheMods.ClearCache))]
        static class PatchDicCacheModsClearCache
        {
            static void Prefix() => ProtegerAntesDaLimpeza();
        }
    }
}
