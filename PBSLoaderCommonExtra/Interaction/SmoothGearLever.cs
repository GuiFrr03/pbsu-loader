using System;
using System.Collections.Generic;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using Il2CppMep;
using MelonLoader;
using PBSLoaderCommonUtils;
using PBSLoaderCommonUtils.Veiculos;
using UnityEngine;

namespace PBSLoaderCommonExtra.Interaction;

/// <summary>
/// Faz transição suave (padrão H: marcha atual -> neutro -> nova marcha, estilo OMSI) entre as próprias
/// malhas 3D de marcha do mod (cambioAGBN / cambioAGB1..6 / cambioAGBR).
/// Identifica cada peça da alavanca pelo deslocamento real entre as marchas engatadas (1..6 e R), separando
/// automaticamente alavanca (incluindo múltiplas peças/coifa) de indicadores no painel e pedais de embreagem
/// que também usem as tags _manualgear_.
/// </summary>
internal sealed class SmoothGearLever
{
    static SmoothGearLever? _active;

    // Deslocamento mínimo entre marchas engatadas (1..6, R) para uma malha ser considerada peça da alavanca
    // (indicadores de marcha no painel e pedais de embreagem ficam na mesma posição entre 1..6).
    const float MinLeverDisplacement = 0.015f;
    const float SetupGiveUpSeconds = 15f;

    readonly MelonLogger.Instance _log;
    readonly MelonPreferences_Entry<bool> _enabled;

    MEPControlesBus? _bus;
    bool _ready;
    bool _attempted;
    bool _morphMode;
    float _firstSetupAttempt = -1f;

    // Modo morph (suporta 1 ou mais peças/materiais da alavanca simultaneamente)
    readonly List<MorphPart> _morphParts = new();
    readonly List<MeshRenderer> _hiddenOtherGearRenderers = new();

    // Modo fallback (rotação em torno do pivô durante a transição + malha original ao assentar)
    Vector3 _pivotBusLocal;
    readonly List<NeutralPart> _neutralParts = new();
    readonly Dictionary<int, List<MeshRenderer>> _gearLeverRenderers = new();
    readonly Dictionary<int, Quaternion> _gearRotations = new();

    int _lastTargetGear;
    float _pendingNeutralSince = -1f;
    Quaternion _currentRot = Quaternion.identity;
    Quaternion _fromRot = Quaternion.identity;
    Quaternion _toRot = Quaternion.identity;
    Quaternion? _queuedRot;
    float _t = 1f;
    float _duration = 0.14f;

    sealed class MorphPart
    {
        public readonly MeshRenderer Renderer;
        public readonly MeshFilter Filter;
        public readonly Mesh OrigMesh;
        public readonly Mesh CloneMesh;
        public readonly Il2CppStructArray<Vector3> WorkVerts;
        public readonly Dictionary<int, Vector3[]> GearVerts;
        public readonly int MaxGear;
        public Vector3[]? FromVerts;
        public Vector3[]? ToVerts;
        public Vector3[]? QueuedVerts;

        public MorphPart(MeshRenderer renderer, MeshFilter filter, Mesh origMesh, Mesh cloneMesh, Il2CppStructArray<Vector3> workVerts, Dictionary<int, Vector3[]> gearVerts)
        {
            Renderer = renderer;
            Filter = filter;
            OrigMesh = origMesh;
            CloneMesh = cloneMesh;
            WorkVerts = workVerts;
            GearVerts = gearVerts;
            int max = 0;
            foreach (int g in gearVerts.Keys) if (g > max) max = g;
            MaxGear = max;
        }

        public Vector3[]? VertsFor(int gear)
        {
            if (GearVerts.TryGetValue(gear, out var v)) return v;
            if (gear > MaxGear && MaxGear > 0 && GearVerts.TryGetValue(MaxGear, out var m)) return m;
            return GearVerts.TryGetValue(0, out var n) ? n : null;
        }
    }

    readonly struct NeutralPart
    {
        public readonly MeshRenderer Renderer;
        public readonly Transform Transform;
        public readonly Vector3 OrigPosInBus;
        public readonly Quaternion OrigRotInBus;

        public NeutralPart(MeshRenderer renderer, Transform transform, Vector3 origPosInBus, Quaternion origRotInBus)
        {
            Renderer = renderer;
            Transform = transform;
            OrigPosInBus = origPosInBus;
            OrigRotInBus = origRotInBus;
        }
    }

    internal SmoothGearLever(string modName, MelonLogger.Instance log)
    {
        _log = log;
        _active = this;
        var cat = MelonPreferences.CreateCategory(modName, "Fase Extra");
        _enabled = cat.CreateEntry("AlavancaMarchaSuave", true, "Alavanca de marcha suave (estilo OMSI)",
            "Faz transição suave em padrão H entre as malhas da alavanca de câmbio manual.");
    }

