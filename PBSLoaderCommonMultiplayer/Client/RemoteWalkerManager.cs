using System;
using System.Collections.Generic;
using Il2Cpp;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonUtils;
using PBSLoaderCommonUtils.Mapas;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Sincroniza jogadores andando a pé (integração sem dependência rígida com o mod FreeWalk):
    /// detecta o objeto <c>AndarAPe_Jogador</c> localmente, envia <see cref="PlayerWalkerState"/> a 12 Hz e renderiza
    /// nos outros clientes um pedestre real do Proton Bus (<see cref="MEPAI_Traffic_System_Controller.ReturnRandomPeopleNovo"/>)
    /// com animação nativa de caminhada/parado e agachamento.
    /// </summary>
    internal sealed class RemoteWalkerManager : IDisposable
    {
        const string FreeWalkBodyName = "AndarAPe_Jogador";
        const float LocalSendIntervalSeconds = 1f / 12f;
        const float LocalFindIntervalSeconds = 0.25f;
        const float InterpDurationSeconds = 0.12f;
        const float StaleTimeoutSeconds = 3.0f;

        sealed class WalkerAvatar
        {
            public ushort PlayerId;
            public GameObject? Root;
            public Animator? Anim;
            public int IdAnimAnda;
            public int IdAnimSentado;
            public int IdAnimTipoAnda;
            public Vector3 PrevMapPos;
            public Vector3 TargetMapPos;
            public float PrevYaw;
            public float TargetYaw;
            public float SpeedMs;
            public float SmoothedSpeed;
            public bool Crouching;
            public float SmoothedScaleY = 1f;
            public float LastPacketTime;
        }

        readonly ServerConnection _connection;
        readonly RemoteRoster _roster;
        readonly MapAnchor _anchor;
        readonly Dictionary<ushort, WalkerAvatar> _avatars = new();
        readonly List<ushort> _stale = new();

        GameObject? _localBody;
        float _nextBodyLookup;
        float _nextLocalSend;
        bool _wasWalkingLocally;
        Vector3 _lastLocalMapPos;
        float _lastLocalSampleTime;

        internal RemoteWalkerManager(ServerConnection connection, RemoteRoster roster, MapAnchor anchor)
        {
            _connection = connection;
            _roster = roster;
            _anchor = anchor;
            _roster.PlayerRemoved += OnPlayerRemoved;
            _roster.PlayerVehicleChanged += OnPlayerVehicleChanged;
        }

        internal bool IsWalking(ushort playerId) => _avatars.ContainsKey(playerId);

        internal bool IsLocalWalking => _wasWalkingLocally;

        internal void Apply(PlayerWalkerState state, float nowSeconds)
        {
            if (!_roster.TryGet(state.PlayerId, out _)) return;
            if (!state.IsActive)
            {
                Remove(state.PlayerId);
                return;
            }

            Vector3 mapPos = new(state.Position.X, state.Position.Y, state.Position.Z);
            if (!_avatars.TryGetValue(state.PlayerId, out WalkerAvatar? avatar))
            {
                avatar = new WalkerAvatar
                {
                    PlayerId = state.PlayerId,
                    PrevMapPos = mapPos,
                    TargetMapPos = mapPos,
                    PrevYaw = state.YawDegrees,
                    TargetYaw = state.YawDegrees,
                    SpeedMs = state.SpeedMs,
                    Crouching = state.IsCrouching,
                    LastPacketTime = nowSeconds,
                };
                _avatars[state.PlayerId] = avatar;
                if (CanSpawnInScene()) SpawnAvatar(avatar);
                return;
            }

            if (avatar.Root != null && !avatar.Root.WasCollected)
            {
                avatar.PrevMapPos = _anchor.ToMap(avatar.Root.transform.position);
                avatar.PrevYaw = avatar.Root.transform.eulerAngles.y;
            }
            else
            {
                avatar.PrevMapPos = avatar.TargetMapPos;
                avatar.PrevYaw = avatar.TargetYaw;
            }
            avatar.TargetMapPos = mapPos;
            avatar.TargetYaw = state.YawDegrees;
            avatar.SpeedMs = state.SpeedMs;
            avatar.Crouching = state.IsCrouching;
            avatar.LastPacketTime = nowSeconds;
        }

        internal void Tick(float nowSeconds, float deltaSeconds)
        {
            TickLocal(nowSeconds);
            TickRemote(nowSeconds, deltaSeconds);
        }

        internal bool TryGetHeadAnchor(ushort playerId, out Transform? root, out float headHeight)
        {
            if (_avatars.TryGetValue(playerId, out WalkerAvatar? avatar) && avatar.Root != null && !avatar.Root.WasCollected)
            {
                root = avatar.Root.transform;
                headHeight = avatar.Crouching ? 1.35f : 1.95f;
                return true;
            }
            root = null;
            headHeight = 0f;
            return false;
        }

        internal void ResetScene()
        {
            if (_wasWalkingLocally)
            {
                _wasWalkingLocally = false;
                _connection.Send(new PlayerWalkerState(0, WalkerFlags.None, System.Numerics.Vector3.Zero, 0f, 0f).Encode(), reliable: true);
            }
            _localBody = null;
            foreach (WalkerAvatar a in _avatars.Values) DestroyAvatar(a);
            _avatars.Clear();
        }

        void TickLocal(float nowSeconds)
        {
            bool driving = Sdk.Fase == Fase.Dirigindo && _anchor.SceneName.Length > 0;
            if (!driving)
            {
                if (_wasWalkingLocally) StopLocalWalking();
                return;
            }

            if (_localBody == null || _localBody.WasCollected)
            {
                _localBody = null;
                if (nowSeconds >= _nextBodyLookup)
                {
                    _nextBodyLookup = nowSeconds + LocalFindIntervalSeconds;
                    _localBody = GameObject.Find(FreeWalkBodyName);
                }
            }

            bool walking = _localBody != null && !_localBody.WasCollected && _localBody.activeInHierarchy;
            if (!walking)
            {
                if (_wasWalkingLocally) StopLocalWalking();
                return;
            }

            if (nowSeconds < _nextLocalSend && _wasWalkingLocally) return;
            _nextLocalSend = nowSeconds + LocalSendIntervalSeconds;

            Transform bodyT = _localBody!.transform;
            Vector3 mapPos = _anchor.ToMap(bodyT.position);
            float yaw = bodyT.eulerAngles.y;
            if (Mathf.Abs(yaw) < 0.01f && Camera.main != null && !Camera.main.WasCollected)
                yaw = Camera.main.transform.eulerAngles.y;

            float speedMs = 0f;
            if (_wasWalkingLocally)
            {
                float dt = nowSeconds - _lastLocalSampleTime;
                if (dt > 0.01f)
                {
                    Vector3 delta = mapPos - _lastLocalMapPos;
                    delta.y = 0f;
                    speedMs = Math.Clamp(delta.magnitude / dt, 0f, 12f);
                }
            }
            _lastLocalMapPos = mapPos;
            _lastLocalSampleTime = nowSeconds;
            _wasWalkingLocally = true;

            WalkerFlags flags = WalkerFlags.Active;
            if (bodyT.localScale.y < 0.85f) flags |= WalkerFlags.Crouching;
            if (speedMs > 2.8f) flags |= WalkerFlags.Running;

            var packet = new PlayerWalkerState(
                0,
                flags,
                new System.Numerics.Vector3(mapPos.x, mapPos.y, mapPos.z),
                yaw,
                speedMs);
            _connection.Send(packet.Encode(), reliable: false);
        }

        void StopLocalWalking()
        {
            _wasWalkingLocally = false;
            _localBody = null;
            _connection.Send(new PlayerWalkerState(0, WalkerFlags.None, System.Numerics.Vector3.Zero, 0f, 0f).Encode(), reliable: true);
        }

        void TickRemote(float nowSeconds, float deltaSeconds)
        {
            if (_avatars.Count == 0) return;
            float dt = Math.Max(0.005f, deltaSeconds);
            _stale.Clear();

            foreach (WalkerAvatar avatar in _avatars.Values)
            {
                if (nowSeconds - avatar.LastPacketTime > StaleTimeoutSeconds)
                {
                    _stale.Add(avatar.PlayerId);
                    continue;
                }
                if (avatar.Root == null || avatar.Root.WasCollected)
                {
                    if (!CanSpawnInScene()) continue;
                    SpawnAvatar(avatar);
                    if (avatar.Root == null) continue;
                }

                float t = Math.Clamp((nowSeconds - avatar.LastPacketTime) / InterpDurationSeconds, 0f, 1f);
                Vector3 mapPos = Vector3.Lerp(avatar.PrevMapPos, avatar.TargetMapPos, t);
                float yaw = Mathf.LerpAngle(avatar.PrevYaw, avatar.TargetYaw, t);
                avatar.Root.transform.SetPositionAndRotation(_anchor.ToWorld(mapPos), Quaternion.Euler(0f, yaw, 0f));

                float targetScaleY = avatar.Crouching ? 0.72f : 1f;
                avatar.SmoothedScaleY = Mathf.Lerp(avatar.SmoothedScaleY, targetScaleY, Math.Min(1f, dt * 10f));
                avatar.Root.transform.localScale = new Vector3(1f, avatar.SmoothedScaleY, 1f);

                avatar.SmoothedSpeed = Mathf.Lerp(avatar.SmoothedSpeed, avatar.SpeedMs, Math.Min(1f, dt * 10f));
                UpdateAnimation(avatar);
            }

            foreach (ushort id in _stale) Remove(id);
        }

        static void UpdateAnimation(WalkerAvatar avatar)
        {
            Animator? anim = avatar.Anim;
            if (anim == null || anim.WasCollected) return;
            try
            {
                if (!anim.enabled) anim.enabled = true;
                if (avatar.IdAnimSentado != 0) anim.SetBool(avatar.IdAnimSentado, false);
                if (avatar.IdAnimAnda != 0) anim.SetFloat(avatar.IdAnimAnda, avatar.SmoothedSpeed > 0.15f ? avatar.SmoothedSpeed : 0f);
            }
            catch
            {
            }
        }

        bool CanSpawnInScene() =>
            Sdk.Fase == Fase.Dirigindo && !Mapa.CarregandoTiles && _anchor.SceneName.Length > 0;

        internal int AvatarsSpawned { get; private set; }

        void SpawnAvatar(WalkerAvatar avatar)
        {
            AvatarsSpawned++;
            GameObject? go = null;
            try
            {
                go = MEPAI_Traffic_System_Controller.ReturnRandomPeopleNovo(MEPAI_Traffic_System_Controller.TipoPessoaASpawn.pedestre);
                if (go != null && !go.WasCollected)
                {
                    go.name = $"MP_Pedestre_{avatar.PlayerId}";
                    PedsMEPSegueWayPointSoPedestre? ped = go.GetComponent<PedsMEPSegueWayPointSoPedestre>();
                    GameObject? animatedBody = null;
                    if (ped != null && !ped.WasCollected)
                    {
                        // O Awake do pedestre já monta o modelo ao instanciar; cada Setup3DModel a mais cria outros corpos.
                        if (ped.modelo == null || ped.modelo.WasCollected)
                            ped.Setup3DModel();
                        animatedBody = ped.modelo;
                        avatar.IdAnimAnda = ped.idAnimAnda;
                        avatar.IdAnimSentado = ped.idAnimSentado;
                        avatar.IdAnimTipoAnda = ped.idAnimTipoAnda;
                        if (ped.guardaCuva != null && !ped.guardaCuva.WasCollected) ped.guardaCuva.SetActive(false);
                    }
                    avatar.Anim = KeepSingleBody(go, animatedBody);
                    StripPedestrianAi(go);
                    go.SetActive(true);
                }
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                MelonLogger.Warning($"[Multiplayer] modelo de pedestre nativo indisponível ({e.GetType().Name}); usando substituto.");
                if (go != null && !go.WasCollected) UnityEngine.Object.Destroy(go);
                go = null;
            }

            if (go == null)
                go = BuildFallbackFigure(avatar.PlayerId);

            go.transform.SetPositionAndRotation(_anchor.ToWorld(avatar.TargetMapPos), Quaternion.Euler(0f, avatar.TargetYaw, 0f));
            avatar.Root = go;
        }

        // O Setup3DModel do jogo põe dois corpos no pedestre (modelo, com o Animator, e modeloEmPe); o jogo alterna
        // entre eles, mas o avatar sem IA mostraria os dois sobrepostos.
        static Animator? KeepSingleBody(GameObject root, GameObject? preferredBody)
        {
            Animator[] bodies = root.GetComponentsInChildren<Animator>(true);
            Animator? kept = null;
            foreach (Animator body in bodies)
            {
                if (body == null || body.WasCollected) continue;
                if (preferredBody != null && !preferredBody.WasCollected && body.gameObject.Pointer == preferredBody.Pointer) kept = body;
            }
            foreach (Animator body in bodies)
            {
                if (body == null || body.WasCollected) continue;
                kept ??= body;
                GameObject owner = body.gameObject;
                if (owner.Pointer == root.Pointer) continue;
                owner.SetActive(body.Pointer == kept.Pointer);
            }
            return kept;
        }

        internal static int CountVisibleBodies(GameObject root)
        {
            int visible = 0;
            foreach (Animator body in root.GetComponentsInChildren<Animator>(false))
                if (body != null && !body.WasCollected && body.GetComponentInChildren(Il2CppInterop.Runtime.Il2CppType.Of<SkinnedMeshRenderer>(), false) != null) visible++;
            return visible;
        }

        internal bool TryGetAvatarRoot(ushort playerId, out GameObject? root)
        {
            root = _avatars.TryGetValue(playerId, out WalkerAvatar? avatar) && avatar.Root != null && !avatar.Root.WasCollected ? avatar.Root : null;
            return root != null;
        }

        static void StripPedestrianAi(GameObject go)
        {
            foreach (MonoBehaviour mb in go.GetComponentsInChildren<MonoBehaviour>(true))
                if (mb != null && !mb.WasCollected) mb.enabled = false;
            foreach (Collider col in go.GetComponentsInChildren<Collider>(true))
                if (col != null && !col.WasCollected) col.enabled = false;
            foreach (Rigidbody rb in go.GetComponentsInChildren<Rigidbody>(true))
            {
                if (rb == null || rb.WasCollected) continue;
                rb.isKinematic = true;
                rb.useGravity = false;
            }
            foreach (AudioSource src in go.GetComponentsInChildren<AudioSource>(true))
                if (src != null && !src.WasCollected) { src.Stop(); src.enabled = false; }
        }

        static GameObject BuildFallbackFigure(ushort playerId)
        {
            var root = new GameObject($"MP_Pedestre_{playerId}");
            Color color = RemotePuppet.ColorOf(playerId);
            Shader shader = Shader.Find("Standard") ?? Shader.Find("Sprites/Default")!;
            var mat = new Material(shader);
            if (mat.HasProperty("_Color")) mat.color = color;

            GameObject body = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            body.transform.SetParent(root.transform, false);
            body.transform.localPosition = new Vector3(0f, 0.85f, 0f);
            body.transform.localScale = new Vector3(0.46f, 0.65f, 0.34f);
            if (body.GetComponent<Collider>() is { } bc) bc.enabled = false;
            if (body.GetComponent<Renderer>() is { } br) br.sharedMaterial = mat;

            GameObject head = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            head.transform.SetParent(root.transform, false);
            head.transform.localPosition = new Vector3(0f, 1.62f, 0f);
            head.transform.localScale = new Vector3(0.26f, 0.28f, 0.26f);
            if (head.GetComponent<Collider>() is { } hc) hc.enabled = false;
            if (head.GetComponent<Renderer>() is { } hr) hr.sharedMaterial = mat;

            return root;
        }

        void OnPlayerRemoved(RemotePlayer player) => Remove(player.Id);

        void OnPlayerVehicleChanged(RemotePlayer player) => Remove(player.Id);

        void Remove(ushort playerId)
        {
            if (!_avatars.Remove(playerId, out WalkerAvatar? avatar)) return;
            DestroyAvatar(avatar);
        }

        static void DestroyAvatar(WalkerAvatar avatar)
        {
            if (avatar.Root != null && !avatar.Root.WasCollected) UnityEngine.Object.Destroy(avatar.Root);
            avatar.Root = null;
            avatar.Anim = null;
        }

        public void Dispose()
        {
            _roster.PlayerRemoved -= OnPlayerRemoved;
            _roster.PlayerVehicleChanged -= OnPlayerVehicleChanged;
            ResetScene();
        }
    }
}
