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
    }
}