    internal void OnVehicleChanged()
    {
        RestoreIfNeeded();
        ResetState();
    }

    internal void Tick()
    {
        if (!_enabled.Value)
        {
            if (_ready) { RestoreIfNeeded(); ResetState(); }
            return;
        }

        if (!Veiculo.Existe)
        {
            if (_ready || _attempted) { RestoreIfNeeded(); ResetState(); }
            return;
        }

        var bus = Avancado.Controles;
        if (bus == null || bus.WasCollected)
        {
            if (_ready || _attempted) { RestoreIfNeeded(); ResetState(); }
            return;
        }

        if (_bus == null || _bus.WasCollected || _bus.Pointer != bus.Pointer)
        {
            RestoreIfNeeded();
            ResetState();
            _bus = bus;
        }

        if (!_ready)
        {
            if (_attempted) return;
            TrySetup(bus);
            if (!_ready) return;
        }

        if (!bus.ehCambioManual || bus.ehSoAutomatico || !bus.animarCambioManual) return;

        int gear = ResolveTargetGear(bus);
        if (gear != _lastTargetGear)
        {
            StartTransition(_lastTargetGear, gear);
            _lastTargetGear = gear;
        }

        AdvanceAnimation(Time.deltaTime);
        ApplyCurrentVisibilityAndPose(bus);
    }

    // Chamado logo após MEPControlesBus.AtualizaCambioManual para impedir que o jogo pisque a malha antiga.
    void OnGameUpdatedManualGear(MEPControlesBus bus)
    {
        if (!_ready || !_enabled.Value || _bus == null || _bus.WasCollected || bus.Pointer != _bus.Pointer) return;
        int gear = ResolveTargetGear(bus);
        if (gear != _lastTargetGear)
        {
            StartTransition(_lastTargetGear, gear);
            _lastTargetGear = gear;
        }
        ApplyCurrentVisibilityAndPose(bus);
    }

    int ResolveTargetGear(MEPControlesBus bus)
    {
        int actual = CurrentGear(bus);
        int desired = bus.busMarchaManual_DESEJADAviaInput;
        bool shifting = Veiculo.Cambio.Trocando || bus.tahTrocandoDeMarcha;

        // Durante a troca de marcha (ex.: 1 -> 2), o VPP passa momentaneamente por 0 (neutro).
        // Se estiver trocando e o input já aponta para a nova marcha engatada, usamos ela direto.
        if (shifting && desired != 0 && actual == 0)
        {
            _pendingNeutralSince = -1f;
            return desired;
        }

        if (actual != 0)
        {
            _pendingNeutralSince = -1f;
            return actual;
        }

        // actual == 0: se veio de uma marcha engatada, segura brevemente (Time.time para respeitar pausa)
        // enquanto o câmbio está trocando para permitir 1<->2 e 5<->6 irem direto sem puxar pro neutro.
        if (_lastTargetGear != 0)
        {
            float now = Time.time;
            if (_pendingNeutralSince < 0f) _pendingNeutralSince = now;
            float espera = shifting ? 0.45f : 0.08f;
            if (now - _pendingNeutralSince < espera) return _lastTargetGear;
        }

        return 0;
    }

    static int CurrentGear(MEPControlesBus bus)
    {
        int g = Veiculo.Cambio.Marcha;
        if (g == 0 && bus.busMarchaManual != 0) g = bus.busMarchaManual;
        return g;
    }

    void ApplyCurrentVisibilityAndPose(MEPControlesBus bus)
    {
        if (_morphMode) ApplyMorphVisibility(bus);
        else ApplyRotationPose(bus);
    }

