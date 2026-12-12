using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Content;
using PBSLoaderCommonMultiplayer.Server.Logging;
using PBSLoaderCommonMultiplayer.Tests.Content;
using Xunit;
using ServerProgram = PBSLoaderCommonMultiplayer.Server.Program;

namespace PBSLoaderCommonMultiplayer.Tests.Server
{
    public class ModArchiveImporterTests
    {
        static string CreateZip(string zipPath, params (string EntryPath, byte[] Data)[] entries)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
            if (File.Exists(zipPath)) File.Delete(zipPath);
            using ZipArchive archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
            foreach ((string entryPath, byte[] data) in entries)
            {
                ZipArchiveEntry entry = archive.CreateEntry(entryPath, CompressionLevel.Fastest);
                using Stream stream = entry.Open();
                stream.Write(data, 0, data.Length);
            }
            return zipPath;
        }

        [Fact]
        public void ExtractsWrapperFolderBusAndMapZipsAndSkipsUnchanged()
        {
            using var folder = new TempFolder();
            string busesDir = folder.Sub("buses");
            string mapsDir = folder.Sub("maps");
            Directory.CreateDirectory(busesDir);
            Directory.CreateDirectory(mapsDir);

            string busZip = CreateZip(Path.Combine(busesDir, "MeuOnibus.zip"),
                ("PacoteOnibus/MeuOnibus.ini", Encoding.Latin1.GetBytes("[config]\nbaseDir=MeuOnibus\n")),
                ("PacoteOnibus/MeuOnibus/modelo.3ds", new byte[] { 1, 2, 3 }),
                ("PacoteOnibus/MeuOnibus/virus.exe", new byte[] { 9, 9 }),
                ("__MACOSX/PacoteOnibus/._MeuOnibus.ini", new byte[] { 0 }),
                ("PacoteOnibus/Thumbs.db", new byte[] { 0 }),
                ("../../escape.txt", new byte[] { 42 }));

            CreateZip(Path.Combine(mapsDir, "MeuMapa.zip"),
                ("Embrulho/Cidade.map.txt", Encoding.Latin1.GetBytes("[map]\nbaseDir=Cidade\n")),
                ("Embrulho/Cidade/tile.3ds", new byte[] { 4, 5, 6 }));

            var report = new StringWriter();
            int busImported = ModArchiveImporter.SyncFolder(busesDir, isBusFolder: true, report);
            int mapImported = ModArchiveImporter.SyncFolder(mapsDir, isBusFolder: false, report);

            Assert.Equal(1, busImported);
            Assert.Equal(1, mapImported);
            Assert.True(File.Exists(Path.Combine(busesDir, "MeuOnibus.ini")));
            Assert.True(File.Exists(Path.Combine(busesDir, "MeuOnibus", "modelo.3ds")));
            Assert.False(File.Exists(Path.Combine(busesDir, "MeuOnibus", "virus.exe")));
            Assert.False(File.Exists(Path.Combine(folder.Path, "escape.txt")));
            Assert.True(File.Exists(Path.Combine(mapsDir, "Cidade.map.txt")));
            Assert.True(File.Exists(Path.Combine(mapsDir, "Cidade", "tile.3ds")));

            // Segunda chamada sem alteração no zip pula a extração.
            Assert.Equal(0, ModArchiveImporter.SyncFolder(busesDir, isBusFolder: true, report));
            Assert.Equal(0, ModArchiveImporter.SyncFolder(mapsDir, isBusFolder: false, report));

            // Alterar o zip força reextração.
            CreateZip(busZip,
                ("PacoteOnibus/MeuOnibus.ini", Encoding.Latin1.GetBytes("[config]\nbaseDir=MeuOnibus\n[mod]\nname=Atualizado\n")),
                ("PacoteOnibus/MeuOnibus/modelo.3ds", new byte[] { 7, 8, 9, 10 }));
            File.SetLastWriteTimeUtc(busZip, DateTime.UtcNow.AddSeconds(5));

            Assert.Equal(1, ModArchiveImporter.SyncFolder(busesDir, isBusFolder: true, report));
            Assert.Contains("Atualizado", File.ReadAllText(Path.Combine(busesDir, "MeuOnibus.ini")));
        }

        [Fact]
        public void FlatZipAndCorruptZipAreHandledCleanly()
        {
            using var folder = new TempFolder();
            string dir = folder.Sub("buses");
            Directory.CreateDirectory(dir);

            CreateZip(Path.Combine(dir, "Direto.zip"),
                ("Direto.ini", Encoding.Latin1.GetBytes("[config]\nbaseDir=Direto\n")),
                ("Direto/a.txt", Encoding.UTF8.GetBytes("ok")));
            File.WriteAllBytes(Path.Combine(dir, "Corrompido.zip"), new byte[] { 1, 2, 3, 4, 5 });

            var report = new StringWriter();
            int imported = ModArchiveImporter.SyncFolder(dir, isBusFolder: true, report);

            Assert.Equal(1, imported);
            Assert.True(File.Exists(Path.Combine(dir, "Direto.ini")));
            Assert.Contains("Corrompido.zip", report.ToString());
            Assert.Contains("ignorado", report.ToString());
        }

