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

        // O servidor usa o mesmo número em UDP (relé) e TCP (conteúdo), então a porta precisa estar livre nos dois.
        static int FreeUdpPort()
        {
            while (true)
            {
                using var probe = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
                int port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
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
        public void PrepareThenServeSharesTheContentOverHttp()
        {
            using var mods = new FakeMods();
            string path = mods.Folder.Write("servidor.toml", System.Text.Encoding.UTF8.GetBytes(mods.Toml().Replace("porta = 7777", $"porta = {FreeUdpPort()}")));

            (int code, string output) = Capture(() => ServerProgram.Main(new[] { "preparar", "--config", path }));
            Assert.Equal(0, code);
            Assert.Contains("Catálogo gravado", output);
            Assert.Contains("3 ônibus", output);

            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(600));
            var options = new Dictionary<string, string> { ["config"] = path };
            (code, output) = Capture(() => ServerProgram.Serve(options, stop.Token, reportEveryMs: 100));
            Assert.Equal(0, code);
            Assert.Contains("por HTTP na porta TCP", output);
            Assert.Contains("| http ", output);
        }

        [Fact]
        public void ServeRefusesToStartWhenTheTcpPortIsTaken()
        {
            using var mods = new FakeMods();
            int port = FreeUdpPort();
            string path = mods.Folder.Write("servidor.toml", System.Text.Encoding.UTF8.GetBytes(mods.Toml().Replace("porta = 7777", $"porta = {port}")));
            Assert.Equal(0, Capture(() => ServerProgram.Main(new[] { "preparar", "--config", path })).Code);

            TcpListener busy = TcpListener.Create(port);
            busy.Start();
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                (int code, string output) = Capture(() => ServerProgram.Serve(new Dictionary<string, string> { ["config"] = path }, deadline.Token, 100));
                Assert.Equal(1, code);
                Assert.Contains($"porta TCP {port}", output);
                Assert.DoesNotContain("Ctrl+C encerra", output);
            }
            finally
            {
                busy.Stop();
            }
        }

        [Fact]
        public void ServeExplainsWhenTheUdpPortIsTaken()
        {
            string folder = Path.Combine(Path.GetTempPath(), "mp-udp-" + Guid.NewGuid());
            Directory.CreateDirectory(folder);
            int port = FreeUdpPort();
            string path = Path.Combine(folder, "servidor.toml");
            File.WriteAllText(path, $"[servidor]\nporta = {port}\n[mapa]\nnome = \"GraficosLab\"");
            using var busy = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Any, port));
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                (int code, string output) = Capture(() => ServerProgram.Serve(new Dictionary<string, string> { ["config"] = path }, deadline.Token, 100));
                Assert.Equal(1, code);
                Assert.Contains($"porta UDP {port} indisponível", output);
                Assert.DoesNotContain("Ctrl+C encerra", output);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Fact]
        public void PrepareListsProblemsAndFails()
        {
            using var mods = new FakeMods();
            string path = mods.Folder.Write("servidor.toml", System.Text.Encoding.UTF8.GetBytes(mods.Toml(buses: "\"Nao Existe.ini\"")));
            (int code, string output) = Capture(() => ServerProgram.Main(new[] { "preparar", "--config", path }));
            Assert.Equal(1, code);
            Assert.Contains("Nao Existe.ini", output);
        }

        [Fact]
        public void ServeWithoutPreparedContentExplainsWhatToDo()
        {
            using var mods = new FakeMods();
            string path = mods.Folder.Write("servidor.toml", System.Text.Encoding.UTF8.GetBytes(mods.Toml().Replace("porta = 7777", $"porta = {FreeUdpPort()}")));
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            (int code, string output) = Capture(() => ServerProgram.Serve(new Dictionary<string, string> { ["config"] = path }, stop.Token, reportEveryMs: 100));
            Assert.Equal(0, code);
            Assert.Contains("mp-servidor preparar", output);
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
