using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Messages;

namespace PBSLoaderCommonMultiplayer.Server.Traffic
{
    /// <summary>Configuração do tráfego AI simulado pelo servidor.</summary>
    internal sealed record TrafficConfig(bool Enabled, int MaxVehicles, float RadiusMetres, int MaxPerPlayer)
    {
        public static readonly TrafficConfig Default = new(Enabled: true, MaxVehicles: 40, RadiusMetres: 220f, MaxPerPlayer: 24);
    }

    /// <summary>Posição de um jogador ativo usada pelo simulador para spawn, frenagem e envio por raio (AOI).</summary>
    internal readonly record struct PlayerFocus(Vector3 Position, Vector3 Forward);

    /// <summary>
    /// Simulador autoritativo de tráfego AI em trilhos 1D (sem Unity e sem motor de física). Mantém veículos apenas no
    /// entorno dos jogadores, respeita distância segura para outros carros/jogadores e para nos semáforos vermelhos pelo
    /// mesmo <see cref="Protocol.Sync.TrafficLightClock"/> dos clientes.
    /// </summary>
    internal sealed class TrafficSimulator
    {
        const float CruiseSpeedMs = 12.2f; // ~44 km/h
        const float BusCruiseSpeedMs = 10.4f; // ~37 km/h
        const float AccelMs2 = 3.2f;
        const float BrakeMs2 = 7.5f;
        const float MinSpawnDistance = 60f;
        const float SpawnClearance = 20f;
        const float DespawnMargin = 75f;
        const float StopLightMinAheadMetres = 1.5f;
        const float StopLightDetectMetres = 12.0f;
        const float PlayerDetectMetres = 20f;
        const float PeerDetectMetres = 16f;
        const float PlayerLateralCorridorMetres = 2.6f;
        const float PeerLateralCorridorMetres = 2.1f;
        const float NonSignalDeadlockSeconds = 15f;
        const float AbsoluteDeadlockSeconds = 120f;
        const byte DistinctCarModels = 32;
        const byte DistinctBusModels = 12;

        sealed class Agent
        {
            public ushort Id;
            public TrafficLane Lane = null!;
            public float Distance;
            public float SpeedMs;
            public float DeadlockSeconds;
            public float RedLightWaitSeconds;
            public bool WaitingForLight;
            public byte Model;
            public bool IsBus;
            public Vector3 Position;
            public Vector3 Forward = Vector3.UnitZ;
            public float YawDegrees;
            public TrafficFlags Flags;
        }

        readonly MapTrafficGraph _graph;
        readonly TrafficConfig _config;
        readonly Random _rng;
        readonly List<Agent> _agents = new();
        ushort _nextId = 1;
        double _spawnCooldown;

        public TrafficSimulator(MapTrafficGraph graph, TrafficConfig config, int seed = 2026)
        {
            _graph = graph;
            _config = config;
            _rng = new Random(seed);
            if (_graph.Signals.Count > 0 && _graph.Lanes.All(l => l.Stops.Count == 0))
                MapTrafficLoader.BindSignalsToLanes(_graph.Lanes, _graph.Signals);
        }

        public bool HasLanes => _graph.Lanes.Count > 0;
        public int ActiveCount => _agents.Count;
        public int LaneCount => _graph.Lanes.Count;
        public int SignalCount => _graph.Signals.Count;

