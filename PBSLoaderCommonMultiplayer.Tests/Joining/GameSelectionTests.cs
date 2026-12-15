using System;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Joining;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Joining
{
    public sealed class GameSelectionTests
    {
        static readonly CatalogMap Map = new("GraficosLab.map.txt", "GraficosLab", new string('a', 64), 10);
        static readonly CatalogVehicle Bus = new("Onibus A.ini", "Ônibus A", "Onibus A", new string('b', 64), 20, null, null,
            new[] { "Base.txt", "VG - 2466.txt" });

        static GameSelection Create(CatalogMap? map = null, CatalogVehicle? bus = null, string? skin = null) =>
            GameSelection.Create(map ?? Map, bus ?? Bus, skin, @"L:\conteudo\srv_7777\mapas\GraficosLab", @"L:\conteudo\srv_7777\onibus\Onibus A\");

        [Fact]
        public void WritesWhatTheGameSelectionScreensWouldWrite()
        {
            GameSelection selection = Create();
            Assert.Equal(GameSelection.PrefKeys, selection.Prefs.Select(p => p.Key));
            Assert.Equal(new GamePref("mapa", "ModMap", null), selection.Prefs[0]);
            Assert.Equal(new GamePref("mapamod", "GraficosLab.map.txt", null), selection.Prefs[1]);
            Assert.Equal(new GamePref("ehModMapa", null, 1), selection.Prefs[2]);
            Assert.Equal(new GamePref("onibusDaPasta", "Onibus A.ini", null), selection.Prefs[3]);
            Assert.Equal(new GamePref("usarModBus", null, 1), selection.Prefs[4]);
            Assert.Equal(new GamePref("skinDoMod", "Base.txt", null), selection.Prefs[5]);
            Assert.Equal(new GamePref("ativarGridPrasArvores", null, 0, DefaultNumber: 1), selection.Prefs[6]);
            Assert.Equal(new GamePref("usarTriggerPrasArvores", null, 0, DefaultNumber: 1), selection.Prefs[7]);
            Assert.Equal(("Onibus A.ini", "Base.txt", (byte)1), (selection.Vehicle.VehicleId, selection.Vehicle.Skin, selection.Vehicle.SectionCount));
        }

        [Fact]
        public void FoldersUseForwardSlashesWithOneTrailingSlash()
        {
            GameSelection selection = Create();
            Assert.Equal("L:/conteudo/srv_7777/mapas/GraficosLab/", selection.MapsFolder);
            Assert.Equal("L:/conteudo/srv_7777/onibus/Onibus A/", selection.BusesFolder);
            Assert.Throws<ArgumentException>(() => GameSelection.AsGameFolder(" "));
        }

        [Fact]
        public void ChosenSkinMustBeOneOfTheVehicle()
        {
            Assert.Equal("VG - 2466.txt", Create(skin: "VG - 2466.txt").Vehicle.Skin);
            Assert.Throws<ContentRejectedException>(() => Create(skin: "Outra.txt"));
            Assert.Throws<ContentRejectedException>(() => Create(bus: Bus with { Skins = Array.Empty<string>() }));
        }

        [Theory]
        [InlineData("GraficosLab.txt")]
        [InlineData(".map.txt")]
        [InlineData("../GraficosLab.map.txt")]
        [InlineData("sub/GraficosLab.map.txt")]
        [InlineData("GraficosLab\nehModMapa=0\nx.map.txt")]
        public void UnsafeOrWrongMapFileIsRejected(string mapFile)
        {
            Assert.Throws<ContentRejectedException>(() => Create(map: Map with { MapFile = mapFile }));
        }

        [Theory]
        [InlineData("Onibus A.txt")]
        [InlineData(".ini")]
        [InlineData("..\\Onibus A.ini")]
        [InlineData("Onibus A\r\nusarModBus=0\r\nx.ini")]
        public void UnsafeOrWrongVehicleIdIsRejected(string id)
        {
            Assert.Throws<ContentRejectedException>(() => Create(bus: Bus with { Id = id }));
        }

        [Fact]
        public void UnsafeSkinAndOversizedNamesAreRejected()
        {
            Assert.Throws<ContentRejectedException>(() => Create(bus: Bus with { Skins = new[] { "../Base.txt" } }));
            Assert.Throws<ContentRejectedException>(() => Create(bus: Bus with { Skins = new[] { "Base.png" } }));
            string longId = new string('x', 200) + ".ini";
            Assert.Throws<ContentRejectedException>(() => Create(bus: Bus with { Id = longId }));
        }
    }
}
