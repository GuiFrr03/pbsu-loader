using System;
using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Mantém os semáforos do mapa (<see cref="MEPAI_TrafficLights2"/>, <see cref="MEPAI_TrafficLights"/> e
    /// <see cref="MEPAI_TrafficLightsV3_4fases"/>) sincronizados entre todos os jogadores da sessão usando o relógio UTC e o
    /// seed determinístico da posição de mapa de cada cruzamento (<see cref="TrafficLightClock"/>).
    /// </summary>
    internal sealed class TrafficLightSync
    {
        const float ScanIntervalSeconds = 2f;
        const float SyncIntervalSeconds = 0.25f;
        const float DriftToleranceSeconds = 0.35f;

        readonly MapAnchor _anchor;
        readonly Dictionary<IntPtr, uint> _seeds = new();
        readonly HashSet<IntPtr> _v3Stopped = new();
        readonly Dictionary<IntPtr, int> _v3LastStep = new();
        readonly List<MEPAI_TrafficLights2> _t2 = new();
        readonly List<MEPAI_TrafficLights> _t1 = new();
        readonly List<MEPAI_TrafficLightsV3_4fases> _t3 = new();
        float _nextScan;
        float _nextSync;
        int _loggedCount;

        internal TrafficLightSync(MapAnchor anchor) => _anchor = anchor;

        internal void Tick(float timeSeconds)
        {
            if (_anchor.SceneName.Length == 0) return;
            if (timeSeconds >= _nextScan)
            {
                _nextScan = timeSeconds + ScanIntervalSeconds;
                Scan();
            }
            if (timeSeconds < _nextSync) return;
            _nextSync = timeSeconds + SyncIntervalSeconds;

            double utcSeconds = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
            SyncType2(utcSeconds);
            SyncType1(utcSeconds);
            SyncType3(utcSeconds);
        }

        void Scan()
        {
            _t2.Clear();
            _t1.Clear();
            _t3.Clear();
            try
            {
                foreach (MEPAI_TrafficLights2 s in UnityEngine.Object.FindObjectsOfType<MEPAI_TrafficLights2>())
                {
                    if (s == null || s.WasCollected) continue;
                    _t2.Add(s);
                    EnsureSeed(s.Pointer, s.transform, s.gameObject.name);
                }
                foreach (MEPAI_TrafficLights s in UnityEngine.Object.FindObjectsOfType<MEPAI_TrafficLights>())
                {
                    if (s == null || s.WasCollected) continue;
                    _t1.Add(s);
                    EnsureSeed(s.Pointer, s.transform, s.gameObject.name);
                }
                foreach (MEPAI_TrafficLightsV3_4fases s in UnityEngine.Object.FindObjectsOfType<MEPAI_TrafficLightsV3_4fases>())
                {
                    if (s == null || s.WasCollected) continue;
                    _t3.Add(s);
                    EnsureSeed(s.Pointer, s.transform, s.gameObject.name);
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                MelonLogger.Warning($"[Multiplayer] busca de semáforos: {e.GetType().Name}: {e.Message}");
            }

            int total = _t2.Count + _t1.Count + _t3.Count;
            if (total > 0 && total != _loggedCount)
            {
                _loggedCount = total;
                MelonLogger.Msg($"[Multiplayer] semáforos sincronizados no mapa: {total} (T2={_t2.Count}, T1={_t1.Count}, V3={_t3.Count})");
            }
        }

        void EnsureSeed(IntPtr ptr, Transform t, string name)
        {
            if (_seeds.ContainsKey(ptr)) return;
            Vector3 mapPos = _anchor.ToMap(t.position);
            _seeds[ptr] = TrafficLightClock.SeedOf(name, mapPos.x, mapPos.z);
        }

        void SyncType2(double utcSeconds)
        {
            foreach (MEPAI_TrafficLights2 tl in _t2)
            {
                if (tl == null || tl.WasCollected || !tl.isActiveAndEnabled) continue;
                try
                {
                    var sections = tl.lightSections;
                    if (sections == null || sections.Length == 0 || tl.clockInSeconds <= 0f) continue;
                    uint seed = _seeds.TryGetValue(tl.Pointer, out uint s) ? s : 0u;
                    (int phase, float elapsed) = TrafficLightClock.EvaluateUniform(utcSeconds, seed, sections.Length, tl.clockInSeconds);
                    if (tl.cicloAtual != phase || Math.Abs(tl.temporizadorCicloAtual - elapsed) > DriftToleranceSeconds)
                    {
                        tl.cicloAtual = phase;
                        tl.temporizadorCicloAtual = elapsed;
                        tl.UpdateTrafficLights();
                    }
                }
                catch
                {
                }
            }
        }

        void SyncType1(double utcSeconds)
        {
            foreach (MEPAI_TrafficLights tl in _t1)
            {
                if (tl == null || tl.WasCollected || !tl.isActiveAndEnabled) continue;
                try
                {
                    var timers = tl.eachPhaseTimer;
                    if (timers == null || timers.Length == 0) continue;
                    var durations = new float[timers.Length];
                    for (int i = 0; i < timers.Length; i++) durations[i] = timers[i];
                    uint seed = _seeds.TryGetValue(tl.Pointer, out uint s) ? s : 0u;
                    (int phase, float elapsed) = TrafficLightClock.Evaluate(utcSeconds, seed, durations);
                    if (tl.faseAtual != phase || Math.Abs(tl.temporizadorFaseAtual - elapsed) > DriftToleranceSeconds)
                    {
                        tl.faseAtual = phase;
                        tl.temporizadorFaseAtual = elapsed;
                        tl.UpdateTrafficLights();
                    }
                }
                catch
                {
                }
            }
        }

        void SyncType3(double utcSeconds)
        {
            foreach (MEPAI_TrafficLightsV3_4fases tl in _t3)
            {
                if (tl == null || tl.WasCollected || !tl.isActiveAndEnabled) continue;
                try
                {
                    if (_v3Stopped.Add(tl.Pointer)) tl.StopAllCoroutines();
                    float[] durations =
                    {
                        tl.timeFase1Pre, tl.timeFase1Real, tl.timeFase1Pos,
                        tl.timeFase2Pre, tl.timeFase2Real, tl.timeFase2Pos,
                        tl.timeFase3Pre, tl.timeFase3Real, tl.timeFase3Pos,
                        tl.timeFase4Pre, tl.timeFase4Real, tl.timeFase4Pos,
                    };
                    uint seed = _seeds.TryGetValue(tl.Pointer, out uint s) ? s : 0u;
                    (int step, _) = TrafficLightClock.Evaluate(utcSeconds, seed, durations);
                    if (_v3LastStep.TryGetValue(tl.Pointer, out int prev) && prev == step) continue;
                    _v3LastStep[tl.Pointer] = step;
                    ApplyV3Step(tl, step);
                }
                catch
                {
                }
            }
        }

        static void ApplyV3Step(MEPAI_TrafficLightsV3_4fases tl, int step)
        {
            SetGroup(tl.tdsADesativar, false);
            Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<GameObject>? active = step switch
            {
                0 => tl.fase1PreOn,
                1 => tl.fase1RealOn,
                2 => tl.fase1PosOn,
                3 => tl.fase2Pre,
                4 => tl.fase2Real,
                5 => tl.fase2Pos,
                6 => tl.fase3Pre,
                7 => tl.fase3Real,
                8 => tl.fase3Pos,
                9 => tl.fase4Pre,
                10 => tl.fase4Real,
                11 => tl.fase4Pos,
                _ => null,
            };
            SetGroup(active, true);
            if (step == 0) SetGroup(tl.fase1PreOff, false);
            else if (step == 1) SetGroup(tl.fase1RealOff, false);
            else if (step == 2) SetGroup(tl.fase1PosOff, false);
        }

        static void SetGroup(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<GameObject>? objects, bool active)
        {
            if (objects == null) return;
            for (int i = 0; i < objects.Length; i++)
            {
                GameObject? go = objects[i];
                if (go != null && !go.WasCollected && go.activeSelf != active) go.SetActive(active);
            }
        }

        internal void Reset()
        {
            _seeds.Clear();
            _v3Stopped.Clear();
            _v3LastStep.Clear();
            _t2.Clear();
            _t1.Clear();
            _t3.Clear();
            _loggedCount = 0;
        }
    }
}