        public void Step(double dtSeconds, double serverTimeSeconds, IReadOnlyList<PlayerFocus> players)
        {
            if (!_config.Enabled || _graph.Lanes.Count == 0) return;
            float dt = (float)Math.Clamp(dtSeconds, 0.005, 0.25);

            if (players.Count == 0)
            {
                _agents.Clear();
                return;
            }

            float despawnSq = (_config.RadiusMetres + DespawnMargin) * (_config.RadiusMetres + DespawnMargin);

            // 1. Atualiza cinemática 1D de cada veículo ativo e remove os que saíram do raio ou terminaram a faixa.
            for (int i = _agents.Count - 1; i >= 0; i--)
            {
                Agent a = _agents[i];
                if (!a.Lane.Loop && a.Distance >= a.Lane.TotalLength - 1f)
                {
                    _agents.RemoveAt(i);
                    continue;
                }
                if (MinDistSqToPlayers(a.Position, players) > despawnSq)
                {
                    _agents.RemoveAt(i);
                    continue;
                }

                (_, _, Vector3 fwd, float speedMult, TrafficFlags blinkers) = a.Lane.Sample(a.Distance);
                float baseCruise = a.IsBus ? BusCruiseSpeedMs : CruiseSpeedMs;
                float desired = baseCruise * speedMult;

                bool blocked = IsBlockedAhead(a, fwd, serverTimeSeconds, players, out float matchSpeed, out bool waitingForLight);
                a.WaitingForLight = waitingForLight;
                if (blocked) desired = Math.Min(desired, matchSpeed);

                bool braking = desired < a.SpeedMs - 0.6f || (blocked && a.SpeedMs < 1.5f);
                if (desired > a.SpeedMs)
                    a.SpeedMs = Math.Min(desired, a.SpeedMs + AccelMs2 * dt);
                else
                    a.SpeedMs = Math.Max(desired, a.SpeedMs - BrakeMs2 * dt);

                if (blocked && a.SpeedMs < 0.4f)
                {
                    if (waitingForLight)
                    {
                        a.DeadlockSeconds = 0f;
                        a.RedLightWaitSeconds += dt;
                        if (a.RedLightWaitSeconds >= AbsoluteDeadlockSeconds)
                        {
                            _agents.RemoveAt(i);
                            continue;
                        }
                    }
                    else
                    {
                        a.DeadlockSeconds += dt;
                        if (a.DeadlockSeconds >= NonSignalDeadlockSeconds)
                        {
                            _agents.RemoveAt(i);
                            continue;
                        }
                    }
                }
                else
                {
                    a.DeadlockSeconds = 0f;
                    a.RedLightWaitSeconds = 0f;
                    if (!blocked) a.WaitingForLight = false;
                }

                a.Distance += a.SpeedMs * dt;
                if (a.Lane.Loop && a.Lane.TotalLength > 0.1f) a.Distance %= a.Lane.TotalLength;

                (Vector3 pos, float yaw, Vector3 nextFwd, _, TrafficFlags nextBlink) = a.Lane.Sample(a.Distance);
                a.Position = pos;
                a.YawDegrees = yaw;
                a.Forward = nextFwd;
                a.Flags = (a.IsBus ? TrafficFlags.IsBus : TrafficFlags.None)
                    | (braking ? TrafficFlags.Braking : TrafficFlags.None)
                    | nextBlink;
            }

            // 2. Spawna novos veículos gradualmente em faixas próximas aos jogadores até o limite configurado.
            _spawnCooldown -= dt;
            if (_spawnCooldown <= 0.0 && _agents.Count < _config.MaxVehicles)
            {
                _spawnCooldown = 0.25;
                int attempts = Math.Min(6, _config.MaxVehicles - _agents.Count);
                for (int attempt = 0; attempt < attempts && _agents.Count < _config.MaxVehicles; attempt++)
                    TrySpawnNear(players);
            }
        }

        /// <summary>Seleciona os veículos mais próximos dentro do raio de interesse do jogador.</summary>
        public TrafficBatch BatchFor(Vector3 playerPos, uint serverTimeMs)
        {
            if (_agents.Count == 0 || !_config.Enabled)
                return new TrafficBatch(serverTimeMs, Array.Empty<TrafficVehicleState>());

            float radiusSq = _config.RadiusMetres * _config.RadiusMetres;
            var candidates = new List<(float DistSq, Agent Agent)>();
            foreach (Agent a in _agents)
            {
                float d2 = DistSqXZ(playerPos, a.Position);
                if (d2 <= radiusSq) candidates.Add((d2, a));
            }
            if (candidates.Count == 0)
                return new TrafficBatch(serverTimeMs, Array.Empty<TrafficVehicleState>());

            candidates.Sort((x, y) => x.DistSq.CompareTo(y.DistSq));
            int count = Math.Min(candidates.Count, Math.Min(_config.MaxPerPlayer, TrafficBatch.MaxVehiclesPerPacket));
            var states = new TrafficVehicleState[count];
            for (int i = 0; i < count; i++)
            {
                Agent a = candidates[i].Agent;
                states[i] = new TrafficVehicleState(a.Id, a.Model, a.Flags, a.Position, a.YawDegrees, a.SpeedMs * 3.6f);
            }
            return new TrafficBatch(serverTimeMs, states);
        }

