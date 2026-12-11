using System;
using System.IO;
using System.Net;
using System.Numerics;
using System.Text.Json;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Logging;
using PBSLoaderCommonMultiplayer.Server.Session;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Server
{
    public class ServerConfigTests
    {
        const string Full = @"
[servidor]
nome = ""Servidor do Teste""
porta = 7800
max_jogadores = 16
max_por_ip = 2
senha = ""abc""
[mapa]
nome = ""GraficosLab""
[log]
pasta = ""registros""
";

        [Fact]
        public void PasswordKeepsItsSpaces()
        {
            ServerConfigLoader.Result r = ServerConfigLoader.Parse("[servidor]\nsenha = \"  a b  \"\n[mapa]\nnome = \"X\"", "L:\\base");
            Assert.Empty(r.Errors);
            Assert.Equal("  a b  ", r.Config!.Password);
        }

        [Fact]
        public void FullConfigIsRead()
        {
            ServerConfigLoader.Result r = ServerConfigLoader.Parse(Full, "L:\\base");
            Assert.Empty(r.Errors);
            ServerConfig c = r.Config!;
            Assert.Equal("Servidor do Teste", c.ServerName);
            Assert.Equal(7800, c.Port);
            Assert.Equal(16, c.MaxPlayers);
            Assert.Equal(2, c.MaxPerAddress);
            Assert.True(c.PasswordRequired);
            Assert.Equal("GraficosLab", c.MapName);
            Assert.Equal(Path.Combine("L:\\base", "registros"), c.LogFolder);
        }

        [Fact]
        public void MissingKeysUseDefaults()
        {
            ServerConfig c = ServerConfigLoader.Parse("[mapa]\nnome = \"X\"", "base").Config!;
            Assert.Equal(7777, c.Port);
            Assert.Equal(32, c.MaxPlayers);
            Assert.Equal(4, c.MaxPerAddress);
            Assert.False(c.PasswordRequired);
            Assert.Equal("Servidor PBSU", c.ServerName);
        }

        [Fact]
        public void AbsoluteLogFolderIsKept()
        {
            string absolute = Path.GetFullPath("logs-absolutos");
            ServerConfig c = ServerConfigLoader.Parse($"[mapa]\nnome = \"X\"\n[log]\npasta = '{absolute}'", "base").Config!;
            Assert.Equal(absolute, c.LogFolder);
        }

        [Fact]
        public void AllProblemsAreReportedTogether()
        {
            string toml = @"
servidor = 5
[mapa]
nome = 3
[log]
pasta = ""logs""
";
            ServerConfigLoader.Result r = ServerConfigLoader.Parse(toml, "base");
            Assert.Null(r.Config);
            Assert.Contains(r.Errors, e => e.Contains("[servidor]"));
            Assert.Contains(r.Errors, e => e.Contains("mapa.nome deveria ser texto"));
            Assert.Contains(r.Errors, e => e.Contains("mapa.nome é obrigatório"));
        }

        [Theory]
        [InlineData("porta = 80", "servidor.porta")]
        [InlineData("porta = \"7777\"", "servidor.porta")]
        [InlineData("max_jogadores = 0", "servidor.max_jogadores")]
        [InlineData("max_jogadores = 65", "servidor.max_jogadores")]
        [InlineData("max_por_ip = 0", "servidor.max_por_ip")]
        public void OutOfRangeNumbersAreErrors(string line, string label)
        {
            ServerConfigLoader.Result r = ServerConfigLoader.Parse($"[servidor]\n{line}\n[mapa]\nnome = \"X\"", "base");
            Assert.Contains(r.Errors, e => e.StartsWith(label, StringComparison.Ordinal));
        }

        [Fact]
        public void TextLimitsAreChecked()
        {
            string longName = new string('x', 70);
            string toml = $"[servidor]\nnome = \"{longName}\"\nsenha = \"{new string('s', 129)}\"\n[mapa]\nnome = \"a\\tb\"";
            ServerConfigLoader.Result r = ServerConfigLoader.Parse(toml, "base");
            Assert.Contains(r.Errors, e => e.Contains("servidor.nome passa"));
            Assert.Contains(r.Errors, e => e.Contains("senha passa"));
            Assert.Contains(r.Errors, e => e.Contains("mapa.nome tem caractere de controle"));
        }

        [Fact]
        public void InvalidTomlIsReported()
        {
            ServerConfigLoader.Result r = ServerConfigLoader.Parse("[servidor\nnome=", "base");
            Assert.Null(r.Config);
            Assert.StartsWith("TOML inválido", r.Errors[0]);
        }

        [Fact]
        public void MissingFileIsReported()
        {
            ServerConfigLoader.Result r = ServerConfigLoader.LoadFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".toml"));
            Assert.StartsWith("arquivo não encontrado", r.Errors[0]);
        }

        [Fact]
        public void ExampleFileIsValid()
        {
            string example = Path.Combine(AppContext.BaseDirectory, "servidor.exemplo.toml");
            ServerConfigLoader.Result r = ServerConfigLoader.LoadFile(example);
            Assert.Empty(r.Errors);
            Assert.Equal(Path.Combine(AppContext.BaseDirectory, "logs"), r.Config!.LogFolder);
        }
    }

    public class ServerPartsTests
    {
        [Theory]
        [InlineData("10.1.2.3", "10.1.2.3")]
        [InlineData("::ffff:10.1.2.3", "10.1.2.3")]
        [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd", "2001:db8:1:2::")]
        public void AddressesAreGroupedForLimits(string address, string key)
        {
            Assert.Equal(IPAddress.Parse(key), AddressGrouping.KeyOf(IPAddress.Parse(address)));
        }

        [Fact]
        public void TokenBucketRefillsOverTime()
        {
            var bucket = new TokenBucket(2, 1, 0);
            Assert.True(bucket.TryTake(0));
            Assert.True(bucket.TryTake(0));
            Assert.False(bucket.TryTake(0));
            Assert.False(bucket.IsFull(500));
            Assert.True(bucket.TryTake(1000));
            Assert.False(bucket.TryTake(900));
            Assert.True(bucket.IsFull(10_000));
        }

        [Fact]
        public void InterestIntervalsByDistance()
        {
            Assert.Equal(InterestPolicy.MidIntervalMs, InterestPolicy.IntervalMs(null, Vector3.Zero));
            Assert.Equal(InterestPolicy.NearIntervalMs, InterestPolicy.IntervalMs(Vector3.Zero, new Vector3(200, 0, 0)));
            Assert.Equal(InterestPolicy.MidIntervalMs, InterestPolicy.IntervalMs(Vector3.Zero, new Vector3(600, 0, 0)));
            Assert.Equal(InterestPolicy.FarIntervalMs, InterestPolicy.IntervalMs(Vector3.Zero, new Vector3(601, 0, 0)));
        }

        [Theory]
        [InlineData("192.168.1.77", "192.168.1.0/24")]
        [InlineData("::ffff:10.1.2.3", "10.1.2.0/24")]
        [InlineData("2804:14c:1234:5678:9abc::1", "2804:14c:1234::/48")]
        public void AddressesAreTruncated(string address, string expected)
        {
            Assert.Equal(expected, AddressMasking.Mask(IPAddress.Parse(address)));
        }

        [Fact]
        public void SessionLogAppendsOneJsonLinePerEvent()
        {
            string folder = Path.Combine(Path.GetTempPath(), "mp-log-" + Guid.NewGuid());
            try
            {
                var log = new JsonlSessionLog(folder, _ => { });
                var when = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);
                log.Write(new SessionEvent(when, "joined", 3, "Ana", "10.0.0.0/24", "bus.ini"));
                log.Write(new SessionEvent(when, "left", 3, "Ana"));

                string[] lines = File.ReadAllLines(Path.Combine(folder, "sessao-20261210.jsonl"));
                Assert.Equal(2, lines.Length);
                using JsonDocument first = JsonDocument.Parse(lines[0]);
                Assert.Equal("joined", first.RootElement.GetProperty("operation").GetString());
                Assert.Equal(3, first.RootElement.GetProperty("player_id").GetInt32());
                Assert.False(JsonDocument.Parse(lines[1]).RootElement.TryGetProperty("vehicle", out _));
                Assert.Equal(0, log.FailedWrites);
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [Fact]
        public void SessionLogFailureIsReportedNotThrown()
        {
            string blocker = Path.Combine(Path.GetTempPath(), "mp-log-file-" + Guid.NewGuid());
            File.WriteAllText(blocker, "não é pasta");
            try
            {
                string? reported = null;
                var log = new JsonlSessionLog(blocker, message => reported = message);
                log.Write(new SessionEvent(DateTime.UtcNow, "joined"));
                Assert.Equal(1, log.FailedWrites);
                Assert.NotNull(reported);
            }
            finally
            {
                File.Delete(blocker);
            }
        }

        [Fact]
        public void StatsCopyAndText()
        {
            var stats = new SessionStats { SnapshotsReceived = 3, Kicked = 1 };
            SessionStats copy = stats.Copy();
            stats.SnapshotsReceived = 9;
            Assert.Equal(3, copy.SnapshotsReceived);
            Assert.Contains("kicked 1", copy.ToString());
        }

        [Fact]
        public void OptionsAreParsed()
        {
            var options = PBSLoaderCommonMultiplayer.Server.Program.ParseOptions(new[] { "medir", "--quantidade", "0", "--flag", "--espalhar", "10" });
            Assert.Equal("0", options["quantidade"]);
            Assert.Equal("", options["flag"]);
            Assert.Equal("10", options["espalhar"]);
        }
    }
}
