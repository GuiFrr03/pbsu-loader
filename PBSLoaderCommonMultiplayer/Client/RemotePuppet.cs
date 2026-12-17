using System;
using System.Collections.Generic;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonUtils.Veiculos;
using UnityEngine;
using UnityEngine.Rendering;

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

        /// <summary>Piso e parede do ônibus podem vir achatados; a física do Unity precisa de alguma espessura.</summary>
        const float MinColliderThickness = 0.05f;

        const float LayoutColliderMarginMetres = 1.5f;

        readonly RemotePlayer _player;
        readonly VisualEntry[] _entries;
        readonly SkinEntry? _skin;
        SignEntry? _sign;
        readonly MapAnchor _anchor;
        readonly FrameBudgetQueue _work;
        readonly List<GameObject> _sections = new();
        readonly List<BoxCollider> _colliders = new();
        bool _usesVehicleColliders;
        VehicleLayout? _pendingLayout;
        readonly GenericPassengers _passengers;
        readonly PuppetMapMarker _mapMarker;
        readonly PuppetAudio _audio;
        readonly Color _color;
        readonly SpawnProtectionState _protection = new();

        Hologram? _hologram;
        bool _hologramHasRealBounds;
        ModelSlot? _activeModel;
        ModelSlot? _pendingModel;
        InterpolatedState? _lastState;
        System.Numerics.Vector3? _lastMapPos;
        float _lastPoseTime;
        float _firstSeen = -1f;
        float _nextClearCheck;
        bool _collidersOn;
        bool _castShadows;

        internal RemotePuppet(RemotePlayer player, VisualEntry[] entries, SkinEntry? skin, SignEntry? sign,
            PuppetAudioLibrary audioLibrary, MapAnchor anchor, FrameBudgetQueue work)
        {
            _player = player;
            Vehicle = player.Vehicle;
            _entries = entries;
            _skin = skin;
            _sign = sign;
            if (_skin != null) _skin.ActiveUsers++;
            if (_sign != null) _sign.ActiveUsers++;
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
            SectionTransforms = Transforms();
            _mapMarker = new PuppetMapMarker(_sections[0].transform, _color);
            _audio = new PuppetAudio(audioLibrary, player.Vehicle.VehicleId, _sections[_sections.Count - 1].transform, _sections[0].transform);
        }

        internal RemotePlayer Player => _player;

        internal VehicleChoice Vehicle { get; }

        internal VisualEntry Visual => _entries[2].State == VisualState.Unavailable && _entries[0].State != VisualState.Unavailable
            ? _entries[0]
            : _entries[2];

        internal SkinEntry? Skin => _skin;

        internal SignEntry? Sign => _sign;

        internal void SetSign(SignEntry? sign)
        {
            if (_sign == sign) return;
            if (_sign != null) _sign.ActiveUsers = Math.Max(0, _sign.ActiveUsers - 1);
            _sign = sign;
            if (_sign != null) _sign.ActiveUsers++;
            _activeModel?.ResetSign();
        }

        internal bool HasAppliedSkin => _activeModel?.SkinApplied == true;

        internal bool HasAppliedSign => _sign != null && _activeModel?.AppliedSign == _sign;

        internal VisualEntry Entry(int lod) => _entries[lod];

        internal bool HasReady(int lod) => _entries[lod].State == VisualState.Ready && _entries[lod].Assets != null;

        internal DisplayLod ActiveDisplay { get; private set; } = DisplayLod.Hidden;

        internal DisplayLod DesiredDisplay { get; private set; } = DisplayLod.Hidden;

        /// <summary>Falso enquanto o fantoche está sob proteção de spawn/teleporte (modo sem colisão).</summary>
        internal bool CollidersEnabled => _collidersOn;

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

        /// <summary>Peças e sombras que o modelo ativo põe na tela agora (zero se oculto ou só holograma).</summary>
        internal PuppetLoad Load => _activeModel is { Visible: true } model
            ? new PuppetLoad(ActiveDisplay, model.RendererCount, model.ShadowCasterCount)
            : new PuppetLoad(ActiveDisplay, 0, 0);

        internal IReadOnlyList<Transform> SectionTransforms { get; }

        internal bool DoorsOpen => _lastState is { DoorsOpenMask: not 0 };

        /// <summary>Bancos da lista do motorista ainda livres, para os passageiros genéricos do LOD0; null usa a grade.</summary>
        internal IReadOnlyList<SeatPlace>? PassengerSeats { get; set; }

        /// <summary>Distância no chão de um ponto do mundo até a carroceria (caixa das malhas de alguma seção).</summary>
        internal float HorizontalDistanceTo(Vector3 world)
        {
            IReadOnlyList<SectionBox> boxes = BestBounds() ?? new[] { PuppetBounds.Default };
            float best = float.MaxValue;
            for (int s = 0; s < _sections.Count && s < boxes.Count; s++)
            {
                Transform t = _sections[s].transform;
                Vector3 local = Quaternion.Inverse(t.rotation) * (world - t.position);
                best = Math.Min(best, PuppetBounds.HorizontalDistance(boxes[s], LocalVehicleCapture.ToNumerics(local)));
            }
            return best;
        }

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

        internal void DisableColliders(float timeSeconds, float graceSeconds)
        {
            _protection.Trigger(timeSeconds, graceSeconds);
            _nextClearCheck = timeSeconds + ClearCheckSeconds;
            if (!_collidersOn) return;
            _collidersOn = false;
            foreach (BoxCollider collider in _colliders)
                if (collider != null && !collider.WasCollected) collider.enabled = false;
        }

        internal void UpdatePose(long nowMs, float timeSeconds)
        {
            InterpolatedState? state = _player.Motion.Sample(nowMs);
            if (state == null) return;
            _lastState = state;
            if (_firstSeen < 0f)
            {
                _firstSeen = timeSeconds;
                _protection.Trigger(timeSeconds, SpawnProtection.RemoteGraceSeconds);
                foreach (GameObject section in _sections) section.SetActive(true);
            }
            if (state.Sections.Count > 0)
            {
                System.Numerics.Vector3 mapPos = state.Sections[0].Position;
                if (_lastMapPos is { } prev && SpawnProtection.IsTeleportJump(prev, mapPos, timeSeconds - _lastPoseTime))
                    DisableColliders(timeSeconds, SpawnProtection.RemoteGraceSeconds);
                _lastMapPos = mapPos;
                _lastPoseTime = timeSeconds;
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

        internal void ApplyLod(LodDecision decision, float timeSeconds, float deltaSeconds, bool animate, bool holdPlaceholder,
            bool localProtected = false, bool castShadows = false)
        {
            if (_lastState == null) return;
            _castShadows = castShadows;
            _activeModel?.SetShadows(castShadows);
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
                VisualEntry entry = _entries[lod];
                bool activeMatches = _activeModel != null
                    && _activeModel.Lod == lod
                    && entry.Assets != null
                    && ReferenceEquals(_activeModel.Assets, entry.Assets);
                if (activeMatches)
                {
                    CancelPending();
                    _activeModel!.SetVisible(true);
                    _hologram?.FadeOut(timeSeconds);
                    ActiveDisplay = target;
                }
                else
                {
                    if (_activeModel != null && !ReferenceEquals(_activeModel.Assets, _entries[_activeModel.Lod].Assets))
                    {
                        _activeModel.Dispose(_work);
                        _activeModel = null;
                    }
                    if (_activeModel == null) EnsurePlaceholder(timeSeconds);
                    if (_pendingModel == null || _pendingModel.Lod != lod || !ReferenceEquals(_pendingModel.Assets, entry.Assets))
                        StartModel(lod);
                }
            }

            IReadOnlyList<SectionBox>? bounds = BestBounds();
            if (_pendingLayout != null && bounds != null) UseLayoutColliders(bounds);
            if (_hologram != null && bounds != null && !_hologramHasRealBounds)
            {
                _hologramHasRealBounds = true;
                _hologram.Rebuild(Transforms(), bounds);
                SizeColliders(bounds);
            }
            _hologram?.Update(HologramProgress(), Visual.State == VisualState.Failed, animate, timeSeconds, deltaSeconds);
            if (_hologram is { Gone: true }) _hologram = null;

            float clampedDt = Math.Min(Math.Max(0f, deltaSeconds), 0.1f);
            if (_activeModel != null && _activeModel.Visible)
            {
                if (!_activeModel.SkinApplied && _skin is { State: SkinState.Ready, Textures: { Count: > 0 } textures })
                    _activeModel.ApplySkin(textures);
                if (_sign is { State: SignState.Ready })
                {
                    _activeModel.ApplySign(_sign, timeSeconds);
                    if (ActiveDisplay == DisplayLod.Lod0) _activeModel.ScrollSigns(timeSeconds);
                }
                _activeModel.ApplyLights(_lastState.Lights);
                _activeModel.UpdateAnimations(clampedDt, _lastState, _sections, DistanceToCamera);
            }
            _audio.Update(_lastState, ActiveDisplay, DistanceToCamera, timeSeconds, clampedDt);
            _passengers.Update(_lastState.Passengers, ActiveDisplay == DisplayLod.Lod0, Transforms(), bounds, PassengerSeats);
            if (localProtected)
            {
                if (_collidersOn) DisableColliders(timeSeconds, 0f);
                _nextClearCheck = timeSeconds + ClearCheckSeconds;
            }
            else if (!_collidersOn && timeSeconds >= _nextClearCheck)
            {
                TryEnableColliders(timeSeconds, localProtected);
            }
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

            var slot = new ModelSlot(entry, entry.Assets, _sections);
            _pendingModel = slot;
            PuppetAssets assets = entry.Assets;
            IReadOnlyList<VisualPart> parts = assets.Package.Parts;
            Dictionary<int, int> wiperRestFrames = ClassicBusParts.WiperRestFrames(parts.Select(p => p.Name));
            (bool remapHeadlessWheels, float? joint1Z, float? joint2Z) = InferHeadlessJointSplits(assets);
            int next = 0;
            slot.Job = () =>
            {
                if (Lost || slot.Disposed)
                {
                    slot.Job = null;
                    return false;
                }
                for (int end = Math.Min(parts.Count, next + PartsPerStep); next < end; next++)
                    AddPart(slot, assets, next, parts[next], wiperRestFrames, remapHeadlessWheels, joint1Z, joint2Z);
                if (next < parts.Count) return true;
                CompletePending(slot);
                return false;
            };
            _work.Add(slot.Job, "peças do fantoche");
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
            slot.FinalizeRigs();
            ModelSlot? previous = _activeModel;
            _activeModel = slot;
            slot.SetShadows(_castShadows);
            slot.SetVisible(true);
            if (_skin is { State: SkinState.Ready, Textures: { Count: > 0 } textures }) slot.ApplySkin(textures);
            if (_sign is { State: SignState.Ready }) slot.ApplySign(_sign, Time.unscaledTime);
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

        void AddPart(ModelSlot slot, PuppetAssets assets, int partIndex, VisualPart part, IReadOnlyDictionary<int, int> wiperRestFrames,
            bool remapHeadlessWheels, float? joint1Z, float? joint2Z)
        {
            if (part.Section >= slot.Containers.Count) return;
            // Oculta camadas de chuva e quadros extras de limpador também em pacotes já exportados antes da correção.
            if (ClassicBusParts.ShouldHideOnPuppet(part.Name, wiperRestFrames)) return;

            int section = part.Section;
            // Compatibilidade com pacotes headless antigos que deixaram rodas do vagão traseiro (_wheel_rl2_, _wheel_rr3_) na seção 0.
            if (remapHeadlessWheels && section == 0 && ClassicBusParts.IsWheelRelated(part.Name) && part.Mesh < assets.Meshes.Length)
            {
                Mesh? wheelMesh = assets.Meshes[part.Mesh];
                float centerZ = wheelMesh != null ? TransformZ(wheelMesh.bounds.center, part.Matrix) : float.NaN;
                int inferred = ClassicBusParts.InferPartSection(part.Name, centerZ, slot.Containers.Count, joint1Z, joint2Z);
                if (inferred > 0 && inferred < slot.Containers.Count) section = inferred;
            }

            var materials = new Material[part.Materials.Length];
            for (int i = 0; i < materials.Length; i++) materials[i] = assets.Materials[part.Materials[i]];

            Renderer renderer;
            if (assets.ArticulationMesh(partIndex) is { } art && art.Info.RearSection < _sections.Count)
            {
                var go = new GameObject(part.Name);
                go.transform.SetParent(slot.Containers[art.Info.FrontSection].transform, false);
                SkinnedMeshRenderer skinned = go.AddComponent<SkinnedMeshRenderer>();
                skinned.sharedMesh = art.Mesh;
                skinned.sharedMaterials = materials;
                skinned.bones = new[] { _sections[art.Info.FrontSection].transform, _sections[art.Info.RearSection].transform };
                skinned.rootBone = _sections[art.Info.FrontSection].transform;
                skinned.quality = SkinQuality.Bone2;
                skinned.updateWhenOffscreen = true;
                renderer = skinned;
                slot.AddRenderer(renderer, MaxComponent(art.Mesh.bounds.size));
            }
            else
            {
                var go = new GameObject(part.Name);
                go.transform.SetParent(slot.Containers[section].transform, false);
                if (!ApplyMatrix(go.transform, part.Matrix))
                {
                    UnityEngine.Object.Destroy(go);
                    return;
                }
                Mesh? mesh = assets.Meshes[part.Mesh];
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                MeshRenderer meshRenderer = go.AddComponent<MeshRenderer>();
                meshRenderer.sharedMaterials = materials;
                renderer = meshRenderer;
                float extent = mesh != null ? MaxComponent(Vector3.Scale(mesh.bounds.size, AbsScale(go.transform.localScale))) : 0f;
                slot.AddRenderer(renderer, extent);

                if (ClassicBusParts.WheelOf(part.Name) is { } wheel)
                    slot.Wheels.Register(section, wheel, go.transform);
                else if (ClassicBusParts.DoorOf(part.Name) is { } door)
                    slot.Doors.Register(section, door, go.transform);
            }

            DisplaySlot display = ClassicBusParts.DisplayOf(part.Name);
            if (display != DisplaySlot.None)
                slot.Displays.Add((renderer, display, renderer.sharedMaterials, ModelSlot.MainTextureTiling(materials)));

            string? skinSlot = ClassicBusParts.SkinSlotOf(part.Name);
            if (skinSlot != null)
            {
                for (int i = 0; i < materials.Length; i++)
                {
                    bool hasBaseColor = materials[i] != null && materials[i].HasProperty("_baseColorTexture");
                    slot.Skins.Add((renderer, i, skinSlot, hasBaseColor));
                }
            }

            if (part.Light == null) return;
            LightFlags flag = ClassicBusLights.FlagOf(part.Light);
            if (flag == LightFlags.None) return;
            for (int i = 0; i < part.Materials.Length; i++)
            {
                Material? lit = assets.LitMaterial(part.Materials[i]);
                if (lit != null) slot.AddLight(renderer, i, flag, materials[i], lit);
            }
        }

        static (bool Remap, float? Joint1Z, float? Joint2Z) InferHeadlessJointSplits(PuppetAssets assets)
        {
            IReadOnlyList<VisualSection> sections = assets.Package.Sections;
            if (sections.Count < 2) return (false, null, null);
            for (int s = 1; s < sections.Count; s++)
            {
                if (!IsIdentityMatrix(sections[s].RestMatrix)) return (false, null, null);
            }

            float[] minZ = { float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity };
            float[] maxZ = { float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity };
            foreach (VisualPart part in assets.Package.Parts)
            {
                if (part.Section < 0 || part.Section >= 3 || part.Mesh < 0 || part.Mesh >= assets.Meshes.Length) continue;
                if (ClassicBusParts.IsWheelRelated(part.Name) || ClassicBusParts.ArticulationOf(part.Name) != null) continue;
                Mesh? mesh = assets.Meshes[part.Mesh];
                if (mesh == null) continue;
                Bounds b = mesh.bounds;
                Vector3 c = b.center;
                Vector3 e = b.extents;
                for (int dx = -1; dx <= 1; dx += 2)
                for (int dy = -1; dy <= 1; dy += 2)
                for (int dz = -1; dz <= 1; dz += 2)
                {
                    float z = TransformZ(new Vector3(c.x + dx * e.x, c.y + dy * e.y, c.z + dz * e.z), part.Matrix);
                    if (z < minZ[part.Section]) minZ[part.Section] = z;
                    if (z > maxZ[part.Section]) maxZ[part.Section] = z;
                }
            }

            float? joint1Z = float.IsFinite(minZ[0]) && float.IsFinite(maxZ[1]) ? (minZ[0] + maxZ[1]) * 0.5f : null;
            float? joint2Z = sections.Count >= 3 && float.IsFinite(minZ[1]) && float.IsFinite(maxZ[2]) ? (minZ[1] + maxZ[2]) * 0.5f : null;
            return (true, joint1Z, joint2Z);
        }

        static bool IsIdentityMatrix(float[] m)
        {
            if (m.Length != 16) return false;
            for (int i = 0; i < 16; i++)
            {
                float expected = (i % 5 == 0) ? 1f : 0f;
                if (MathF.Abs(m[i] - expected) > 1e-3f) return false;
            }
            return true;
        }

        static float MaxComponent(Vector3 v) => Math.Max(v.x, Math.Max(v.y, v.z));

        static Vector3 AbsScale(Vector3 s) => new(Math.Abs(s.x), Math.Abs(s.y), Math.Abs(s.z));

        static float TransformZ(Vector3 point, float[] m) =>
            m[2] * point.x + m[6] * point.y + m[10] * point.z + m[14];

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

        /// <summary>
        /// Colisores reais do ônibus do outro jogador no lugar da caixa calculada pelas malhas do pacote visual. Só entram
        /// depois que a caixa das malhas é conhecida, e só os que cabem nela.
        /// </summary>
        internal void ApplyLayout(VehicleLayout layout)
        {
            if (layout.Colliders.Count == 0 || !layout.FitsSections(_sections.Count)) return;
            _pendingLayout = layout;
            if (BestBounds() is { } bounds) UseLayoutColliders(bounds);
        }

        internal int RejectedColliders { get; private set; }

        void UseLayoutColliders(IReadOnlyList<SectionBox> bounds)
        {
            VehicleLayout layout = _pendingLayout!;
            _pendingLayout = null;
            List<ColliderBox> plausible = layout.Colliders
                .Where(c => SectionSpace.FitsMeshBounds(c, bounds, LayoutColliderMarginMetres))
                .ToList();
            RejectedColliders = layout.Colliders.Count - plausible.Count;
            if (RejectedColliders > 0)
                MelonLoader.MelonLogger.Warning($"[Multiplayer] {_player.Name}: {RejectedColliders} colisor(es) maior(es) que o ônibus ignorado(s)");
            if (plausible.Count == 0) return;
            // As caixas novas podem já tocar o ônibus local: nascem desligadas e passam pela mesma checagem de sobreposição.
            if (_collidersOn) DisableColliders(Time.unscaledTime, 0f);
            foreach (BoxCollider old in _colliders)
                if (old != null && !old.WasCollected) UnityEngine.Object.Destroy(old);
            _colliders.Clear();
            foreach (ColliderBox box in plausible)
            {
                GameObject section = _sections[box.Section];
                EnsureKinematicBody(section);
                var collider = section.AddComponent<BoxCollider>();
                collider.enabled = _collidersOn;
                collider.center = LocalVehicleCapture.ToUnity(box.Center);
                collider.size = Vector3.Max(LocalVehicleCapture.ToUnity(box.Size), Vector3.one * MinColliderThickness);
                _colliders.Add(collider);
            }
            _usesVehicleColliders = true;
        }

        internal bool UsesVehicleColliders => _usesVehicleColliders;

        internal int ColliderCount => _colliders.Count;

        static void EnsureKinematicBody(GameObject section)
        {
            if (section.GetComponent<Rigidbody>() != null) return;
            var body = section.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;
        }

        void SizeColliders(IReadOnlyList<SectionBox> boxes)
        {
            if (_usesVehicleColliders) return;
            for (int s = 0; s < _sections.Count; s++)
            {
                SectionBox box = s < boxes.Count ? boxes[s] : PuppetBounds.Default;
                if (s >= _colliders.Count)
                {
                    EnsureKinematicBody(_sections[s]);
                    var collider = _sections[s].AddComponent<BoxCollider>();
                    collider.enabled = _collidersOn;
                    _colliders.Add(collider);
                }
                _colliders[s].center = LocalVehicleCapture.ToUnity(box.Center);
                _colliders[s].size = LocalVehicleCapture.ToUnity(box.Size);
            }
        }

        // Todos nascem no mesmo ponto e podem usar câmera livre: o colisor só liga depois do período de graça e quando
        // nenhum corpo dinâmico (ônibus local) estiver dentro da caixa expandida pela margem de segurança.
        void TryEnableColliders(float timeSeconds, bool localProtected)
        {
            _nextClearCheck = timeSeconds + ClearCheckSeconds;
            if (_colliders.Count == 0 || localProtected || _protection.IsInGracePeriod(timeSeconds)) return;
            if (!Veiculo.Existe || Veiculo.Raiz == null || Veiculo.Raiz.WasCollected) return;

            bool overlapping = false;
            var margin = new Vector3(
                SpawnProtection.ClearMarginHorizontalMetres,
                SpawnProtection.ClearMarginVerticalMetres,
                SpawnProtection.ClearMarginHorizontalMetres);

            foreach (BoxCollider collider in _colliders)
            {
                if (collider == null || collider.WasCollected) return;
                Transform t = collider.transform;
                Vector3 half = Vector3.Scale(collider.size, t.lossyScale) * 0.5f + margin;
                foreach (Collider other in Physics.OverlapBox(t.TransformPoint(collider.center), half, t.rotation, ~0, QueryTriggerInteraction.Ignore))
                {
                    if (other == null || other.WasCollected) continue;
                    Rigidbody? body = other.attachedRigidbody;
                    if (body != null && !body.isKinematic)
                    {
                        overlapping = true;
                        break;
                    }
                }
                if (overlapping) break;
            }

            if (!_protection.CanEnableColliders(timeSeconds, localProtected, overlapping)) return;
            _collidersOn = true;
            foreach (BoxCollider collider in _colliders)
                if (collider != null && !collider.WasCollected) collider.enabled = true;
        }

        bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_skin != null) _skin.ActiveUsers = Math.Max(0, _skin.ActiveUsers - 1);
            if (_sign != null) _sign.ActiveUsers = Math.Max(0, _sign.ActiveUsers - 1);
            CancelPending();
            _activeModel?.Dispose(_work);
            _activeModel = null;
            _audio.Dispose();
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
            readonly PuppetAssets _assets;
            readonly Dictionary<(IntPtr Pointer, int Slot), (Texture2D Texture, bool HasBaseColor)> _appliedSkins = new();
            readonly Dictionary<(IntPtr Pointer, int Slot), LightFlags> _lightSlots = new();
            LightFlags _appliedLights;
            bool _lightsApplied;
            SignEntry? _appliedSign;

            internal SignEntry? AppliedSign => _appliedSign;
            int _appliedSignFrame = -1;
            // Velocidade de LetreiroRolante1 no jogo (uvAnimationRate padrão), em UV por segundo.
            const float ScrollUvPerSecond = 0.05f;
            static readonly int MainTexSt = Shader.PropertyToID("_MainTex_ST");
            MaterialPropertyBlock? _signBlock;
            readonly List<(Renderer Renderer, Vector4 Tiling)> _scrolling = new();
            readonly List<Renderer> _shadowCandidates = new();
            bool _shadowsOn;

            internal ModelSlot(VisualEntry entry, PuppetAssets assets, IReadOnlyList<GameObject> sections)
            {
                _entry = entry;
                _assets = assets;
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
            internal PuppetAssets Assets => _assets;
            internal bool Visible { get; private set; }
            internal bool Disposed { get; private set; }
            internal bool SkinApplied { get; private set; }
            internal Func<bool>? Job { get; set; }
            internal List<GameObject> Containers { get; } = new();
            internal List<(Renderer Renderer, int Slot, LightFlags Flag, Material Unlit, Material Lit)> Lights { get; } = new();
            internal List<(Renderer Renderer, int Slot, string SkinSlot, bool HasBaseColor)> Skins { get; } = new();
            internal List<(Renderer Renderer, DisplaySlot Slot, Material[] Original, Vector4 Tiling)> Displays { get; } = new();
            internal PuppetWheels Wheels { get; } = new();
            internal PuppetDoors Doors { get; } = new();
            internal int RendererCount { get; private set; }
            internal int ShadowCasterCount => _shadowsOn ? _shadowCandidates.Count : 0;

            /// <summary>Registra a peça criada; toda peça nasce sem sombra e só as grandes entram no <see cref="SetShadows"/>.</summary>
            internal void AddRenderer(Renderer renderer, float largestExtentMetres)
            {
                RendererCount++;
                bool candidate = PuppetShadowPolicy.IsShadowCandidate(largestExtentMetres);
                if (candidate) _shadowCandidates.Add(renderer);
                renderer.shadowCastingMode = candidate && _shadowsOn ? ShadowCastingMode.On : ShadowCastingMode.Off;
            }

            internal void SetShadows(bool on)
            {
                if (_shadowsOn == on) return;
                _shadowsOn = on;
                ShadowCastingMode mode = on ? ShadowCastingMode.On : ShadowCastingMode.Off;
                foreach (Renderer renderer in _shadowCandidates)
                    if (renderer != null && !renderer.WasCollected) renderer.shadowCastingMode = mode;
            }

            internal void FinalizeRigs()
            {
                Wheels.FinalizeRig(Containers);
                Doors.FinalizeRig(Containers);
            }

            internal void ResetSign()
            {
                _appliedSign = null;
                _appliedSignFrame = -1;
                _scrolling.Clear();
            }

            internal void ApplySign(SignEntry sign, float timeSeconds)
            {
                if (Displays.Count == 0) return;
                int frameCount = sign.FrontFrames?.Length ?? 0;
                int frame = frameCount > 1 ? ((int)(timeSeconds / 3.5f)) % frameCount : 0;
                if (_appliedSign == sign && _appliedSignFrame == frame) return;
                _appliedSign = sign;
                _appliedSignFrame = frame;

                Material? frontMat = frameCount > 0 ? sign.FrontFrames![frame] : null;
                _scrolling.Clear();
                foreach ((Renderer renderer, DisplaySlot slot, Material[] original, Vector4 tiling) in Displays)
                {
                    if (renderer == null || renderer.WasCollected) continue;
                    Material? chosen = slot == DisplaySlot.FrontDigital
                        ? frontMat
                        : sign.SlotMaterials.TryGetValue(slot, out Material? m) ? m : null;
                    if (chosen == null || chosen.WasCollected)
                    {
                        // A linha não tem imagem para esta classe: volta a textura do próprio ônibus, como o jogo faz.
                        renderer.sharedMaterials = original;
                        renderer.SetPropertyBlock(EmptyBlock());
                        // O original é o material apagado; as peças acesas voltam no ApplyLights deste mesmo quadro.
                        _lightsApplied = false;
                        continue;
                    }
                    Material[] mats = new Material[original.Length];
                    for (int i = 0; i < mats.Length; i++) mats[i] = chosen;
                    renderer.sharedMaterials = mats;
                    SetTiling(renderer, slot, tiling, timeSeconds);
                    if (IsScroll(slot)) _scrolling.Add((renderer, tiling));
                }
            }

            /// <summary>Desliza a imagem dos letreiros rolantes, como o LetreiroRolante1 do jogo faz a cada quadro.</summary>
            internal void ScrollSigns(float timeSeconds)
            {
                foreach ((Renderer renderer, Vector4 tiling) in _scrolling)
                    if (renderer != null && !renderer.WasCollected) SetTiling(renderer, DisplaySlot.Scroll1, tiling, timeSeconds);
            }

            static bool IsScroll(DisplaySlot slot) => slot is DisplaySlot.Scroll1 or DisplaySlot.Scroll2 or DisplaySlot.Scroll3;

            // O jogo só troca a textura do material da peça, então a repetição que o modelo dá à imagem continua valendo;
            // o material do letreiro é um só para todos os ônibus, e a repetição de cada peça vai no bloco de propriedades.
            void SetTiling(Renderer renderer, DisplaySlot slot, Vector4 tiling, float timeSeconds)
            {
                _signBlock ??= new MaterialPropertyBlock();
                if (IsScroll(slot))
                {
                    tiling.z = timeSeconds * ScrollUvPerSecond % 1f;
                    tiling.w = 0f;
                }
                _signBlock.SetVector(MainTexSt, tiling);
                renderer.SetPropertyBlock(_signBlock);
            }

            static MaterialPropertyBlock EmptyBlock() => new();

            internal static Vector4 MainTextureTiling(Material[] materials)
            {
                Material? first = materials.FirstOrDefault(m => m != null && m.HasProperty("_MainTex"));
                if (first == null) return new Vector4(1f, 1f, 0f, 0f);
                Vector2 scale = first.mainTextureScale, offset = first.mainTextureOffset;
                return new Vector4(scale.x, scale.y, offset.x, offset.y);
            }

            internal void UpdateAnimations(float dt, InterpolatedState state, IReadOnlyList<GameObject> sections, float? distance)
            {
                Wheels.Update(dt, state.Sections, sections, state.Steering, distance);
                Doors.Update(dt, state.DoorsOpenMask);
            }

            internal void AddLight(Renderer renderer, int slot, LightFlags flag, Material unlit, Material lit)
            {
                Lights.Add((renderer, slot, flag, unlit, lit));
                _lightSlots[(renderer.Pointer, slot)] = flag;
            }

            internal void SetVisible(bool visible)
            {
                if (Visible == visible) return;
                Visible = visible;
                foreach (GameObject container in Containers)
                    if (container != null && !container.WasCollected) container.SetActive(visible);
            }

            internal void ApplySkin(IReadOnlyDictionary<string, Texture2D> textures)
            {
                SkinApplied = true;
                foreach ((Renderer renderer, int slot, string skinSlot, bool hasBaseColor) in Skins)
                {
                    if (renderer == null || renderer.WasCollected) continue;
                    if (!textures.TryGetValue(skinSlot, out Texture2D? texture) || texture == null || texture.WasCollected) continue;
                    (IntPtr, int) key = (renderer.Pointer, slot);
                    _appliedSkins[key] = (texture, hasBaseColor);
                    if (_lightsApplied && _lightSlots.TryGetValue(key, out LightFlags flag) && (_appliedLights & flag) != 0) continue;
                    ApplySkinBlock(renderer, slot, texture, hasBaseColor);
                }
            }

            internal void ApplyLights(LightFlags lights)
            {
                if (_lightsApplied && lights == _appliedLights) return;
                foreach ((Renderer renderer, int slot, LightFlags flag, Material unlit, Material lit) in Lights)
                {
                    if (renderer == null || renderer.WasCollected) continue;
                    bool on = (lights & flag) != 0;
                    bool was = _lightsApplied && (_appliedLights & flag) != 0;
                    if (on == was) continue;
                    Material[] mats = renderer.sharedMaterials;
                    if (slot < mats.Length)
                    {
                        mats[slot] = on ? lit : unlit;
                        renderer.sharedMaterials = mats;
                    }
                    if (on)
                    {
                        if (_appliedSkins.ContainsKey((renderer.Pointer, slot)))
                            renderer.SetPropertyBlock(null, slot);
                    }
                    else if (_appliedSkins.TryGetValue((renderer.Pointer, slot), out (Texture2D Texture, bool HasBaseColor) skin)
                        && skin.Texture != null && !skin.Texture.WasCollected)
                    {
                        ApplySkinBlock(renderer, slot, skin.Texture, skin.HasBaseColor);
                    }
                }
                _appliedLights = lights;
                _lightsApplied = true;
            }

            static void ApplySkinBlock(Renderer renderer, int slot, Texture2D texture, bool hasBaseColor)
            {
                var block = new MaterialPropertyBlock();
                block.SetTexture("_MainTex", texture);
                if (hasBaseColor) block.SetTexture("_baseColorTexture", texture);
                renderer.SetPropertyBlock(block, slot);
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
                Skins.Clear();
                Displays.Clear();
                _scrolling.Clear();
                _shadowCandidates.Clear();
                RendererCount = 0;
                _appliedSkins.Clear();
                _lightSlots.Clear();
                _entry.ActiveUsers = Math.Max(0, _entry.ActiveUsers - 1);
            }
        }
    }
}
