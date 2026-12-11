using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Transport;
using Xunit;
using ServerProgram = PBSLoaderCommonMultiplayer.Server.Program;

namespace PBSLoaderCommonMultiplayer.Tests.Server
{
    [CollectionDefinition("console", DisableParallelization = true)]
    public class ConsoleCollection
    {
    }

    [Collection("console")]
    public class ProgramTests
    {
        static (int Code, string Output) Capture(Func<int> run)
        {
            TextWriter previousOut = Console.Out, previousError = Console.Error;
            var output = new StringWriter();
            Console.SetOut(output);
            Console.SetError(output);
            try
            {
                return (run(), output.ToString());
            }
            finally
            {
                Console.SetOut(previousOut);
                Console.SetError(previousError);
            }
        }

        static int FreeUdpPort()
        {
            using var probe = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
        }

        [Fact]
        public void UnknownCommandPrintsUsage()
        {
            (int code, string output) = Capture(() => ServerProgram.Main(new[] { "voar" }));
            Assert.Equal(2, code);
            Assert.Contains("Uso:", output);
        }

        [Fact]
        public void NumberTooBigIsReported()
        {
            (int code, string output) = Capture(() => ServerProgram.Main(new[] { "medir", "--quantidade", "99999999999999999999" }));
            Assert.Equal(2, code);
            Assert.Contains("opção inválida", output);
        }

        [Fact]
        public void BadNumberIsReported()
        {
            (int code, string output) = Capture(() => ServerProgram.Main(new[] { "medir", "--quantidade", "muitos" }));
            Assert.Equal(2, code);
            Assert.Contains("opção inválida", output);
        }

        [Fact]
        public void ServeWithBrokenConfigListsTheProblems()
        {
            string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".toml");
            File.WriteAllText(path, "[servidor]\nporta = 1");
            try
            {
                (int code, string output) = Capture(() => ServerProgram.Main(new[] { "servir", "--config", path }));
                Assert.Equal(1, code);
                Assert.Contains("servidor.porta", output);
                Assert.Contains("mapa.nome", output);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void ServeRunsUntilStoppedAndReports()
        {
            string folder = Path.Combine(Path.GetTempPath(), "mp-servir-" + Guid.NewGuid());
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "servidor.toml");
            File.WriteAllText(path, $"[servidor]\nporta = {FreeUdpPort()}\n[mapa]\nnome = \"GraficosLab\"");
            try
            {
                using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));
                var options = new Dictionary<string, string> { ["config"] = path };
                (int code, string output) = Capture(() => ServerProgram.Serve(options, stop.Token, reportEveryMs: 100));

                Assert.Equal(0, code);
                Assert.Contains("Servidor \"Servidor PBSU\"", output);
                Assert.Contains("0 jogadores | entrada", output);
                Assert.Contains("Encerrando.", output);
                string log = File.ReadAllText(Directory.GetFiles(Path.Combine(folder, "logs"))[0]);
                Assert.Contains("server_started", log);
                Assert.Contains("server_stopped", log);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Fact]
        public void MeasureRunsServerAndBotsInProcess()
        {
            (int code, string output) = Capture(() => ServerProgram.Main(new[] { "medir", "--quantidade", "2", "--segundos", "1" }));
            Assert.Equal(0, code);
            Assert.Contains("2/2 robôs dentro", output);
            Assert.Contains("servidor:", output);
        }

        [Fact]
        public void BotsCommandNeedsAnAddress()
        {
            Assert.Equal(2, Capture(() => ServerProgram.Main(new[] { "robos", "--endereco", "nada" })).Code);
        }

        [Fact]
        public async Task BotsCommandAgainstARunningServer()
        {
            var config = new ServerConfig("Robôs", 0, 8, 8, "", "GraficosLab", Path.Combine(Path.GetTempPath(), "mp-robos-" + Guid.NewGuid()));
            using var host = new RelayHost(config, new MemoryLog());
            host.Start();
            using var stop = new CancellationTokenSource();
            Task server = Task.Run(() => host.Run(stop.Token));
            try
            {
                (int code, string output) = Capture(() => ServerProgram.Main(new[] { "robos", "--endereco", $"127.0.0.1:{host.Port}", "--quantidade", "2", "--segundos", "1" }));
                Assert.Equal(0, code);
                Assert.Contains("2/2 robôs dentro", output);
            }
            finally
            {
                stop.Cancel();
                await server;
            }
        }

        [Fact]
        public void BotsThatNeverJoinReportFailure()
        {
            (int code, string output) = Capture(() => ServerProgram.Main(new[] { "robos", "--endereco", $"127.0.0.1:{FreeUdpPort()}", "--quantidade", "1", "--segundos", "0" }));
            Assert.Equal(1, code);
            Assert.Contains("0/1 robôs", output);
        }
    }
}