    void TrySetup(MEPControlesBus bus)
    {
        if (!bus.ehCambioManual || bus.ehSoAutomatico || !bus.animarCambioManual)
        {
            _attempted = true;
            return;
        }

        var neutralArr = bus.cambioAGBN;
        if (neutralArr == null || neutralArr.Length == 0)
        {
            _attempted = true;
            return;
        }

        float now = Time.unscaledTime;
        if (_firstSetupAttempt < 0f) _firstSetupAttempt = now;
        bool timedOut = now - _firstSetupAttempt >= SetupGiveUpSeconds;

        var busTf = bus.transform;
        var allGearArrays = new (int gear, Il2CppReferenceArray<MeshRenderer>? arr)[]
        {
            (-1, bus.cambioAGBR),
            (1, bus.cambioAGB1),
            (2, bus.cambioAGB2),
            (3, bus.cambioAGB3),
            (4, bus.cambioAGB4),
            (5, bus.cambioAGB5),
            (6, bus.cambioAGB6),
        };

        // Aguarda carregamento de cambioAGBN e pelo menos 2 outras marchas (ou timeout de 15 s).
        bool neutralLoaded = false;
        for (int i = 0; i < neutralArr.Length; i++)
        {
            var r = neutralArr[i];
            if (r != null && !r.WasCollected && TryComputeRendererBounds(busTf, r, out _)) { neutralLoaded = true; break; }
        }
        int loadedOtherGears = 0;
        for (int g = 0; g < allGearArrays.Length; g++)
        {
            var arr = allGearArrays[g].arr;
            if (arr == null) continue;
            for (int i = 0; i < arr.Length; i++)
            {
                var r = arr[i];
                if (r != null && !r.WasCollected && TryComputeRendererBounds(busTf, r, out _)) { loadedOtherGears++; break; }
            }
        }
        if (!neutralLoaded || loadedOtherGears < 2)
        {
            if (timedOut) _attempted = true;
            return;
        }

        // 1. Modo morph exato por peça: avalia CADA MeshRenderer de cambioAGBN individualmente.
        if (TrySetupMorphByDisplacement(busTf, neutralArr, allGearArrays, out int preservedCount))
        {
            _lastTargetGear = CurrentGear(bus);
            _t = 1f;
            for (int i = 0; i < _morphParts.Count; i++)
            {
                var mp = _morphParts[i];
                var initVerts = mp.VertsFor(_lastTargetGear);
                mp.FromVerts = mp.ToVerts = initVerts;
                mp.QueuedVerts = null;
                if (initVerts != null)
                {
                    for (int k = 0; k < initVerts.Length; k++) mp.WorkVerts[k] = initVerts[k];
                    mp.CloneMesh.vertices = mp.WorkVerts;
                    mp.CloneMesh.RecalculateBounds();
                }
            }
            _morphMode = true;
            _ready = true;
            _attempted = true;
            _log.Msg($"[AlavancaSuave] modo morph ativado ({_morphParts.Count} peça(s), {preservedCount} peça(s) não-alavanca preservada(s))");
            return;
        }

        // 2. Fallback por rotação (quando a topologia difere entre marchas): encontra peças que se deslocam
        // entre as marchas engatadas usando caixas delimitadoras.
        if (TrySetupRotationFallback(busTf, neutralArr, allGearArrays, out int fallbackPreserved))
        {
            _lastTargetGear = CurrentGear(bus);
            _currentRot = _fromRot = _toRot = RotationFor(_lastTargetGear);
            _queuedRot = null;
            _t = 1f;
            _morphMode = false;
            _ready = true;
            _attempted = true;
            _log.Msg($"[AlavancaSuave] modo rotação ativado ({_neutralParts.Count} peça(s), {_gearRotations.Count - 1} marchas, {fallbackPreserved} preservada(s))");
            return;
        }

        _attempted = true;
    }

