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
    /// nos outros clientes um <see cref="PedestrianFigure"/> com animação nativa de caminhada/parado e agachamento.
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
            public PedestrianFigure? Figure;
            public GameObject? Root => Figure is { Alive: true } figure ? figure.Root : null;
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
                avatar.Figure!.Animate(avatar.SmoothedSpeed > 0.15f ? avatar.SmoothedSpeed : 0f, seated: false);
            }

            foreach (ushort id in _stale) Remove(id);
        }

        bool CanSpawnInScene() =>
            Sdk.Fase == Fase.Dirigindo && !Mapa.CarregandoTiles && _anchor.SceneName.Length > 0;

        internal int AvatarsSpawned { get; private set; }

        void SpawnAvatar(WalkerAvatar avatar)
        {
            AvatarsSpawned++;
            avatar.Figure = PedestrianFigure.Spawn($"MP_Pedestre_{avatar.PlayerId}", avatar.PlayerId);
            avatar.Figure.Root.transform.SetPositionAndRotation(_anchor.ToWorld(avatar.TargetMapPos), Quaternion.Euler(0f, avatar.TargetYaw, 0f));
        }

        internal bool TryGetAvatarRoot(ushort playerId, out GameObject? root)
        {
            root = _avatars.TryGetValue(playerId, out WalkerAvatar? avatar) ? avatar.Root : null;
            return root != null;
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
            avatar.Figure?.Destroy();
            avatar.Figure = null;
        }

        public void Dispose()
        {
            _roster.PlayerRemoved -= OnPlayerRemoved;
            _roster.PlayerVehicleChanged -= OnPlayerVehicleChanged;
            ResetScene();
        }
    }
}
