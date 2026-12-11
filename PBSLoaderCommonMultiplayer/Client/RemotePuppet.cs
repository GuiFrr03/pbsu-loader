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
    /// o <see cref="Hologram"/> até o LOD2 montar e então as peças do pacote, com as luzes pelo estado recebido.
    /// </summary>
    internal sealed class RemotePuppet : IDisposable
    {
        const int PartsPerStep = 24;
        // Pacote em cache monta em poucos quadros; o holograma só aparece se a espera passar disto, para não piscar.
        const float PlaceholderDelaySeconds = 0.25f;
        const float ClearCheckSeconds = 0.5f;

        readonly RemotePlayer _player;
        readonly VisualEntry _visual;
        readonly MapAnchor _anchor;
        readonly FrameBudgetQueue _work;
        readonly List<GameObject> _sections = new();
        readonly List<BoxCollider> _colliders = new();
        readonly List<(Renderer Renderer, int Slot, LightFlags Flag, Texture2D Lit)> _lights = new();
        readonly List<Renderer> _modelRenderers = new();
        readonly Color _color;
        Hologram? _hologram;
        bool _hologramHasRealBounds;
        Func<bool>? _modelJob;
        float _firstSeen = -1f;
        float _nextClearCheck;
        bool _collidersOn;
        LightFlags _appliedLights;
        bool _lightsApplied;

        internal RemotePuppet(RemotePlayer player, VisualEntry visual, MapAnchor anchor, FrameBudgetQueue work)
        {
            _player = player;
            _visual = visual;
            _anchor = anchor;
            _work = work;
            _color = ColorOf(player.Id);
            int count = Math.Max(1, (int)player.Vehicle.SectionCount);
            for (int s = 0; s < count; s++)
            {
                var section = new GameObject($"PBSLoaderCommonMultiplayer.Jogador_{player.Id}_{s}");
                section.SetActive(false);
                _sections.Add(section);
            }
        }

        internal RemotePlayer Player => _player;

        internal VisualEntry Visual => _visual;

        internal PuppetStage Stage { get; private set; }

        /// <summary>Primeira seção, ou null depois do <see cref="Dispose"/> ou da troca de cena.</summary>
        internal Transform? Root => _sections.Count > 0 && _sections[0] != null && !_sections[0].WasCollected ? _sections[0].transform : null;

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

        internal void Update(long nowMs, float timeSeconds, float deltaSeconds, bool animate, bool holdPlaceholder)
        {
            InterpolatedState? state = _player.Motion.Sample(nowMs);
            if (state == null) return;
            if (_firstSeen < 0f)
            {
                _firstSeen = timeSeconds;
                foreach (GameObject section in _sections) section.SetActive(true);
            }
            Pose(state);
            Advance(timeSeconds, holdPlaceholder);
            _hologram?.Update(HologramProgress(), _visual.State == VisualState.Failed, animate, timeSeconds, deltaSeconds);
            if (_hologram is { Gone: true }) _hologram = null;
            if (Stage == PuppetStage.Model) ApplyLights(state.Lights);
            if (!_collidersOn && timeSeconds >= _nextClearCheck) TryEnableColliders(timeSeconds);
        }

        void Pose(InterpolatedState state)
        {
            for (int s = 0; s < _sections.Count && s < state.Sections.Count; s++)
            {
                SectionPose pose = state.Sections[s];
                _sections[s].transform.SetPositionAndRotation(
                    _anchor.ToWorld(LocalVehicleCapture.ToUnity(pose.Position)), LocalVehicleCapture.ToUnity(pose.Rotation));
            }
            Camera? camera = Camera.main;
            if (camera != null) DistanceToCamera = Vector3.Distance(camera.transform.position, _sections[0].transform.position);
        }

        void Advance(float timeSeconds, bool holdPlaceholder)
        {
            if (Stage == PuppetStage.Waiting && (_visual.State != VisualState.Ready || holdPlaceholder) && timeSeconds - _firstSeen >= PlaceholderDelaySeconds)
                ShowPlaceholder();
            if (Stage == PuppetStage.Waiting && _visual.State == VisualState.Ready && !holdPlaceholder) StartModel();
            if (Stage == PuppetStage.Placeholder)
            {
                if (_visual.Bounds != null && !_hologramHasRealBounds)
                {
                    _hologramHasRealBounds = true;
                    _hologram!.Rebuild(Transforms(), _visual.Bounds);
                    SizeColliders(_visual.Bounds);
                }
                if (_visual.State == VisualState.Ready && !holdPlaceholder) StartModel();
            }
        }

        float? HologramProgress() => _visual.State switch
        {
            VisualState.Fetching => _visual.Progress,
            VisualState.Building or VisualState.Ready => 1f,
            VisualState.Failed or VisualState.Unavailable => 1f,
            _ => null,
        };

        void ShowPlaceholder()
        {
            Stage = PuppetStage.Placeholder;
            IReadOnlyList<SectionBox> boxes = _visual.Bounds ?? new[] { PuppetBounds.Default };
            _hologramHasRealBounds = _visual.Bounds != null;
            _hologram = new Hologram(_color, Transforms(), boxes);
            SizeColliders(boxes);
        }

        List<Transform> Transforms() => _sections.ConvertAll(s => s.transform);

        void StartModel()
        {
            Stage = PuppetStage.Building;
            if (_colliders.Count == 0 || !_hologramHasRealBounds) SizeColliders(_visual.Bounds!);
            PuppetAssets assets = _visual.Assets!;
            IReadOnlyList<VisualPart> parts = assets.Package.Parts;
            int next = 0;
            _modelJob = () =>
            {
                if (Lost)
                {
                    _modelJob = null;
                    return false;
                }
                for (int end = Math.Min(parts.Count, next + PartsPerStep); next < end; next++) AddPart(assets, parts[next]);
                if (next < parts.Count) return true;
                Reveal();
                return false;
            };
            _work.Add(_modelJob);
        }

        void AddPart(PuppetAssets assets, VisualPart part)
        {
            if (part.Section >= _sections.Count) return;
            var go = new GameObject(part.Name);
            go.transform.SetParent(_sections[part.Section].transform, false);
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
            renderer.enabled = false;
            _modelRenderers.Add(renderer);
            if (part.Light == null) return;
            LightFlags flag = ClassicBusLights.FlagOf(part.Light);
            if (flag == LightFlags.None) return;
            for (int i = 0; i < part.Materials.Length; i++)
            {
                Texture2D? lit = assets.LitTexture(part.Materials[i]);
                if (lit != null) _lights.Add((renderer, i, flag, lit));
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

        void Reveal()
        {
            _modelJob = null;
            Stage = PuppetStage.Model;
            foreach (Renderer renderer in _modelRenderers)
                if (renderer != null && !renderer.WasCollected) renderer.enabled = true;
            _hologram?.FadeOut(Time.unscaledTime);
        }

        void ApplyLights(LightFlags lights)
        {
            if (_lightsApplied && lights == _appliedLights) return;
            foreach ((Renderer renderer, int slot, LightFlags flag, Texture2D lit) in _lights)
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
            if (_modelJob != null) _work.Remove(_modelJob);
            _modelJob = null;
            _hologram?.Destroy();
            _hologram = null;
            foreach (GameObject section in _sections)
                if (section != null && !section.WasCollected) UnityEngine.Object.Destroy(section);
            _sections.Clear();
            _colliders.Clear();
            _lights.Clear();
            _modelRenderers.Clear();
        }
    }
}