        bool IsBlockedAhead(Agent self, Vector3 fwd, double serverTimeSeconds, IReadOnlyList<PlayerFocus> players,
            out float matchSpeed, out bool blockedByLight)
        {
            matchSpeed = float.MaxValue;
            blockedByLight = false;
            bool blocked = false;
            float selfLen = self.IsBus ? 13f : 5.5f;

            // 1. Semáforos vinculados à própria faixa do veículo (evita reagir à via transversal no cruzamento).
            IReadOnlyList<LaneStop> stops = self.Lane.Stops;
            for (int s = 0; s < stops.Count; s++)
            {
                LaneStop stop = stops[s];
                float ahead = stop.DistanceOnLane - self.Distance;
                if (self.Lane.Loop && ahead < -self.Lane.TotalLength * 0.5f) ahead += self.Lane.TotalLength;
                if (ahead < StopLightMinAheadMetres || ahead > StopLightDetectMetres + selfLen * 0.35f) continue;
                if (!stop.Signal.IsStoppedAt(serverTimeSeconds)) continue;
                blocked = true;
                blockedByLight = true;
                matchSpeed = 0f;
                return true;
            }

            // 2. Jogadores à frente na mesma faixa
            foreach (PlayerFocus p in players)
            {
                Vector3 d = p.Position - self.Position;
                if (MathF.Abs(d.Y) > 4.5f) continue;
                float along = d.X * fwd.X + d.Z * fwd.Z;
                if (along <= 1f || along > PlayerDetectMetres + selfLen * 0.5f) continue;
                float lateral = MathF.Abs(d.X * -fwd.Z + d.Z * fwd.X);
                if (lateral > PlayerLateralCorridorMetres) continue;
                blocked = true;
                matchSpeed = 0f;
                return true;
            }

            // 3. Outros veículos AI à frente no mesmo sentido e corredor
            foreach (Agent other in _agents)
            {
                if (other == self) continue;
                Vector3 d = other.Position - self.Position;
                if (MathF.Abs(d.Y) > 4.5f) continue;
                float detect = PeerDetectMetres + (other.IsBus ? 6f : 0f) + (self.IsBus ? 4f : 0f);
                float along = d.X * fwd.X + d.Z * fwd.Z;
                if (along <= 0.5f || along > detect) continue;
                float lateral = MathF.Abs(d.X * -fwd.Z + d.Z * fwd.X);
                if (lateral > PeerLateralCorridorMetres) continue;
                float headingDot = fwd.X * other.Forward.X + fwd.Z * other.Forward.Z;
                if (headingDot < 0.65f) continue;
                blocked = true;
                float stopGap = 9.5f + (other.IsBus ? 4f : 0f) + (self.IsBus ? 3.5f : 0f);
                float nextSpeed = along <= stopGap ? 0f : other.SpeedMs * 0.85f;
                if (nextSpeed < matchSpeed) matchSpeed = nextSpeed;
                if (other.WaitingForLight && along <= stopGap + 4f) blockedByLight = true;
            }

            return blocked;
        }

        void TrySpawnNear(IReadOnlyList<PlayerFocus> players)
        {
            PlayerFocus anchor = players[_rng.Next(players.Count)];
            float minSq = MinSpawnDistance * MinSpawnDistance;
            float maxSq = _config.RadiusMetres * _config.RadiusMetres;
            float clearSq = SpawnClearance * SpawnClearance;

            for (int tries = 0; tries < 10; tries++)
            {
                TrafficLane lane = _graph.Lanes[_rng.Next(_graph.Lanes.Count)];
                if (!LaneBoundsNear(lane, anchor.Position, _config.RadiusMetres)) continue;

                // Escolhe um ponto aleatório na faixa que esteja no anel [MinSpawnDistance..RadiusMetres].
                int ptIdx = _rng.Next(Math.Max(1, lane.Points.Count - 2));
                LanePoint pt = lane.Points[ptIdx];
                float d2 = DistSqXZ(anchor.Position, pt.Position);
                if (d2 < minSq || d2 > maxSq) continue;

                // Nunca spawna colado em outro jogador nem em outro veículo AI.
                if (MinDistSqToPlayers(pt.Position, players) < minSq) continue;
                bool overlap = false;
                foreach (Agent existing in _agents)
                {
                    if (DistSqXZ(existing.Position, pt.Position) < clearSq) { overlap = true; break; }
                }
                if (overlap) continue;

                bool isBus = lane.AllowsBuses && _rng.Next(6) == 0;
                (Vector3 pos, float yaw, Vector3 fwd, float speedMult, TrafficFlags blinkers) = lane.Sample(pt.Distance);
                ushort id = _nextId++;
                if (_nextId == 0) _nextId = 1;

                _agents.Add(new Agent
                {
                    Id = id,
                    Lane = lane,
                    Distance = pt.Distance,
                    SpeedMs = (isBus ? BusCruiseSpeedMs : CruiseSpeedMs) * speedMult * 0.7f,
                    Model = (byte)_rng.Next(isBus ? DistinctBusModels : DistinctCarModels),
                    IsBus = isBus,
                    Position = pos,
                    YawDegrees = yaw,
                    Forward = fwd,
                    Flags = (isBus ? TrafficFlags.IsBus : TrafficFlags.None) | blinkers,
                });
                return;
            }
        }

        static bool LaneBoundsNear(TrafficLane lane, Vector3 pos, float radius) =>
            pos.X >= lane.BoundsMin.X - radius && pos.X <= lane.BoundsMax.X + radius
            && pos.Z >= lane.BoundsMin.Z - radius && pos.Z <= lane.BoundsMax.Z + radius;

        static float MinDistSqToPlayers(Vector3 pos, IReadOnlyList<PlayerFocus> players)
        {
            float best = float.MaxValue;
            for (int i = 0; i < players.Count; i++)
            {
                float d2 = DistSqXZ(pos, players[i].Position);
                if (d2 < best) best = d2;
            }
            return best;
        }

        static float DistSqXZ(Vector3 a, Vector3 b)
        {
            float dx = a.X - b.X, dz = a.Z - b.Z;
            return dx * dx + dz * dz;
        }
    }
}
