using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Wire;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Traffic;
using PBSLoaderCommonMultiplayer.Tests.Content;
using PBSLoaderCommonMultiplayer.Tests.Server;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Traffic
{
    public class ServerTrafficTests
    {
        static byte[] Build3dsWithBoxes(IEnumerable<(string Name, float X, float Y, float Z)> boxes)
        {
            byte[] Chunk(ushort id, byte[] payload)
            {
                using var ms = new MemoryStream();
                using var w = new BinaryWriter(ms, Encoding.Latin1, leaveOpen: true);
                w.Write(id);
                w.Write((uint)(6 + payload.Length));
                w.Write(payload);
                return ms.ToArray();
            }

            byte[] Concat(params byte[][] parts)
            {
                var res = new byte[parts.Sum(p => p.Length)];
                int off = 0;
                foreach (byte[] p in parts) { Buffer.BlockCopy(p, 0, res, off, p.Length); off += p.Length; }
                return res;
            }

            var editorParts = new List<byte[]>();
            foreach ((string name, float x, float y, float z) in boxes)
            {
                // .3ds é Z-up: gravamos (x, z, y) para que a reorientação (x, z, y) devolva exatamente (x, y, z) no Unity.
                byte[] verts;
                using (var ms = new MemoryStream())
                using (var w = new BinaryWriter(ms))
                {
                    w.Write((ushort)2);
                    w.Write(x - 0.5f); w.Write(z); w.Write(y);
                    w.Write(x + 0.5f); w.Write(z); w.Write(y);
                    verts = ms.ToArray();
                }
                byte[] triMesh = Chunk(0x4100, Chunk(0x4110, verts));
                editorParts.Add(Chunk(0x4000, Concat(Encoding.Latin1.GetBytes(name + "\0"), triMesh)));
            }
            return Chunk(0x4D4D, Chunk(0x3D3D, Concat(editorParts.ToArray())));
        }

        [Fact]
        public void TrafficBatchAndServerClockRoundTripOnWire()
        {
            var batch = new TrafficBatch(123456u, new[]
            {
                new TrafficVehicleState(1, 5, TrafficFlags.Braking | TrafficFlags.LeftBlinker, new Vector3(123.45f, -2.10f, -4567.89f), 275.4f, 42f),
                new TrafficVehicleState(2, 11, TrafficFlags.IsBus | TrafficFlags.Headlights, new Vector3(-10f, 0.5f, 80f), -10f, 38f),
            });

            byte[] wire = batch.Encode();
            Assert.Equal(1 + 4 + 1 + 2 * TrafficVehicleState.WireBytes, wire.Length);
            TrafficBatch decoded = TrafficBatch.Decode(wire);
            Assert.Equal(123456u, decoded.ServerTimeMs);
            Assert.Equal(2, decoded.Vehicles.Count);
            Assert.Equal(1, decoded.Vehicles[0].Id);
            Assert.Equal(5, decoded.Vehicles[0].Model);
            Assert.Equal(TrafficFlags.Braking | TrafficFlags.LeftBlinker, decoded.Vehicles[0].Flags);
            Assert.Equal(123.45f, decoded.Vehicles[0].Position.X, 2);
            Assert.Equal(-4567.89f, decoded.Vehicles[0].Position.Z, 2);
            Assert.Equal(275.4f, decoded.Vehicles[0].YawDegrees, 1);
            Assert.Equal(350f, decoded.Vehicles[1].YawDegrees, 1);

            byte[] clockWire = new ServerClock(987654u).Encode();
            Assert.Equal(5, clockWire.Length);
            Assert.Equal(987654u, ServerClock.Decode(clockWire).ServerTimeMs);

            Assert.Throws<ArgumentException>(() => new TrafficBatch(1, Enumerable.Repeat(decoded.Vehicles[0], TrafficBatch.MaxVehiclesPerPacket + 1).ToList()).Encode());
            Assert.Throws<MalformedPacketException>(() => TrafficBatch.Decode(new byte[] { (byte)MessageType.TrafficBatch, 0, 0, 0, 0, 99 }));
        }

        [Fact]
        public void TrafficLightClockExtractsModPrefixDeterministically()
        {
            Assert.Equal("farol1", TrafficLightClock.ExtractModPrefix("_farol1_path1_green_additive_.000"));
            Assert.Equal("sem10", TrafficLightClock.ExtractModPrefix("_sem10_path2_red_"));
            Assert.Null(TrafficLightClock.ExtractModPrefix("ObjetoSemSemaforo"));
            Assert.Equal(TrafficLightClock.SeedOfPrefix("farol1"), TrafficLightClock.SeedOfPrefix("FAROL1"));
            Assert.NotEqual(TrafficLightClock.SeedOfPrefix("farol1"), TrafficLightClock.SeedOfPrefix("farol2"));
        }

        [Fact]
        public void MapTrafficLoaderReads3dsLanesExplicitLanesAndTrafficLightTriggers()
        {
            using var folder = new TempFolder();
            folder.Write("Cidade.map.txt", Encoding.Latin1.GetBytes("[map]\nbaseDir=Cidade\nmodelsDir=T1\n"));
            folder.Write("Cidade/tiles/T1/aivehicles/av1.txt", Encoding.Latin1.GetBytes(
                "[automatic_setup]\nenabled=1\nreverse=0\nloop=1\n[from_3d]\nreadFrom3D=1\nprefix=av1\n[defaults]\nisBusSpawner=1\nspeedMultiplier=0.9\n[001]\nrightBlinker=1\n"));
            folder.Write("Cidade/tiles/T1/aivehicles/explicito.txt", Encoding.Latin1.GetBytes(
                "[automatic_setup]\nenabled=1\nreverse=1\nloop=0\n[from_3d]\nreadFrom3D=0\n[000]\nposX=0\nposY=0\nposZ=0\n[001]\nposX=0\nposY=0\nposZ=60\n"));
            folder.Write("Cidade/tiles/T1/trafficlights/sem1.txt", Encoding.Latin1.GetBytes(
                "[trafficlight]\nprefix=farol1\nhowManyPaths=2\nhowManyTicks=2\ntickInterval=1\n[tick1]\nrepeat=10\npath1_green=1\npath2_red=1\n[tick2]\nrepeat=10\npath1_red=1\npath2_green=1\n"));

            byte[] mesh = Build3dsWithBoxes(new[]
            {
                ("av1.000", 0f, 0f, 0f),
                ("av1.001", 0f, 0f, 40f),
                ("av1.002", 0f, 0f, 80f),
                ("av1.003", 40f, 0f, 80f),
                ("_farol1_path1_trigger_.000", 0f, 0f, 55f),
            });
            folder.Write("Cidade/tiles/T1/trafego.3ds", mesh);

            MapTrafficGraph graph = MapTrafficLoader.Load(folder.Path, "Cidade");
            Assert.Equal(2, graph.Lanes.Count);
            TrafficLane av1 = graph.Lanes.Single(l => l.Name == "av1");
            Assert.True(av1.Loop);
            Assert.True(av1.AllowsBuses);
            Assert.True(av1.TotalLength > 100f);
            TrafficStopSignal sig = Assert.Single(graph.Signals);
            Assert.Equal(20, sig.StopByTick.Length);
            Assert.Equal(55f, sig.Position.Z, 1);

            // Em algum instante do ciclo de 20 s está verde e 10 s depois está vermelho.
            bool at0 = sig.IsStoppedAt(0.0);
            bool at10 = sig.IsStoppedAt(10.0);
            Assert.NotEqual(at0, at10);
        }

        [Fact]
        public void TrafficSimulatorSpawnsMovesStopsForPlayerAndRedLightsAndDespawns()
        {
            var points = new List<LanePoint>();
            for (int i = 0; i <= 15; i++)
                points.Add(new LanePoint(new Vector3(0f, 0f, i * 20f), i * 20f, 1f, TrafficFlags.None));
            var lane = new TrafficLane("avenida", points, loop: true, allowsBuses: true);

            // Semáforo sempre vermelho em Z=150 para testar frenagem garantida.
            var alwaysRed = new TrafficStopSignal(new Vector3(0f, 0f, 150f), 0u, 1f, new[] { true, true });
            var sim = new TrafficSimulator(
                new MapTrafficGraph(new[] { lane }, new[] { alwaysRed }),
                new TrafficConfig(Enabled: true, MaxVehicles: 8, RadiusMetres: 200f, MaxPerPlayer: 8),
                seed: 7);

            var players = new[] { new PlayerFocus(new Vector3(0f, 0f, 200f), Vector3.UnitZ) };
            for (int step = 0; step < 30; step++)
                sim.Step(0.1, step * 0.1, players);

            Assert.True(sim.ActiveCount > 0);
            TrafficBatch batch = sim.BatchFor(players[0].Position, 3000u);
            Assert.NotEmpty(batch.Vehicles);
            Assert.Equal(3000u, batch.ServerTimeMs);

            // Quando todos os jogadores saem, o pool limpa automaticamente.
            sim.Step(0.1, 4.0, Array.Empty<PlayerFocus>());
            Assert.Equal(0, sim.ActiveCount);
        }

        [Fact]
        public void ServerConfigParsesTrafficSectionAndGameSessionBroadcastsClockAndTraffic()
        {
            using var folder = new TempFolder();
            ServerConfigLoader.Result loaded = ServerConfigLoader.Parse(
                "[servidor]\nnome = \"T\"\nporta = 7777\n[mapa]\nnome = \"M\"\n[trafego]\nhabilitado = true\nmax_veiculos = 25\nraio_metros = 180\nmax_por_jogador = 12\n",
                folder.Path);
            Assert.Empty(loaded.Errors);
            Assert.True(loaded.Config!.Traffic.Enabled);
            Assert.Equal(25, loaded.Config.Traffic.MaxVehicles);
            Assert.Equal(180f, loaded.Config.Traffic.RadiusMetres);
            Assert.Equal(12, loaded.Config.Traffic.MaxPerPlayer);

            var harness = new SessionHarness();
            var lane = new TrafficLane("via", new[]
            {
                new LanePoint(new Vector3(0, 0, 0), 0, 1f, TrafficFlags.None),
                new LanePoint(new Vector3(0, 0, 120), 120, 1f, TrafficFlags.None),
                new LanePoint(new Vector3(0, 0, 240), 240, 1f, TrafficFlags.None),
            }, loop: true, allowsBuses: false);
            harness.Session.Traffic = new TrafficSimulator(
                new MapTrafficGraph(new[] { lane }, Array.Empty<TrafficStopSignal>()),
                new TrafficConfig(true, 4, 220f, 4),
                seed: 1);

            int peer = harness.Join("Ana", vehicle: new VehicleChoice("B.ini", "s.txt", 1));
            Assert.NotEmpty(harness.Transport.To(peer, MessageType.ServerClock));

            // Envia um snapshot do jogador em Z=100 e avança 1 s para o servidor spawnar e enviar TrafficBatch.
            harness.Session.OnPacket(peer,
                new VehicleSnapshot(1, 100, LightFlags.None, 0, VehicleExtras.EngineOn, 0, 0,
                    new[] { new SectionPose(new Vector3(0, 0, 100), Quaternion.Identity, Vector3.Zero) }).Encode(),
                harness.Now);
            for (int i = 0; i < 12; i++)
            {
                harness.Now += 100;
                harness.Session.Tick(harness.Now);
            }

            Assert.NotEmpty(harness.Transport.To(peer, MessageType.TrafficBatch));
        }

        [Fact]
        public void BindSignalsToLanesResolvesCrossPathConflictAndIgnoresBlinkingLights()
        {
            using var folder = new TempFolder();
            folder.Write("Cidade.map.txt", Encoding.Latin1.GetBytes("[map]\nbaseDir=Cidade\nmodelsDir=T1\n"));
            folder.Write("Cidade/tiles/T1/aivehicles/reta.txt", Encoding.Latin1.GetBytes(
                "[automatic_setup]\nenabled=1\nreverse=0\nloop=1\n[from_3d]\nreadFrom3D=1\nprefix=reta\n"));
            // Semáforo funcional com path1_trigger e path2_trigger complementares (sempre um deles está vermelho).
            folder.Write("Cidade/tiles/T1/trafficlights/s1.txt", Encoding.Latin1.GetBytes(
                "[trafficlight]\nprefix=s1\nhowManyPaths=2\nhowManyTicks=2\ntickInterval=2\n" +
                "[tick1]\nrepeat=5\npath1_green=1\npath2_red=1\npath2_trigger=1\n" +
                "[tick2]\nrepeat=5\npath1_red=1\npath1_trigger=1\npath2_green=1\n"));
            // Semáforo amarelo piscante sem verde/vermelho alternado deve ser descartado.
            folder.Write("Cidade/tiles/T1/trafficlights/piscante.txt", Encoding.Latin1.GetBytes(
                "[trafficlight]\nprefix=piscante\nhowManyPaths=2\nhowManyTicks=1\ntickInterval=1\n" +
                "[tick1]\nrepeat=1\npath1_yellow=1\n"));

            byte[] mesh = Build3dsWithBoxes(new[]
            {
                ("reta.000", 0f, 0f, 0f),
                ("reta.001", 0f, 0f, 100f),
                ("reta.002", 0f, 0f, 200f),
                // Trigger da própria faixa bem no eixo (perp=0.2m) e trigger da transversal perto do cruzamento (perp=1.6m).
                ("_s1_path1_trigger_.000", 0.2f, 0f, 120f),
                ("_s1_path2_trigger_.000", 1.6f, 0f, 126f),
                ("_piscante_path1_trigger_.000", 0f, 0f, 60f),
            });
            folder.Write("Cidade/tiles/T1/cruzamento.3ds", mesh);

            MapTrafficGraph graph = MapTrafficLoader.Load(folder.Path, "Cidade");
            TrafficLane lane = Assert.Single(graph.Lanes);
            // Piscante foi descartado; no cruzamento apenas path1 (mais próximo da faixa) permanece vinculado.
            LaneStop bound = Assert.Single(lane.Stops);
            Assert.Equal(1, bound.Signal.PathIndex);
            Assert.Equal(120f, bound.DistanceOnLane, 1);

            // Simula 40 s a 20 Hz com observador ao lado da via (sem bloquear a faixa): o mesmo veículo para no vermelho e volta a andar no verde.
            var sim = new TrafficSimulator(graph, new TrafficConfig(true, 1, 220f, 4), seed: 11);
            var players = new[] { new PlayerFocus(new Vector3(20f, 0f, 120f), Vector3.UnitZ) };
            ushort? stoppedId = null;
            bool sameVehicleResumed = false;
            for (int step = 0; step < 800; step++)
            {
                double t = step * 0.05;
                sim.Step(0.05, t, players);
                TrafficBatch batch = sim.BatchFor(players[0].Position, (uint)(t * 1000.0));
                if (batch.Vehicles.Count == 0) continue;
                TrafficVehicleState v = batch.Vehicles[0];
                if (v.SpeedKmh < 1f) stoppedId ??= v.Id;
                else if (stoppedId == v.Id && v.SpeedKmh > 15f) { sameVehicleResumed = true; break; }
            }
            Assert.NotNull(stoppedId);
            Assert.True(sameVehicleResumed, "esperava que o mesmo veículo voltasse a andar quando o semáforo ficasse verde");
        }

        [Fact]
        public void TrafficSimulatorDespawnsNonSignalDeadlockButKeepsQueueWaitingForRedLight()
        {
            var points = new List<LanePoint>();
            for (int i = 0; i <= 20; i++)
                points.Add(new LanePoint(new Vector3(0f, 0f, i * 15f), i * 15f, 1f, TrafficFlags.None));

            // 1. Sem semáforo: jogador estacionado na faixa bloqueia o carro AI; após >15 s ele despawna para evitar travamento eterno.
            var openLane = new TrafficLane("livre", points, loop: true, allowsBuses: false);
            var deadlockSim = new TrafficSimulator(
                new MapTrafficGraph(new[] { openLane }, Array.Empty<TrafficStopSignal>()),
                new TrafficConfig(true, 1, 220f, 4),
                seed: 3);
            var parkedPlayer = new[] { new PlayerFocus(new Vector3(0f, 0f, 180f), Vector3.UnitZ) };
            ushort? blockedId = null;
            bool despawned = false;
            for (int step = 0; step < 400; step++)
            {
                deadlockSim.Step(0.1, step * 0.1, parkedPlayer);
                TrafficBatch b = deadlockSim.BatchFor(parkedPlayer[0].Position, (uint)(step * 100));
                if (b.Vehicles.Count > 0)
                {
                    if (blockedId == null && b.Vehicles[0].SpeedKmh < 1f) blockedId = b.Vehicles[0].Id;
                    else if (blockedId != null && b.Vehicles[0].Id != blockedId.Value) { despawned = true; break; }
                }
                else if (blockedId != null)
                {
                    despawned = true;
                    break;
                }
            }
            Assert.NotNull(blockedId);
            Assert.True(despawned, "veículo preso atrás de obstáculo sem semáforo deve ser removido após o timeout");

            // 2. Com semáforo vermelho por 30 s a 20 Hz (dt=0,05 s): veículos que esperam >15 s no vermelho NÃO podem
            //    desaparecer no primeiro tick do verde (quando SpeedMs ainda é 0,16 m/s) e devem voltar a acelerar com o mesmo ID.
            var redThenGreen = new bool[50];
            for (int i = 0; i < 30; i++) redThenGreen[i] = true; // 30 s vermelho, 20 s verde (seed 0 -> offset 0)
            var signal = new TrafficStopSignal(new Vector3(0f, 0f, 150f), seed: 0u, tickInterval: 1f, redThenGreen, pathIndex: 1);
            var signalLane = new TrafficLane("semaforo", points, loop: true, allowsBuses: false);
            var queueSim = new TrafficSimulator(
                new MapTrafficGraph(new[] { signalLane }, new[] { signal }),
                new TrafficConfig(true, 4, 220f, 8),
                seed: 5);
            // Jogador deslocado lateralmente para observar a fila sem bloquear a faixa.
            var observer = new[] { new PlayerFocus(new Vector3(20f, 0f, 150f), Vector3.UnitZ) };
            var stoppedDuration = new Dictionary<ushort, double>();
            var longWaitIds = new HashSet<ushort>();
            var resumedAfterLongWait = new HashSet<ushort>();
            for (int step = 0; step < 900; step++)
            {
                double t = step * 0.05;
                queueSim.Step(0.05, t, observer);
                TrafficBatch b = queueSim.BatchFor(observer[0].Position, (uint)(t * 1000.0));
                foreach (TrafficVehicleState v in b.Vehicles)
                {
                    if (v.SpeedKmh < 1f)
                    {
                        double dur = (stoppedDuration.TryGetValue(v.Id, out double cur) ? cur : 0.0) + 0.05;
                        stoppedDuration[v.Id] = dur;
                        if (dur >= 18.0) longWaitIds.Add(v.Id);
                    }
                    else
                    {
                        if (longWaitIds.Contains(v.Id) && v.SpeedKmh > 15f) resumedAfterLongWait.Add(v.Id);
                        stoppedDuration[v.Id] = 0.0;
                    }
                }
            }
            Assert.NotEmpty(longWaitIds);
            Assert.Equal(longWaitIds.Count, resumedAfterLongWait.Count);
        }
    }
}