    bool TrySetupMorphByDisplacement(
        Transform busTf,
        Il2CppReferenceArray<MeshRenderer> neutralArr,
        (int gear, Il2CppReferenceArray<MeshRenderer>? arr)[] allGearArrays,
        out int preservedCount)
    {
        _morphParts.Clear();
        _hiddenOtherGearRenderers.Clear();
        preservedCount = 0;

        var createdClones = new List<(MeshFilter mf, Mesh orig, Mesh clone)>();
        var usedOtherRenderers = new HashSet<IntPtr>();

        try
        {
            for (int n = 0; n < neutralArr.Length; n++)
            {
                var nr = neutralArr[n];
                if (nr == null || nr.WasCollected) continue;
                if (!TryComputeRendererBounds(busTf, nr, out Bounds nBounds)) { preservedCount++; continue; }

                // Ignora objetos muito pequenos (dígitos no painel) ou muito largos (malha mesclada com painel).
                float maxDim = Mathf.Max(nBounds.size.x, Mathf.Max(nBounds.size.y, nBounds.size.z));
                if (maxDim < 0.08f || nBounds.size.x > 0.50f || nBounds.size.z > 0.50f)
                {
                    preservedCount++;
                    continue;
                }

                var mf = nr.GetComponent<MeshFilter>();
                if (mf == null || mf.WasCollected) { preservedCount++; continue; }
                var neutralMesh = mf.sharedMesh;
                if (neutralMesh == null || neutralMesh.WasCollected || !neutralMesh.isReadable) { preservedCount++; continue; }

                var nVertsRaw = neutralMesh.vertices;
                if (nVertsRaw == null || nVertsRaw.Length == 0) { preservedCount++; continue; }

                int count = nVertsRaw.Length;
                string? matName = nr.sharedMaterial != null && !nr.sharedMaterial.WasCollected ? nr.sharedMaterial.name : null;
                var nVerts = new Vector3[count];
                for (int i = 0; i < count; i++) nVerts[i] = nVertsRaw[i];

                Bounds searchRegion = nBounds;
                searchRegion.Expand(0.35f);

                Matrix4x4 worldToNeutralLocal = nr.transform.worldToLocalMatrix;
                var gearVerts = new Dictionary<int, Vector3[]> { [0] = nVerts };
                var matchedOthers = new List<MeshRenderer>();

                for (int g = 0; g < allGearArrays.Length; g++)
                {
                    var (gear, arr) = allGearArrays[g];
                    if (arr == null || arr.Length == 0) continue;

                    MeshRenderer? match = FindMatchingRendererInRegion(busTf, arr, searchRegion, nBounds.center, count, matName, usedOtherRenderers);
                    if (match == null) continue;

                    var gmf = match.GetComponent<MeshFilter>();
                    if (gmf == null || gmf.WasCollected) continue;
                    var gmesh = gmf.sharedMesh;
                    if (gmesh == null || gmesh.WasCollected || !gmesh.isReadable) continue;
                    var gVertsRaw = gmesh.vertices;
                    if (gVertsRaw == null || gVertsRaw.Length != count) continue;

                    Matrix4x4 toNeutralLocal = worldToNeutralLocal * match.transform.localToWorldMatrix;
                    var converted = new Vector3[count];
                    for (int i = 0; i < count; i++) converted[i] = toNeutralLocal.MultiplyPoint3x4(gVertsRaw[i]);

                    gearVerts[gear] = converted;
                    matchedOthers.Add(match);
                }

                // Checa se os vértices realmente se movem entre as marchas engatadas (1..6 e R).
                // Pedais de embreagem (idênticos em 1..6 e R) e indicadores de painel (< 1.5 cm) são descartados aqui.
                if (gearVerts.Count <= 2 || MaxEngagedGearDisplacement(nr.transform, gearVerts) < MinLeverDisplacement)
                {
                    preservedCount++;
                    continue;
                }

                var clone = UnityEngine.Object.Instantiate(neutralMesh);
                clone.name = neutralMesh.name + "_SmoothMorph";
                clone.MarkDynamic();
                createdClones.Add((mf, neutralMesh, clone));
                _morphParts.Add(new MorphPart(nr, mf, neutralMesh, clone, new Il2CppStructArray<Vector3>(count), gearVerts));

                for (int i = 0; i < matchedOthers.Count; i++)
                {
                    usedOtherRenderers.Add(matchedOthers[i].Pointer);
                    _hiddenOtherGearRenderers.Add(matchedOthers[i]);
                }
            }

            if (_morphParts.Count == 0) goto Fail;

            for (int i = 0; i < createdClones.Count; i++)
                createdClones[i].mf.sharedMesh = createdClones[i].clone;
            return true;
        }
        catch (Exception e)
        {
            _log.Warning($"[AlavancaSuave] falha no morph: {e.Message}");
        }

    Fail:
        for (int i = 0; i < createdClones.Count; i++)
        {
            if (createdClones[i].clone != null && !createdClones[i].clone.WasCollected)
                UnityEngine.Object.Destroy(createdClones[i].clone);
        }
        _morphParts.Clear();
        _hiddenOtherGearRenderers.Clear();
        return false;
    }

    static float MaxEngagedGearDisplacement(Transform neutralTf, Dictionary<int, Vector3[]> gearVerts)
    {
        Vector3[]? reference = null;
        float maxDistSq = 0f;
        Vector3 scale = neutralTf.lossyScale;

        foreach (var kv in gearVerts)
        {
            if (kv.Key == 0) continue; // compara somente marchas engatadas (-1, 1..6) entre si
            if (reference == null) { reference = kv.Value; continue; }

            var verts = kv.Value;
            int step = Mathf.Max(1, verts.Length / 64);
            for (int i = 0; i < verts.Length; i += step)
            {
                Vector3 d = verts[i] - reference[i];
                float dx = d.x * scale.x, dy = d.y * scale.y, dz = d.z * scale.z;
                float distSq = dx * dx + dy * dy + dz * dz;
                if (distSq > maxDistSq) maxDistSq = distSq;
            }
        }

        return Mathf.Sqrt(maxDistSq);
    }

