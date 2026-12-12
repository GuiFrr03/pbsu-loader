using System;
using System.Collections.Generic;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    internal enum PuppetStage { Waiting, Placeholder, Building, Model }

    /// <summary>
    /// O ônibus de outro jogador na cena do mapa: um objeto-raiz por seção, posto a cada quadro pela pose interpolada. Mostra
    /// o <see cref="Hologram"/> até o primeiro nível montar e troca sem piscar entre LOD2, LOD1, LOD0 (com passageiros
    /// genéricos) e oculto além do horizonte conforme a <see cref="LodPolicy"/>.
    /// </summary>
    internal sealed class RemotePuppet : IDisposable
    {
        const int PartsPerStep = 8;
        // Pacote em cache monta em poucos quadros; o holograma só aparece se a espera passar disto, para não piscar.
        const float PlaceholderDelaySeconds = 0.25f;
        const float ClearCheckSeconds = 0.5f;

        readonly RemotePlayer _player;
        readonly VisualEntry[] _entries;
        readonly MapAnchor _anchor;
        readonly FrameBudgetQueue _work;
        readonly List<GameObject> _sections = new();
        readonly List<BoxCollider> _colliders = new();
        readonly GenericPassengers _passengers;
        readonly PuppetMapMarker _mapMarker;
        readonly Color _color;

        Hologram? _hologram;
        bool _hologramHasRealBounds;
        ModelSlot? _activeModel;
        ModelSlot? _pendingModel;
        InterpolatedState? _lastState;
        float _firstSeen = -1f;
        float _nextClearCheck;
        bool _collidersOn;

        internal RemotePuppet(RemotePlayer player, VisualEntry[] entries, MapAnchor anchor, FrameBudgetQueue work)
        {
            _player = player;
            _entries = entries;
            _anchor = anchor;
            _work = work;
            _color = ColorOf(player.Id);
            _passengers = new GenericPassengers(player.Id);
            int count = Math.Max(1, (int)player.Vehicle.SectionCount);
            for (int s = 0; s < count; s++)
            {
                var section = new GameObject($"PBSLoaderCommonMultiplayer.Jogador_{player.Id}_{s}");
                section.SetActive(false);
                _sections.Add(section);
            }
            _mapMarker = new PuppetMapMarker(_sections[0].transform, _color);
        }

        internal RemotePlayer Player => _player;

        internal VisualEntry Visual => _entries[2];

        internal VisualEntry Entry(int lod) => _entries[lod];

        internal bool HasReady(int lod) => _entries[lod].State == VisualState.Ready && _entries[lod].Assets != null;

        internal DisplayLod ActiveDisplay { get; private set; } = DisplayLod.Hidden;

        internal DisplayLod DesiredDisplay { get; private set; } = DisplayLod.Hidden;

        internal PuppetStage Stage
        {
            get
            {
                if (_activeModel != null && ActiveDisplay is DisplayLod.Lod0 or DisplayLod.Lod1 or DisplayLod.Lod2) return PuppetStage.Model;
                if (_pendingModel != null) return PuppetStage.Building;
                if (_hologram != null) return PuppetStage.Placeholder;
                return PuppetStage.Waiting;
            }
        }

        internal int VisiblePassengers => _passengers.VisibleCount;

        /// <summary>Primeira seção, ou null depois do <see cref="Dispose"/> ou da troca de cena.</summary>
        internal Transform? Root => _sections.Count > 0 && _sections[0] != null && !_sections[0].WasCollected ? _sections[0].transform : null;

        /// <summary>Altura do teto da primeira seção no espaço local, para posicionar o nick.</summary>
        internal float RoofHeight => BestBounds() is { Count: > 0 } b ? Math.Max(2.2f, b[0].Max.Y) : PuppetBounds.Default.Max.Y;

        /// <summary>Distância da câmera à primeira seção, ou null antes do primeiro snapshot.</summary>
        internal float? DistanceToCamera { get; private set; }

        /// <summary>Se os objetos da cena sumiram com ela (troca de mapa): o dono recria o fantoche.</summary>
        internal bool Lost => _sections.Exists(s => s == null || s.WasCollected);

        /// <summary>Cor fixa por jogador, para distinguir os hologramas.</summary>
        internal static Color ColorOf(ushort id)
        {
            float hue = (0.55f + id * 0.618034f) % 1f;
            return Color.HSVToRGB(hue, 0.6f, 1f);
        }

        internal void UpdatePose(long nowMs, float timeSeconds)
        {
            InterpolatedState? state = _player.Motion.Sample(nowMs);
            if (state == null) return;
            _lastState = state;
            if (_firstSeen < 0f)
            {
                _firstSeen = timeSeconds;
                foreach (GameObject section in _sections) section.SetActive(true);
            }
            for (int s = 0; s < _sections.Count && s < state.Sections.Count; s++)
            {
                SectionPose pose = state.Sections[s];
                _sections[s].transform.SetPositionAndRotation(
                    _anchor.ToWorld(LocalVehicleCapture.ToUnity(pose.Position)), LocalVehicleCapture.ToUnity(pose.Rotation));
            }
            Camera? camera = Camera.main;
            if (camera != null) DistanceToCamera = Vector3.Distance(camera.transform.position, _sections[0].transform.position);
            _mapMarker.Ensure();
        }

        internal void ApplyLod(LodDecision decision, float timeSeconds, float deltaSeconds, bool animate, bool holdPlaceholder)
        {
            if (_lastState == null) return;
            DesiredDisplay = decision.DesiredDisplay;
            DisplayLod target = holdPlaceholder ? DisplayLod.Placeholder : decision.EffectiveDisplay;

            if (target == DisplayLod.Hidden)
            {
                CancelPending();
                _activeModel?.SetVisible(false);
                _hologram?.Destroy();
                _hologram = null;
                ActiveDisplay = DisplayLod.Hidden;
            }
            else if (target == DisplayLod.Placeholder)
            {
                CancelPending();
                _activeModel?.SetVisible(false);
                EnsurePlaceholder(timeSeconds);
                if (_hologram != null) ActiveDisplay = DisplayLod.Placeholder;
            }
            else
            {
                int lod = (int)target;
                if (_activeModel != null && _activeModel.Lod == lod)
                {
                    CancelPending();
                    _activeModel.SetVisible(true);
                    ActiveDisplay = target;
                }
                else
                {
                    if (_activeModel == null) EnsurePlaceholder(timeSeconds);
                    if (_pendingModel == null || _pendingModel.Lod != lod) StartModel(lod);
                }
            }

            IReadOnlyList<SectionBox>? bounds = BestBounds();
            if (_hologram != null && bounds != null && !_hologramHasRealBounds)
            {
                _hologramHasRealBounds = true;
                _hologram.Rebuild(Transforms(), bounds);
                SizeColliders(bounds);
            }
            _hologram?.Update(HologramProgress(), Visual.State == VisualState.Failed, animate, timeSeconds, deltaSeconds);
            if (_hologram is { Gone: true }) _hologram = null;

            if (_activeModel != null && _activeModel.Visible) _activeModel.ApplyLights(_lastState.Lights);
            _passengers.Update(_lastState.Passengers, ActiveDisplay == DisplayLod.Lod0, Transforms(), bounds);
            if (!_collidersOn && timeSeconds >= _nextClearCheck) TryEnableColliders(timeSeconds);
        }

        IReadOnlyList<SectionBox>? BestBounds() => _entries[2].Bounds ?? _entries[1].Bounds ?? _entries[0].Bounds;

        float? HologramProgress() => Visual.State switch
        {
            VisualState.Fetching => Visual.Progress,
            VisualState.Building or VisualState.Ready => 1f,
            VisualState.Failed or VisualState.Unavailable => 1f,
            _ => null,
        };

        void EnsurePlaceholder(float timeSeconds)
        {
            if (_hologram != null || timeSeconds - _firstSeen < PlaceholderDelaySeconds) return;
            IReadOnlyList<SectionBox>? bounds = BestBounds();
            IReadOnlyList<SectionBox> boxes = bounds ?? new[] { PuppetBounds.Default };
            _hologramHasRealBounds = bounds != null;
            _hologram = new Hologram(_color, Transforms(), boxes);
            SizeColliders(boxes);
        }

        List<Transform> Transforms() => _sections.ConvertAll(s => s.transform);

        void StartModel(int lod)
        {
            CancelPending();
            VisualEntry entry = _entries[lod];
            if (entry.Assets == null) return;
            IReadOnlyList<SectionBox>? bounds = entry.Bounds ?? BestBounds();
            if (bounds != null && (_colliders.Count == 0 || !_hologramHasRealBounds)) SizeColliders(bounds);

            var slot = new ModelSlot(entry, _sections);
            _pendingModel = slot;
            PuppetAssets assets = entry.Assets;
            IReadOnlyList<VisualPart> parts = assets.Package.Parts;
            int next = 0;
            slot.Job = () =>
            {
                if (Lost || slot.Disposed)
                {
                    slot.Job = null;
                    return false;
                }
                for (int end = Math.Min(parts.Count, next + PartsPerStep); next < end; next++) AddPart(slot, assets, parts[next]);
                if (next < parts.Count) return true;
                CompletePending(slot);
                return false;
            };
            _work.Add(slot.Job);
        }

        void CompletePending(ModelSlot slot)
        {
            slot.Job = null;
            if (_pendingModel != slot)
            {
                slot.Dispose(_work);
                return;
            }
            _pendingModel = null;
            ModelSlot? previous = _activeModel;
            _activeModel = slot;
            slot.SetVisible(true);
            if (_lastState != null) slot.ApplyLights(_lastState.Lights);
            ActiveDisplay = (DisplayLod)slot.Lod;
            previous?.Dispose(_work);
            _hologram?.FadeOut(Time.unscaledTime);
        }

        void CancelPending()
        {
            if (_pendingModel == null) return;
            _pendingModel.Dispose(_work);
            _pendingModel = null;
        }

        void AddPart(ModelSlot slot, PuppetAssets assets, VisualPart part)
        {
            if (part.Section >= slot.Containers.Count) return;
            var go = new GameObject(part.Name);
            go.transform.SetParent(slot.Containers[part.Section].transform, false);
            if (!ApplyMatrix(go.transform, part.Matrix))
            {
                UnityEngine.Object.Destroy(go);
                return;
            }
            go.AddComponent<MeshFilter>().sharedMesh = assets.Meshes[part.Mesh];
            var renderer = go.AddComponent<MeshRenderer>();
            var materials = new Material[part.Materials.Length];
            for (int i = 0; i < materials.Length; i++) materials[i] = assets.Materials[part.Materials[i]];
            renderer.sharedMaterials = materials;
            if (part.Light == null) return;
            LightFlags flag = ClassicBusLights.FlagOf(part.Light);
            if (flag == LightFlags.None) return;
            for (int i = 0; i < part.Materials.Length; i++)
            {
                Texture2D? lit = assets.LitTexture(part.Materials[i]);
                if (lit != null) slot.Lights.Add((renderer, i, flag, lit));
            }
        }

        // A matriz do pacote pode espelhar a peça (determinante negativo): a escala de X leva o sinal.
        static bool ApplyMatrix(Transform t, float[] m)
        {
            var c0 = new Vector3(m[0], m[1], m[2]);
            var c1 = new Vector3(m[4], m[5], m[6]);
            var c2 = new Vector3(m[8], m[9], m[10]);
            float sx = c0.magnitude, sy = c1.magnitude, sz = c2.magnitude;
            if (sx < 1e-6f || sy < 1e-6f || sz < 1e-6f) return false;
            Vector3 up = c1 / sy, forward = c2 / sz;
            if (Vector3.Cross(up, forward).sqrMagnitude < 1e-6f) return false;
            if (Vector3.Dot(Vector3.Cross(c0, c1), c2) < 0f)
            {
                sx = -sx;
                c0 = -c0;
            }
            t.localPosition = new Vector3(m[12], m[13], m[14]);
            t.localRotation = Quaternion.LookRotation(forward, up);
            t.localScale = new Vector3(sx, sy, sz);
            return true;
        }

        void SizeColliders(IReadOnlyList<SectionBox> boxes)
        {
            for (int s = 0; s < _sections.Count; s++)
            {
                SectionBox box = s < boxes.Count ? boxes[s] : PuppetBounds.Default;
                if (s >= _colliders.Count)
                {
                    var body = _sections[s].AddComponent<Rigidbody>();
                    body.isKinematic = true;
                    body.useGravity = false;
                    var collider = _sections[s].AddComponent<BoxCollider>();
                    collider.enabled = _collidersOn;
                    _colliders.Add(collider);
                }
                _colliders[s].center = LocalVehicleCapture.ToUnity(box.Center);
                _colliders[s].size = LocalVehicleCapture.ToUnity(box.Size);
            }
        }

        // Todos nascem no mesmo ponto do mapa: o colisor só liga quando nenhum corpo com física está dentro da caixa.
        void TryEnableColliders(float timeSeconds)
        {
            _nextClearCheck = timeSeconds + ClearCheckSeconds;
            if (_colliders.Count == 0) return;
            foreach (BoxCollider collider in _colliders)
            {
                if (collider == null || collider.WasCollected) return;
                Transform t = collider.transform;
                Vector3 half = Vector3.Scale(collider.size, t.lossyScale) * 0.5f;
                foreach (Collider other in Physics.OverlapBox(t.TransformPoint(collider.center), half, t.rotation))
                {
                    Rigidbody? body = other.attachedRigidbody;
                    if (body != null && !body.isKinematic) return;
                }
            }
            _collidersOn = true;
            foreach (BoxCollider collider in _colliders) collider.enabled = true;
        }

        public void Dispose()
        {
            CancelPending();
            _activeModel?.Dispose(_work);
            _activeModel = null;
            _mapMarker.Dispose();
            _passengers.Dispose();
            _hologram?.Destroy();
            _hologram = null;
            foreach (GameObject section in _sections)
                if (section != null && !section.WasCollected) UnityEngine.Object.Destroy(section);
            _sections.Clear();
            _colliders.Clear();
            ActiveDisplay = DisplayLod.Hidden;
        }

        /// <summary>Peças de um único nível (LOD0, LOD1 ou LOD2) agrupadas sob um container por seção, para trocar e destruir sem travar.</summary>
        sealed class ModelSlot
        {
            readonly VisualEntry _entry;
            LightFlags _appliedLights;
            bool _lightsApplied;

            internal ModelSlot(VisualEntry entry, IReadOnlyList<GameObject> sections)
            {
                _entry = entry;
                _entry.ActiveUsers++;
                for (int s = 0; s < sections.Count; s++)
                {
                    var container = new GameObject($"LOD{entry.Lod}_{s}");
                    container.SetActive(false);
                    container.transform.SetParent(sections[s].transform, false);
                    Containers.Add(container);
                }
            }

            internal int Lod => _entry.Lod;
            internal bool Visible { get; private set; }
            internal bool Disposed { get; private set; }
            internal Func<bool>? Job { get; set; }
            internal List<GameObject> Containers { get; } = new();
            internal List<(Renderer Renderer, int Slot, LightFlags Flag, Texture2D Lit)> Lights { get; } = new();

            internal void SetVisible(bool visible)
            {
                if (Visible == visible) return;
                Visible = visible;
                foreach (GameObject container in Containers)
                    if (container != null && !container.WasCollected) container.SetActive(visible);
            }

            internal void ApplyLights(LightFlags lights)
            {
                if (_lightsApplied && lights == _appliedLights) return;
                foreach ((Renderer renderer, int slot, LightFlags flag, Texture2D lit) in Lights)
                {
                    if (renderer == null || renderer.WasCollected) continue;
                    bool on = (lights & flag) != 0;
                    bool was = _lightsApplied && (_appliedLights & flag) != 0;
                    if (on == was) continue;
                    var block = new MaterialPropertyBlock();
                    if (on) block.SetTexture("_MainTex", lit);
                    renderer.SetPropertyBlock(block, slot);
                }
                _appliedLights = lights;
                _lightsApplied = true;
            }

            internal void Dispose(FrameBudgetQueue work)
            {
                if (Disposed) return;
                Disposed = true;
                if (Job != null) work.Remove(Job);
                Job = null;
                foreach (GameObject container in Containers)
                    if (container != null && !container.WasCollected) UnityEngine.Object.Destroy(container);
                Containers.Clear();
                Lights.Clear();
                _entry.ActiveUsers = Math.Max(0, _entry.ActiveUsers - 1);
            }
        }
    }
}