        [Fact]
        public void MissingFolderReturnsZero()
        {
            using var folder = new TempFolder();
            Assert.Equal(0, ModArchiveImporter.SyncFolder(Path.Combine(folder.Path, "nao-existe"), true, TextWriter.Null));
            Assert.Equal(0, ModArchiveImporter.SyncFolder("", false, TextWriter.Null));
        }

        [Fact]
        public void DetectWrapperPrefixHandlesNestedInisAndMixedRoots()
        {
            Assert.Equal("Pack/", ModArchiveImporter.DetectWrapperPrefix(new[]
            {
                "Pack/Bus.ini",
                "Pack/Bus/scripts/sub.ini",
                "Pack/Bus/models/a.3ds",
            }, isBusFolder: true));

            Assert.Equal("", ModArchiveImporter.DetectWrapperPrefix(new[]
            {
                "Bus.ini",
                "Bus/models/a.3ds",
            }, isBusFolder: true));

            Assert.Equal("", ModArchiveImporter.DetectWrapperPrefix(new[]
            {
                "Pack/Bus.ini",
                "OutroArquivo.txt",
            }, isBusFolder: true));

            Assert.Equal("", ModArchiveImporter.DetectWrapperPrefix(new[]
            {
                "Pack/Bus.extra.ini",
            }, isBusFolder: true));
        }

        [Fact]
        public void AutoPrepareDiscoversMapAndBusesFromZipsWithZeroConfig()
        {
            using var folder = new TempFolder();
            string busesDir = folder.Sub("mods/onibus");
            string mapsDir = folder.Sub("mods/mapas");
            Directory.CreateDirectory(busesDir);
            Directory.CreateDirectory(mapsDir);

            CreateZip(Path.Combine(mapsDir, "MapaAuto.zip"),
                ("Wrapper/MapaAuto.map.txt", Encoding.Latin1.GetBytes("[map]\nbaseDir=MapaAuto\n")),
                ("Wrapper/MapaAuto/terreno.3ds", ContentData.Random(256, 1)));
            CreateZip(Path.Combine(busesDir, "BusAuto.zip"),
                ("BusAuto.ini", Encoding.Latin1.GetBytes("[mod]\nname=Bus Auto\n[config]\nbaseDir=BusAuto\n")),
                ("BusAuto/dados.txt", Encoding.UTF8.GetBytes("ok")),
                ("Ignorado.extra.ini", Encoding.Latin1.GetBytes("[config]\nbaseDir=BusAuto\n")));

            string toml = "[servidor]\nnome = \"Auto\"\nporta = 7777\n[mapa]\nnome = \"\"\n[conteudo]\nauto_preparar = true\npasta_onibus = \"mods/onibus\"\npasta_mapas = \"mods/mapas\"\nonibus = []\n";
            ServerConfigLoader.Result loaded = ServerConfigLoader.Parse(toml, folder.Path);
            Assert.Empty(loaded.Errors);
            Assert.True(loaded.Config!.Content.AutoPrepare);

            PrepareResult prepared = ContentPreparer.Prepare(loaded.Config!, new MemoryLog(), new StringWriter(), () => new DateTime(2026, 12, 12, 0, 0, 0, DateTimeKind.Utc));
            Assert.Empty(prepared.Errors);
            Assert.NotNull(prepared.Catalog);
            Assert.Equal("MapaAuto", prepared.Catalog!.Map.Name);
            Assert.Single(prepared.Catalog.Vehicles);
            Assert.Equal("BusAuto.ini", prepared.Catalog.Vehicles[0].Id);
        }