    static MeshRenderer? FindMatchingRendererInRegion(
        Transform busTf,
        Il2CppReferenceArray<MeshRenderer> arr,
        Bounds region,
        Vector3 neutralCenter,
        int vertexCount,
        string? matName,
        HashSet<IntPtr> alreadyUsed)
    {
        MeshRenderer? bestMat = null;
        float bestMatDist = float.MaxValue;
        MeshRenderer? bestAny = null;
        float bestAnyDist = float.MaxValue;

        for (int i = 0; i < arr.Length; i++)
        {
            var r = arr[i];
            if (r == null || r.WasCollected || alreadyUsed.Contains(r.Pointer)) continue;
            var mf = r.GetComponent<MeshFilter>();
            if (mf == null || mf.WasCollected) continue;
            var mesh = mf.sharedMesh;
            if (mesh == null || mesh.WasCollected || mesh.vertexCount != vertexCount) continue;
            if (!TryComputeRendererBounds(busTf, r, out Bounds rb) || !region.Intersects(rb)) continue;

            float distSq = (rb.center - neutralCenter).sqrMagnitude;
            bool sameMat = !string.IsNullOrEmpty(matName) && r.sharedMaterial != null && !r.sharedMaterial.WasCollected && r.sharedMaterial.name == matName;
            if (sameMat)
            {
                if (distSq < bestMatDist) { bestMatDist = distSq; bestMat = r; }
            }
            else if (distSq < bestAnyDist)
            {
                bestAnyDist = distSq; bestAny = r;
            }
        }
        return bestMat ?? bestAny;
    }

    bool TrySetupRotationFallback(
        Transform busTf,
        Il2CppReferenceArray<MeshRenderer> neutralArr,
        (int gear, Il2CppReferenceArray<MeshRenderer>? arr)[] allGearArrays,
        out int preservedCount)
    {
        preservedCount = 0;

        // Procura em cambioAGBN o candidato cujas marchas engatadas (1..6, R) têm maior deslocamento de centro.
        MeshRenderer? bestAnchor = null;
        Bounds bestAnchorBounds = default;
        float bestSpread = 0f;

        var validNeutral = new List<(MeshRenderer r, Bounds b)>();
        for (int i = 0; i < neutralArr.Length; i++)
        {
            var r = neutralArr[i];
            if (r == null || r.WasCollected) continue;
            if (!TryComputeRendererBounds(busTf, r, out Bounds rb)) continue;
            validNeutral.Add((r, rb));

            float maxDim = Mathf.Max(rb.size.x, Mathf.Max(rb.size.y, rb.size.z));
            if (maxDim < 0.08f || rb.size.x > 0.50f || rb.size.z > 0.50f) continue;

            Bounds search = rb;
            search.Expand(0.35f);
            Vector3? refCenter = null;
            float spread = 0f;

            for (int g = 0; g < allGearArrays.Length; g++)
            {
                var arr = allGearArrays[g].arr;
                if (arr == null) continue;
                bool has = false;
                Bounds gb = default;
                for (int j = 0; j < arr.Length; j++)
                {
                    var gr = arr[j];
                    if (gr == null || gr.WasCollected) continue;
                    if (!TryComputeRendererBounds(busTf, gr, out Bounds grb) || !search.Intersects(grb)) continue;
                    if (!has) { gb = grb; has = true; }
                    else gb.Encapsulate(grb);
                }
                if (!has) continue;
                if (refCenter == null) refCenter = gb.center;
                else spread = Mathf.Max(spread, Vector3.Distance(gb.center, refCenter.Value));
            }

            if (spread > bestSpread)
            {
                bestSpread = spread;
                bestAnchor = r;
                bestAnchorBounds = rb;
            }
        }

        if (bestAnchor == null || bestSpread < MinLeverDisplacement) return false;

        Bounds neutralRegion = bestAnchorBounds;
        neutralRegion.Expand(0.20f);
        var neutralLeverRenderers = new List<MeshRenderer>();
        for (int i = 0; i < validNeutral.Count; i++)
        {
            if (neutralRegion.Intersects(validNeutral[i].b)) neutralLeverRenderers.Add(validNeutral[i].r);
            else preservedCount++;
        }

        Bounds gearSearchRegion = bestAnchorBounds;
        gearSearchRegion.Expand(0.35f);

        _gearLeverRenderers.Clear();
        _gearLeverRenderers[0] = neutralLeverRenderers;
        for (int g = 0; g < allGearArrays.Length; g++)
            CollectGearRenderers(busTf, allGearArrays[g].gear, allGearArrays[g].arr, gearSearchRegion);

        if (_gearLeverRenderers.Count <= 1) return false;
        if (!TryComputeLeverPivotAndKnob(busTf, neutralLeverRenderers, out _pivotBusLocal, out Vector3 neutralKnob)) return false;

        Vector3 neutralDir = neutralKnob - _pivotBusLocal;
        if (neutralDir.sqrMagnitude < 1e-4f) return false;
        neutralDir.Normalize();

        _gearRotations.Clear();
        _gearRotations[0] = Quaternion.identity;
        foreach (var kv in _gearLeverRenderers)
        {
            if (kv.Key == 0) continue;
            if (!TryComputeLeverPivotAndKnob(busTf, kv.Value, out _, out Vector3 knob)) continue;
            Vector3 dir = knob - _pivotBusLocal;
            if (dir.sqrMagnitude < 1e-4f) continue;
            _gearRotations[kv.Key] = Quaternion.FromToRotation(neutralDir, dir.normalized);
        }

        if (_gearRotations.Count <= 1) return false;

        _neutralParts.Clear();
        Quaternion invBusRot = Quaternion.Inverse(busTf.rotation);
        for (int i = 0; i < neutralLeverRenderers.Count; i++)
        {
            var r = neutralLeverRenderers[i];
            var tf = r.transform;
            _neutralParts.Add(new NeutralPart(r, tf, busTf.InverseTransformPoint(tf.position), invBusRot * tf.rotation));
        }

        return _neutralParts.Count > 0;
    }

