using System;
using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonUtils.Mapas;
using PBSLoaderCommonUtils.Veiculos;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Renderiza o tráfego AI simulado pelo servidor usando os próprios prefabs nativos de carros/caminhões/ônibus do
    /// Proton Bus (<see cref="MEPAI_VehicleSlots"/> e <see cref="MEPAI_BusesSlots"/>), sem download extra. Quando o
    /// servidor envia lotes de tráfego, pausa o spawner aleatório nativo do mapa e restaura tudo ao sair da sala.
    /// </summary>
    internal sealed class TrafficPuppetManager : IDisposable
    {
        const float InterpDurationSeconds = 0.25f;
        const float MaxExtrapolateSeconds = 0.35f;
        const float StaleTimeoutSeconds = 1.6f;
        const float GroundSnapMaxMetres = 95f;
        const float GroundSnapIntervalSeconds = 0.35f;
        const float NativeSweepIntervalSeconds = 2.5f;
        const float PrefabRetryIntervalSeconds = 0.5f;
        const float PlaceholderDelaySeconds = 8.0f;
        const int MaxSpawnsPerFrame = 3;

        sealed class PuppetEntry
        {
            public ushort Id;
            public byte Model;
            public bool IsBus;
            public bool IsPlaceholder;
            public GameObject? Root;
            public readonly List<Transform> Wheels = new();
            public readonly List<Collider> Colliders = new();
            public bool CollidersOn;
            public float ProtectedUntil;
            public float NextClearCheck;
            public Vector3 PrevMapPos;
            public Vector3 TargetMapPos;
            public float PrevYaw;
            public float TargetYaw;
            public float SpeedMs;
            public float LastBatchTime;
            public float GroundOffsetY;
            public bool HasGroundOffset;
            public float NextGroundCheck;
            public float WheelAngle;
        }

        readonly MapAnchor _anchor;
        readonly Dictionary<ushort, PuppetEntry> _active = new();
        readonly List<ushort> _removeIds = new();
        readonly List<GameObject> _carPrefabs = new();
        readonly List<GameObject> _busPrefabs = new();
        bool _prefabsLoaded;
        bool _nativeSuppressed;
        int _savedMaxCars;
        int _savedMaxBuses;
        float _nextNativeSweep;
        float _nextPrefabRetry;
        float _sceneReadyAt = -1f;
        bool _loggedActive;

        internal TrafficPuppetManager(MapAnchor anchor) => _anchor = anchor;

        internal int ActiveCount => _active.Count;

        internal void DisableAllColliders(float nowSeconds, float graceSeconds)
        {
            float until = nowSeconds + graceSeconds;
            foreach (PuppetEntry e in _active.Values)
            {
                if (until > e.ProtectedUntil) e.ProtectedUntil = until;
                e.NextClearCheck = nowSeconds + 0.5f;
                SetColliders(e, false);
            }
        }

        /// <summary>
        /// Limpa clones e referências de prefabs da cena atual e restaura os limites nativos antes de recarregar o mapa
        /// na troca de veículo, para o jogo recarregar <see cref="MEPAI_VehicleSlots"/> normalmente na nova cena.
        /// </summary>
        internal void ResetScene()
        {
            foreach (PuppetEntry e in _active.Values) DestroyEntry(e);
            _active.Clear();
            _carPrefabs.Clear();
            _busPrefabs.Clear();
            _prefabsLoaded = false;
            _nextNativeSweep = 0f;
            _nextPrefabRetry = 0f;
            _sceneReadyAt = -1f;
            RestoreNativeTrafficLimits();
        }

        internal void ApplyBatch(TrafficBatch batch, float nowSeconds)
        {
            if (!_loggedActive && batch.Vehicles.Count > 0)
            {
                _loggedActive = true;
                MelonLogger.Msg($"[Multiplayer] tráfego AI sincronizado pelo servidor ativo ({batch.Vehicles.Count} veículo(s) no raio)");
            }

            foreach (TrafficVehicleState state in batch.Vehicles)
            {
                Vector3 targetPos = new(state.Position.X, state.Position.Y, state.Position.Z);
                bool isBus = (state.Flags & TrafficFlags.IsBus) != 0;
                if (_active.TryGetValue(state.Id, out PuppetEntry? entry))
                {
                    // Se o mesmo ID mudou de modelo/tipo, recria o objeto visual.
                    if (entry.Model != state.Model || entry.IsBus != isBus)
                    {
                        DestroyEntry(entry);
                        _active.Remove(state.Id);
                        entry = null;
                    }
                }

                if (entry == null)
                {
                    entry = new PuppetEntry
                    {
                        Id = state.Id,
                        Model = state.Model,
                        IsBus = isBus,
                        PrevMapPos = targetPos,
                        TargetMapPos = targetPos,
                        PrevYaw = state.YawDegrees,
                        TargetYaw = state.YawDegrees,
                        SpeedMs = state.SpeedKmh / 3.6f,
                        LastBatchTime = nowSeconds,
                    };
                    _active[state.Id] = entry;
                }
                else
                {
                    entry.PrevMapPos = EvaluateMapPosition(entry, nowSeconds);
                    entry.PrevYaw = EvaluateYaw(entry, nowSeconds);
                    entry.TargetMapPos = targetPos;
                    entry.TargetYaw = state.YawDegrees;
                    entry.SpeedMs = state.SpeedKmh / 3.6f;
                    entry.LastBatchTime = nowSeconds;
                }
            }
        }

        internal void Tick(float nowSeconds, float deltaSeconds, bool localProtected = false)
        {
            if (_anchor.SceneName.Length == 0 || Mapa.CarregandoTiles) return;
            if (_sceneReadyAt < 0f) _sceneReadyAt = nowSeconds;

            if (_active.Count == 0) return;
            EnsurePrefabs(nowSeconds);

            // Só desliga o spawner nativo depois que os prefabs do mapa já foram carregados (ou após 3 s),
            // evitando impedir o jogo de popular MEPAI_VehicleSlots durante o recarregamento do mapa.
            if (!_nativeSuppressed && (_prefabsLoaded || nowSeconds - _sceneReadyAt >= 3.0f))
                SuppressNativeTraffic();

            if (_nativeSuppressed && nowSeconds >= _nextNativeSweep)
            {
                _nextNativeSweep = nowSeconds + NativeSweepIntervalSeconds;
                KeepNativeSuppressed();
            }

            bool hasRealPrefabs = HasValidPrefabs();
            bool allowPlaceholder = !hasRealPrefabs && (nowSeconds - _sceneReadyAt >= PlaceholderDelaySeconds);

            Camera? cam = Camera.main;
            Vector3 camPos = cam != null && !cam.WasCollected ? cam.transform.position : Vector3.zero;
            bool hasCam = cam != null && !cam.WasCollected;
            float dt = Math.Clamp(deltaSeconds, 0f, 0.1f);
            int spawnsThisFrame = 0;

            _removeIds.Clear();
            foreach (KeyValuePair<ushort, PuppetEntry> pair in _active)
            {
                PuppetEntry e = pair.Value;
                if (nowSeconds - e.LastBatchTime > StaleTimeoutSeconds)
                {
                    _removeIds.Add(pair.Key);
                    continue;
                }

                // Se um cubo placeholder foi criado enquanto prefabs carregavam, substitui pelo veículo real assim que disponível.
                if (e.IsPlaceholder && hasRealPrefabs && spawnsThisFrame < MaxSpawnsPerFrame)
                {
                    DestroyEntry(e);
                    if (SpawnVisual(e, nowSeconds, allowPlaceholder: false)) spawnsThisFrame++;
                }
                else if ((e.Root == null || e.Root.WasCollected) && spawnsThisFrame < MaxSpawnsPerFrame)
                {
                    if (SpawnVisual(e, nowSeconds, allowPlaceholder)) spawnsThisFrame++;
                }
                if (e.Root == null || e.Root.WasCollected) continue;

                Vector3 mapPos = EvaluateMapPosition(e, nowSeconds);
                float yaw = EvaluateYaw(e, nowSeconds);
                Vector3 worldPos = _anchor.ToWorld(mapPos);

                if (hasCam && nowSeconds >= e.NextGroundCheck
                    && (worldPos - camPos).sqrMagnitude <= GroundSnapMaxMetres * GroundSnapMaxMetres)
                {
                    // Espalha os raycasts no tempo para evitar picos quando muitos veículos entram juntos.
                    e.NextGroundCheck = nowSeconds + GroundSnapIntervalSeconds + (e.Id % 5) * 0.03f;
                    if (TrySampleGroundY(e, worldPos, out float groundY))
                    {
                        float desiredOffset = groundY - worldPos.y;
                        e.GroundOffsetY = e.HasGroundOffset
                            ? Mathf.Lerp(e.GroundOffsetY, desiredOffset, 0.35f)
                            : desiredOffset;
                        e.HasGroundOffset = true;
                    }
                }
                if (e.HasGroundOffset) worldPos.y += e.GroundOffsetY;

                Transform tr = e.Root.transform;
                tr.SetPositionAndRotation(worldPos, Quaternion.Euler(0f, yaw, 0f));

                if (localProtected)
                {
                    if (e.CollidersOn) SetColliders(e, false);
                    e.NextClearCheck = nowSeconds + 0.5f;
                }
                else if (!e.CollidersOn && nowSeconds >= e.ProtectedUntil && nowSeconds >= e.NextClearCheck)
                {
                    e.NextClearCheck = nowSeconds + 0.5f;
                    if (IsClearOfDynamicBodies(e)) SetColliders(e, true);
                }

                if (e.Wheels.Count > 0 && e.SpeedMs > 0.1f && dt > 0f)
                {
                    float radius = e.IsBus ? 0.50f : 0.34f;
                    float deg = (e.SpeedMs * dt / radius) * (180f / MathF.PI);
                    e.WheelAngle = (e.WheelAngle + deg) % 360f;
                    foreach (Transform wheel in e.Wheels)
                    {
                        if (wheel != null && !wheel.WasCollected)
                            wheel.Rotate(deg, 0f, 0f, Space.Self);
                    }
                }
            }

            foreach (ushort id in _removeIds)
            {
                if (_active.TryGetValue(id, out PuppetEntry? entry))
                {
                    DestroyEntry(entry);
                    _active.Remove(id);
                }
            }
        }

        static Vector3 EvaluateMapPosition(PuppetEntry e, float nowSeconds)
        {
            float age = Math.Max(0f, nowSeconds - e.LastBatchTime);
            if (age <= InterpDurationSeconds)
            {
                float t = age / InterpDurationSeconds;
                return Vector3.Lerp(e.PrevMapPos, e.TargetMapPos, t);
            }
            float extra = Math.Min(MaxExtrapolateSeconds, age - InterpDurationSeconds);
            float rad = e.TargetYaw * (MathF.PI / 180f);
            Vector3 fwd = new(MathF.Sin(rad), 0f, MathF.Cos(rad));
            return e.TargetMapPos + fwd * (e.SpeedMs * extra);
        }

        static float EvaluateYaw(PuppetEntry e, float nowSeconds)
        {
            float t = Math.Clamp((nowSeconds - e.LastBatchTime) / InterpDurationSeconds, 0f, 1f);
            return Mathf.LerpAngle(e.PrevYaw, e.TargetYaw, t);
        }

        static bool TrySampleGroundY(PuppetEntry e, Vector3 worldPos, out float groundY)
        {
            groundY = worldPos.y;
            try
            {
                Vector3 origin = new(worldPos.x, worldPos.y + 1.8f, worldPos.z);
                RaycastHit[] hits = Physics.RaycastAll(origin, Vector3.down, 4.5f, ~0, QueryTriggerInteraction.Ignore);
                float bestY = float.NegativeInfinity;
                Transform root = e.Root!.transform;
                for (int i = 0; i < hits.Length; i++)
                {
                    Collider? col = hits[i].collider;
                    if (col == null || col.transform.IsChildOf(root)) continue;
                    if (hits[i].point.y > bestY) bestY = hits[i].point.y;
                }
                if (bestY > float.NegativeInfinity)
                {
                    groundY = bestY;
                    return true;
                }
            }
            catch
            {
            }
            return false;
        }

        bool HasValidPrefabs()
        {
            for (int i = 0; i < _carPrefabs.Count; i++)
                if (_carPrefabs[i] != null && !_carPrefabs[i].WasCollected) return true;
            for (int i = 0; i < _busPrefabs.Count; i++)
                if (_busPrefabs[i] != null && !_busPrefabs[i].WasCollected) return true;
            return false;
        }

        void EnsurePrefabs(float nowSeconds)
        {
            if (_prefabsLoaded && HasValidPrefabs()) return;
            if (nowSeconds < _nextPrefabRetry) return;
            _nextPrefabRetry = nowSeconds + PrefabRetryIntervalSeconds;

            _carPrefabs.Clear();
            _busPrefabs.Clear();
            _prefabsLoaded = false;
            try
            {
                MEPAI_VehicleSlots? cars = MEPAI_VehicleSlots.instance;
                if (cars != null && !cars.WasCollected)
                {
                    CollectPrefabs(cars.prefabsCars, _carPrefabs);
                    CollectPrefabs(cars.prefabsTrucks, _carPrefabs);
                }
                MEPAI_BusesSlots? buses = MEPAI_BusesSlots.instance;
                if (buses != null && !buses.WasCollected)
                    CollectPrefabs(buses.prefabsBusesRight, _busPrefabs);
                _prefabsLoaded = _carPrefabs.Count > 0 || _busPrefabs.Count > 0;
                if (_prefabsLoaded)
                    MelonLogger.Msg($"[Multiplayer] prefabs de tráfego AI prontos ({_carPrefabs.Count} carro(s), {_busPrefabs.Count} ônibus)");
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                MelonLogger.Warning($"[Multiplayer] prefabs de tráfego AI: {e.GetType().Name}: {e.Message}");
            }
        }

        static void CollectPrefabs(Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<GameObject>? arr, List<GameObject> dst)
        {
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
            {
                GameObject? go = arr[i];
                if (go != null && !go.WasCollected) dst.Add(go);
            }
        }

        bool SpawnVisual(PuppetEntry e, float nowSeconds, bool allowPlaceholder)
        {
            GameObject? prefab = null;
            if (e.IsBus && _busPrefabs.Count > 0)
                prefab = _busPrefabs[e.Model % _busPrefabs.Count];
            else if (_carPrefabs.Count > 0)
                prefab = _carPrefabs[e.Model % _carPrefabs.Count];

            GameObject go;
            bool placeholder = false;
            if (prefab != null && !prefab.WasCollected)
            {
                go = UnityEngine.Object.Instantiate(prefab);
                go.name = $"MP_Trafego_{e.Id}";
                StripAiBehaviour(go);
            }
            else if (allowPlaceholder)
            {
                go = GameObject.CreatePrimitive(PrimitiveType.Cube);
                go.name = $"MP_Trafego_{e.Id}";
                go.transform.localScale = e.IsBus ? new Vector3(2.5f, 3.0f, 12.0f) : new Vector3(1.85f, 1.45f, 4.3f);
                placeholder = true;
            }
            else
            {
                return false;
            }

            go.SetActive(true);
            e.Root = go;
            e.IsPlaceholder = placeholder;
            e.Wheels.Clear();
            e.Colliders.Clear();
            foreach (Collider col in go.GetComponentsInChildren<Collider>(true))
            {
                if (col == null || col.WasCollected) continue;
                col.enabled = false;
                e.Colliders.Add(col);
            }
            e.CollidersOn = false;
            e.ProtectedUntil = nowSeconds + SpawnProtection.TrafficGraceSeconds;
            e.NextClearCheck = e.ProtectedUntil;
            foreach (Transform t in go.GetComponentsInChildren<Transform>(true))
            {
                if (t == null || t == go.transform) continue;
                string n = t.name;
                if (n.Contains("wheel", StringComparison.OrdinalIgnoreCase)
                    || n.Contains("roda", StringComparison.OrdinalIgnoreCase)
                    || n.Contains("pneu", StringComparison.OrdinalIgnoreCase))
                {
                    e.Wheels.Add(t);
                }
            }
            return true;
        }

        static void SetColliders(PuppetEntry e, bool enabled)
        {
            e.CollidersOn = enabled;
            foreach (Collider col in e.Colliders)
                if (col != null && !col.WasCollected) col.enabled = enabled;
        }

        static bool IsClearOfDynamicBodies(PuppetEntry e)
        {
            if (e.Root == null || e.Root.WasCollected) return false;
            if (!Veiculo.Existe || Veiculo.Raiz == null || Veiculo.Raiz.WasCollected) return false;
            Transform tr = e.Root.transform;
            Vector3 half = e.IsBus
                ? new Vector3(1.35f + SpawnProtection.ClearMarginHorizontalMetres, 1.8f + SpawnProtection.ClearMarginVerticalMetres, 6.2f + SpawnProtection.ClearMarginHorizontalMetres)
                : new Vector3(1.05f + SpawnProtection.ClearMarginHorizontalMetres, 1.0f + SpawnProtection.ClearMarginVerticalMetres, 2.4f + SpawnProtection.ClearMarginHorizontalMetres);
            Vector3 center = tr.position + Vector3.up * 1.3f;
            foreach (Collider other in Physics.OverlapBox(center, half, tr.rotation, ~0, QueryTriggerInteraction.Ignore))
            {
                if (other == null || other.WasCollected || other.transform.IsChildOf(tr)) continue;
                Rigidbody? body = other.attachedRigidbody;
                if (body != null && !body.isKinematic) return false;
            }
            return true;
        }

        // Desliga scripts de IA local e física dinâmica do prefab nativo para o servidor dirigir o veículo sem briga.
        static void StripAiBehaviour(GameObject go)
        {
            foreach (MonoBehaviour mb in go.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb != null && !mb.WasCollected) mb.enabled = false;
            }
            foreach (Rigidbody rb in go.GetComponentsInChildren<Rigidbody>(true))
            {
                if (rb == null || rb.WasCollected) continue;
                rb.isKinematic = true;
                rb.useGravity = false;
            }
            foreach (AudioSource src in go.GetComponentsInChildren<AudioSource>(true))
            {
                if (src != null && !src.WasCollected)
                {
                    src.playOnAwake = false;
                    src.mute = true;
                    src.Stop();
                    src.enabled = false;
                }
            }
        }

        void SuppressNativeTraffic()
        {
            try
            {
                _savedMaxCars = MEPAI_Traffic_System_Controller.maxCars;
                _savedMaxBuses = MEPAI_Traffic_System_Controller.maxBuses;
                _nativeSuppressed = true;
                KeepNativeSuppressed();
            }
            catch
            {
            }
        }

        static void KeepNativeSuppressed()
        {
            if (Mapa.CarregandoTiles) return;
            try
            {
                MEPAI_Traffic_System_Controller.maxCars = 0;
                MEPAI_Traffic_System_Controller.maxBuses = 0;
                Transform? carPoolRoot = MEPAI_VehicleSlots.instance != null && !MEPAI_VehicleSlots.instance.WasCollected
                    ? MEPAI_VehicleSlots.instance.rootDosObjRuntimeDisabled : null;
                Transform? busPoolRoot = MEPAI_BusesSlots.instance != null && !MEPAI_BusesSlots.instance.WasCollected
                    ? MEPAI_BusesSlots.instance.rootDosObjRuntimeDisabled : null;

                foreach (MEPAI_CarFrontalCollider c in UnityEngine.Object.FindObjectsOfType<MEPAI_CarFrontalCollider>())
                {
                    if (c == null || c.WasCollected) continue;
                    Transform root = c.transform.root;
                    if (root == null || root.name.StartsWith("MP_Trafego_", StringComparison.Ordinal)) continue;
                    if ((carPoolRoot != null && (root == carPoolRoot || root.IsChildOf(carPoolRoot)))
                        || (busPoolRoot != null && (root == busPoolRoot || root.IsChildOf(busPoolRoot)))) continue;
                    UnityEngine.Object.Destroy(root.gameObject);
                }
                foreach (MEPAI_Bus b in UnityEngine.Object.FindObjectsOfType<MEPAI_Bus>())
                {
                    if (b == null || b.WasCollected) continue;
                    Transform root = b.transform.root;
                    if (root == null || root.name.StartsWith("MP_Trafego_", StringComparison.Ordinal)) continue;
                    if ((carPoolRoot != null && (root == carPoolRoot || root.IsChildOf(carPoolRoot)))
                        || (busPoolRoot != null && (root == busPoolRoot || root.IsChildOf(busPoolRoot)))) continue;
                    UnityEngine.Object.Destroy(root.gameObject);
                }
            }
            catch
            {
            }
        }

        static void DestroyEntry(PuppetEntry e)
        {
            if (e.Root != null && !e.Root.WasCollected) UnityEngine.Object.Destroy(e.Root);
            e.Root = null;
            e.IsPlaceholder = false;
            e.Wheels.Clear();
            e.Colliders.Clear();
            e.CollidersOn = false;
        }

        void RestoreNativeTrafficLimits()
        {
            if (!_nativeSuppressed) return;
            try
            {
                MEPAI_Traffic_System_Controller.maxCars = _savedMaxCars;
                MEPAI_Traffic_System_Controller.maxBuses = _savedMaxBuses;
            }
            catch
            {
            }
            _nativeSuppressed = false;
        }

        public void Dispose()
        {
            foreach (PuppetEntry e in _active.Values) DestroyEntry(e);
            _active.Clear();
            _carPrefabs.Clear();
            _busPrefabs.Clear();
            _prefabsLoaded = false;
            RestoreNativeTrafficLimits();
        }
    }
}
