using System;
using System.IO;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Wire;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Session;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Server
{
    public class MapRandomTests
    {
        [Fact]
        public void SeedMessageRoundTripsAndRejectsExtraBytes()
        {
            Assert.Equal(0xDEADBEEFu, MapRandomSeed.Decode(new MapRandomSeed(0xDEADBEEF).Encode()).Seed);

            byte[] wire = new MapRandomSeed(1).Encode();
            Array.Resize(ref wire, wire.Length + 1);
            Assert.Throws<MalformedPacketException>(() => MapRandomSeed.Decode(wire));
        }

        [Fact]
        public void SeedIsStablePerMapAndIgnoresCase()
        {
            Assert.Equal(MapRandomRules.SeedFor("ON 3DS - CCS f4"), MapRandomRules.SeedFor("on 3ds - ccs F4"));
            Assert.NotEqual(MapRandomRules.SeedFor("GraficosLab"), MapRandomRules.SeedFor("CCS"));
        }

        [Fact]
        public void StepSeedUsesOnlyTheTileFolderName()
        {
            uint seed = MapRandomRules.SeedFor("CCS");
            int fromWindows = MapRandomRules.StepSeed(seed, @"L:\PBSMP\75e3a76a\mapas\CCS\tiles\cantidio sampaio", 3);

            Assert.Equal(fromWindows, MapRandomRules.StepSeed(seed, @"D:\Jogos\mods\maps\CCS\tiles\Cantidio Sampaio\", 3));
            Assert.Equal(fromWindows, MapRandomRules.StepSeed(seed, "cantidio sampaio", 3));
            Assert.NotEqual(fromWindows, MapRandomRules.StepSeed(seed, "cantidio sampaio", 4));
            Assert.NotEqual(fromWindows, MapRandomRules.StepSeed(seed, "outro tile", 3));
            Assert.NotEqual(fromWindows, MapRandomRules.StepSeed(seed + 1, "cantidio sampaio", 3));
            Assert.Equal(MapRandomRules.StepSeed(seed, "", 0), MapRandomRules.StepSeed(seed, null, 0));
        }

        [Fact]
        public void ConfigSharesTheMapRandomByDefaultAndCanTurnItOff()
        {
            Assert.True(ServerConfigLoader.Parse("[mapa]\nnome = \"M\"", Path.GetTempPath()).Config!.SharedMapRandom);
            Assert.False(ServerConfigLoader.Parse("[mapa]\nnome = \"M\"\n[estacionados]\nhabilitado = false", Path.GetTempPath()).Config!.SharedMapRandom);

            ServerConfigLoader.Result bad = ServerConfigLoader.Parse("[mapa]\nnome = \"M\"\n[estacionados]\nhabilitado = 1", Path.GetTempPath());
            Assert.Null(bad.Config);
            Assert.Contains(bad.Errors, e => e.Contains("estacionados.habilitado"));
        }

        [Fact]
        public void JoiningPlayerReceivesTheSeedOnlyWhenEnabled()
        {
            var harness = new SessionHarness();
            int peer = harness.Join();
            Assert.Equal(MapRandomRules.SeedFor("GraficosLab"), MapRandomSeed.Decode(Assert.Single(harness.Transport.To(peer, MessageType.MapRandomSeed))).Seed);

            var disabled = new SessionHarness(sharedMapRandom: false);
            Assert.Empty(disabled.Transport.To(disabled.Join(), MessageType.MapRandomSeed));
        }

        [Fact]
        public void SeedFallsBackToTheServerNameWithoutAMapName()
        {
            var config = new ServerConfig("Servidor X", 7777, 8, 4, "", "", "logs");

            Assert.Equal(MapRandomRules.SeedFor("Servidor X"), GameSession.MapRandomSeedFor(config).Seed);
        }
    }
}