    void CollectGearRenderers(Transform busTf, int gear, Il2CppReferenceArray<MeshRenderer>? arr, Bounds searchRegion)
    {
        if (arr == null || arr.Length == 0) return;
        var list = new List<MeshRenderer>();
        for (int i = 0; i < arr.Length; i++)
        {
            var r = arr[i];
            if (r == null || r.WasCollected) continue;
            if (!TryComputeRendererBounds(busTf, r, out Bounds rb)) continue;
            if (!searchRegion.Intersects(rb)) continue;
            list.Add(r);
        }
        if (list.Count > 0) _gearLeverRenderers[gear] = list;
    }

    static bool TryComputeRendererBounds(Transform busTf, MeshRenderer r, out Bounds result)
    {
        result = default;
        var mf = r.GetComponent<MeshFilter>();
        if (mf == null || mf.WasCollected) return false;
        var mesh = mf.sharedMesh;
        if (mesh == null || mesh.WasCollected) return false;

        Bounds mb = mesh.bounds;
        Matrix4x4 toBus = busTf.worldToLocalMatrix * r.transform.localToWorldMatrix;
        Vector3 c = mb.center;
        Vector3 e = mb.extents;

        bool first = true;
        for (int sx = -1; sx <= 1; sx += 2)
            for (int sy = -1; sy <= 1; sy += 2)
                for (int sz = -1; sz <= 1; sz += 2)
                {
                    Vector3 p = toBus.MultiplyPoint3x4(new Vector3(c.x + sx * e.x, c.y + sy * e.y, c.z + sz * e.z));
                    if (first) { result = new Bounds(p, Vector3.zero); first = false; }
                    else result.Encapsulate(p);
                }

        return !first;
    }

    static bool TryComputeLeverPivotAndKnob(Transform busTf, List<MeshRenderer> renderers, out Vector3 pivot, out Vector3 knob)
    {
        pivot = Vector3.zero;
        knob = Vector3.zero;

        Matrix4x4 worldToBus = busTf.worldToLocalMatrix;
        var points = new List<Vector3>();
        float minY = float.MaxValue, maxY = float.MinValue;

        for (int i = 0; i < renderers.Count; i++)
        {
            var r = renderers[i];
            var mf = r.GetComponent<MeshFilter>();
            if (mf == null || mf.WasCollected) continue;
            var mesh = mf.sharedMesh;
            if (mesh == null || mesh.WasCollected || !mesh.isReadable) continue;

            var verts = mesh.vertices;
            if (verts == null || verts.Length == 0) continue;
            Matrix4x4 toBus = worldToBus * r.transform.localToWorldMatrix;

            for (int v = 0; v < verts.Length; v++)
            {
                Vector3 p = toBus.MultiplyPoint3x4(verts[v]);
                points.Add(p);
                if (p.y < minY) minY = p.y;
                if (p.y > maxY) maxY = p.y;
            }
        }

        if (points.Count > 0 && maxY - minY > 0.03f)
        {
            float h = maxY - minY;
            float topCut = maxY - Mathf.Max(0.02f, h * 0.18f);
            float botCut = minY + Mathf.Max(0.02f, h * 0.15f);

            Vector3 topSum = Vector3.zero, botSum = Vector3.zero;
            int topCount = 0, botCount = 0;
            for (int i = 0; i < points.Count; i++)
            {
                Vector3 p = points[i];
                if (p.y >= topCut) { topSum += p; topCount++; }
                if (p.y <= botCut) { botSum += p; botCount++; }
            }

            if (topCount > 0 && botCount > 0)
            {
                knob = topSum / topCount;
                Vector3 bot = botSum / botCount;
                pivot = new Vector3(bot.x, minY, bot.z);
                return true;
            }
        }

        bool hasAny = false;
        Bounds combined = default;
        for (int i = 0; i < renderers.Count; i++)
        {
            if (!TryComputeRendererBounds(busTf, renderers[i], out Bounds rb)) continue;
            if (!hasAny) { combined = rb; hasAny = true; }
            else combined.Encapsulate(rb);
        }
        if (!hasAny) return false;

        pivot = new Vector3(combined.center.x, combined.min.y, combined.center.z);
        knob = new Vector3(combined.center.x, combined.max.y, combined.center.z);
        return true;
    }