        [Fact]
        public void AutoPrepareReportsMissingOrAmbiguousMapsAndEmptyBuses()
        {
            using var folder = new TempFolder();
            string toml = "[servidor]\nnome = \"Auto\"\nporta = 7777\n[mapa]\nnome = \"\"\n[conteudo]\nauto_preparar = true\npasta_onibus = \"mods/onibus\"\npasta_mapas = \"mods/mapas\"\nonibus = []\n";
            ServerConfig config = ServerConfigLoader.Parse(toml, folder.Path).Config!;

            // Pastas vazias -> erros claros para mapa e ônibus.
            PrepareResult empty = ContentPreparer.Prepare(config, new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            Assert.Null(empty.Catalog);
            Assert.Contains(empty.Errors, e => e.Contains(".map.txt"));
            Assert.Contains(empty.Errors, e => e.Contains(".ini"));

            // Dois mapas sem mapa.nome -> pede desambiguação.
            folder.Write("mods/mapas/A.map.txt", Encoding.Latin1.GetBytes("[map]\nbaseDir=A\n"));
            folder.Write("mods/mapas/B.map.txt", Encoding.Latin1.GetBytes("[map]\nbaseDir=B\n"));
            PrepareResult multi = ContentPreparer.Prepare(config, new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            Assert.Null(multi.Catalog);
            Assert.Contains(multi.Errors, e => e.Contains("vários mapas"));
        }

        [Fact]
        public void WildcardBusListDiscoversAllValidClassicBuses()
        {
            using var mods = new FakeMods();
            ServerConfig config = mods.Config(mods.Toml(buses: "\"*\""));
            PrepareResult result = ContentPreparer.Prepare(config, new MemoryLog(), TextWriter.Null, () => DateTime.UtcNow);
            Assert.Empty(result.Errors);
            Assert.NotNull(result.Catalog);
            Assert.Equal(3, result.Catalog!.Vehicles.Count);
        }

        [Fact]
        public void AutoPrepareRequiresMapNameWhenMapFolderIsMissing()
        {
            using var folder = new TempFolder();
            string toml = "[servidor]\nnome = \"Auto\"\nporta = 7777\n[mapa]\nnome = \"\"\n[conteudo]\nauto_preparar = true\n";
            ServerConfigLoader.Result loaded = ServerConfigLoader.Parse(toml, folder.Path);
            Assert.Contains(loaded.Errors, e => e.Contains("mapa.nome"));
        }
    }

    [Collection("console")]
    public class AutoPrepareServeTests
    {
        [Fact]
        public void ServeAutoPreparesFromZipsOnStartup()
        {
            using var folder = new TempFolder();
            string busesDir = folder.Sub("mods/onibus");
            string mapsDir = folder.Sub("mods/mapas");
            Directory.CreateDirectory(busesDir);
            Directory.CreateDirectory(mapsDir);

            using (ZipArchive mapZip = ZipFile.Open(Path.Combine(mapsDir, "M.zip"), ZipArchiveMode.Create))
            {
                using (Stream s = mapZip.CreateEntry("M.map.txt").Open())
                    s.Write(Encoding.Latin1.GetBytes("[map]\nbaseDir=M\n"));
                using (Stream s = mapZip.CreateEntry("M/a.3ds").Open())
                    s.Write(new byte[] { 1, 2, 3 });
            }
            using (ZipArchive busZip = ZipFile.Open(Path.Combine(busesDir, "B.zip"), ZipArchiveMode.Create))
            {
                using (Stream s = busZip.CreateEntry("B.ini").Open())
                    s.Write(Encoding.Latin1.GetBytes("[config]\nbaseDir=B\n"));
                using (Stream s = busZip.CreateEntry("B/info.txt").Open())
                    s.Write(Encoding.UTF8.GetBytes("ok"));
            }

            int port = FreePort();
            string configPath = folder.Write("servidor.toml", Encoding.UTF8.GetBytes(
                $"[servidor]\nnome = \"AutoServe\"\nporta = {port}\nidentidade = \"id.key\"\n[mapa]\nnome = \"\"\n[log]\npasta = \"logs\"\n[conteudo]\nauto_preparar = true\npasta_onibus = \"mods/onibus\"\npasta_mapas = \"mods/mapas\"\npasta_preparada = \"conteudo\"\nonibus = []\n"));

            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
            TextWriter prevOut = Console.Out, prevErr = Console.Error;
            var output = new StringWriter();
            Console.SetOut(output);
            Console.SetError(output);
            int code;
            try
            {
                code = ServerProgram.Serve(new Dictionary<string, string> { ["config"] = configPath }, stop.Token, 60_000);
            }
            finally
            {
                Console.SetOut(prevOut);
                Console.SetError(prevErr);
            }

            Assert.Equal(0, code);
            Assert.True(File.Exists(Path.Combine(folder.Path, "conteudo", ContentPreparer.CatalogFileName)));
            Assert.Contains("Conteúdo pronto automaticamente: mapa M, 1 ônibus", output.ToString());
        }

        static int FreePort()
        {
            while (true)
            {
                using var probe = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
                int port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
                if (port < 1024) continue;
                try
                {
                    var tcp = new TcpListener(IPAddress.Any, port);
                    tcp.Start();
                    tcp.Stop();
                    return port;
                }
                catch (SocketException)
                {
                }
            }
        }
    }
}