    Quaternion RotationFor(int gear)
    {
        if (_gearRotations.TryGetValue(gear, out Quaternion q)) return q;
        int maxGear = 0;
        foreach (int g in _gearRotations.Keys) if (g > maxGear) maxGear = g;
        if (gear > maxGear && maxGear > 0 && _gearRotations.TryGetValue(maxGear, out Quaternion mq)) return mq;
        return Quaternion.identity;
    }

    // 1 <-> 2 e 5 <-> 6 vão direto no mesmo trilho sem passar pelo neutro;
    // 3 <-> 4, 4 <-> 5 e demais trocas entre marchas engatadas passam pelo neutro.
    static bool ShouldPassThroughNeutral(int fromGear, int toGear)
    {
        if (fromGear == 0 || toGear == 0) return false;
        if ((fromGear == 1 && toGear == 2) || (fromGear == 2 && toGear == 1)) return false;
        if ((fromGear == 5 && toGear == 6) || (fromGear == 6 && toGear == 5)) return false;
        return true;
    }

    void StartTransition(int fromGear, int toGear)
    {
        _t = 0f;
        bool hPattern = ShouldPassThroughNeutral(fromGear, toGear);

        if (_morphMode)
        {
            _duration = hPattern ? 0.11f : (toGear == 0 ? 0.12f : 0.16f);

            for (int i = 0; i < _morphParts.Count; i++)
            {
                var mp = _morphParts[i];
                var current = new Vector3[mp.WorkVerts.Length];
                for (int k = 0; k < current.Length; k++) current[k] = mp.WorkVerts[k];
                var neutral = mp.VertsFor(0);
                var target = mp.VertsFor(toGear);
                mp.FromVerts = current;

                if (hPattern && neutral != null)
                {
                    mp.ToVerts = neutral;
                    mp.QueuedVerts = target;
                }
                else
                {
                    mp.ToVerts = target;
                    mp.QueuedVerts = null;
                }
            }
            return;
        }

        Quaternion targetRot = RotationFor(toGear);
        _fromRot = _currentRot;

        if (hPattern)
        {
            _toRot = Quaternion.identity;
            _queuedRot = targetRot;
            _duration = 0.11f;
        }
        else
        {
            _toRot = targetRot;
            _queuedRot = null;
            _duration = toGear == 0 ? 0.12f : 0.16f;
        }
    }

    void AdvanceAnimation(float dt)
    {
        if (_t >= 1f || dt <= 0f) return;

        _t = Mathf.Min(1f, _t + dt / _duration);
        bool firstPhase = _morphMode
            ? (_morphParts.Count > 0 && _morphParts[0].QueuedVerts != null)
            : _queuedRot.HasValue;
        float ease = firstPhase
            ? _t * _t * (3f - 2f * _t)
            : 1f - (1f - _t) * (1f - _t) * (1f - _t);

        if (_morphMode)
        {
            bool anyQueued = false;
            for (int p = 0; p < _morphParts.Count; p++)
            {
                var mp = _morphParts[p];
                if (mp.FromVerts != null && mp.ToVerts != null && mp.CloneMesh != null && !mp.CloneMesh.WasCollected)
                {
                    for (int i = 0; i < mp.WorkVerts.Length; i++)
                        mp.WorkVerts[i] = Vector3.LerpUnclamped(mp.FromVerts[i], mp.ToVerts[i], ease);
                    mp.CloneMesh.vertices = mp.WorkVerts;
                    mp.CloneMesh.RecalculateBounds();
                }

                if (_t >= 1f && mp.QueuedVerts != null)
                {
                    mp.FromVerts = mp.ToVerts;
                    mp.ToVerts = mp.QueuedVerts;
                    mp.QueuedVerts = null;
                    anyQueued = true;
                }
            }

            if (anyQueued)
            {
                _t = 0f;
                _duration = 0.16f;
            }
            return;
        }

        _currentRot = Quaternion.Slerp(_fromRot, _toRot, ease);
        if (_t >= 1f && _queuedRot.HasValue)
        {
            _fromRot = _currentRot;
            _toRot = _queuedRot.Value;
            _queuedRot = null;
            _t = 0f;
            _duration = 0.16f;
        }
    }

    static void SetRendererVisible(MeshRenderer r, bool visible)
    {
        if (r == null || r.WasCollected) return;
        if (visible)
        {
            if (!r.gameObject.activeSelf) r.gameObject.SetActive(true);
            if (!r.enabled) r.enabled = true;
        }
        else
        {
            if (r.enabled) r.enabled = false;
        }
    }

    void ApplyMorphVisibility(MEPControlesBus bus)
    {
        for (int i = 0; i < _hiddenOtherGearRenderers.Count; i++)
            SetRendererVisible(_hiddenOtherGearRenderers[i], false);

        for (int i = 0; i < _morphParts.Count; i++)
            SetRendererVisible(_morphParts[i].Renderer, true);
    }

    void ApplyRotationPose(MEPControlesBus bus)
    {
        var busTf = bus.transform;
        bool settled = _t >= 1f && !_queuedRot.HasValue;
        bool showOriginalGear = settled && _lastTargetGear != 0 && _gearLeverRenderers.ContainsKey(_lastTargetGear);

        foreach (var kv in _gearLeverRenderers)
        {
            if (kv.Key == 0) continue;
            bool shouldShow = showOriginalGear && kv.Key == _lastTargetGear;
            var list = kv.Value;
            for (int i = 0; i < list.Count; i++) SetRendererVisible(list[i], shouldShow);
        }

        Quaternion busRot = busTf.rotation;

        for (int i = 0; i < _neutralParts.Count; i++)
        {
            var p = _neutralParts[i];
            if (p.Renderer == null || p.Renderer.WasCollected || p.Transform == null || p.Transform.WasCollected) continue;
            bool showNeutral = !showOriginalGear;
            SetRendererVisible(p.Renderer, showNeutral);
            if (!showNeutral) continue;

            Vector3 posInBus = _pivotBusLocal + _currentRot * (p.OrigPosInBus - _pivotBusLocal);
            Quaternion rotInBus = _currentRot * p.OrigRotInBus;
            p.Transform.position = busTf.TransformPoint(posInBus);
            p.Transform.rotation = busRot * rotInBus;
        }
    }

    void RestoreIfNeeded()
    {
        if (!_ready) return;
        // Marca _ready = false antes de chamar AtualizaCambioManual() para evitar reentrância no Postfix.
        _ready = false;

        if (_morphMode)
        {
            for (int i = 0; i < _morphParts.Count; i++)
            {
                var mp = _morphParts[i];
                if (mp.Filter != null && !mp.Filter.WasCollected && mp.OrigMesh != null && !mp.OrigMesh.WasCollected)
                    mp.Filter.sharedMesh = mp.OrigMesh;
                if (mp.CloneMesh != null && !mp.CloneMesh.WasCollected)
                    UnityEngine.Object.Destroy(mp.CloneMesh);
            }
        }
        else if (_bus != null && !_bus.WasCollected)
        {
            var busTf = _bus.transform;
            Quaternion busRot = busTf.rotation;
            for (int i = 0; i < _neutralParts.Count; i++)
            {
                var p = _neutralParts[i];
                if (p.Transform == null || p.Transform.WasCollected) continue;
                p.Transform.position = busTf.TransformPoint(p.OrigPosInBus);
                p.Transform.rotation = busRot * p.OrigRotInBus;
            }
        }

        if (_bus != null && !_bus.WasCollected)
        {
            try { _bus.AtualizaCambioManual(); } catch { }
        }
    }

    void ResetState()
    {
        for (int i = 0; i < _morphParts.Count; i++)
        {
            var clone = _morphParts[i].CloneMesh;
            if (clone != null && !clone.WasCollected) UnityEngine.Object.Destroy(clone);
        }
        _bus = null;
        _ready = false;
        _attempted = false;
        _morphMode = false;
        _firstSetupAttempt = -1f;
        _morphParts.Clear();
        _hiddenOtherGearRenderers.Clear();
        _neutralParts.Clear();
        _gearLeverRenderers.Clear();
        _gearRotations.Clear();
        _lastTargetGear = 0;
        _pendingNeutralSince = -1f;
        _currentRot = _fromRot = _toRot = Quaternion.identity;
        _queuedRot = null;
        _t = 1f;
    }

    [HarmonyPatch(typeof(MEPControlesBus), nameof(MEPControlesBus.AtualizaCambioManual))]
    static class PatchAtualizaCambioManual
    {
        static void Postfix(MEPControlesBus __instance)
        {
            if (__instance != null) _active?.OnGameUpdatedManualGear(__instance);
        }
    }
}
