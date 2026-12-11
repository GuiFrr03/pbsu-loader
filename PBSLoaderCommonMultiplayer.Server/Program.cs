using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using PBSLoaderCommonMultiplayer.Server.Bots;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Logging;
using PBSLoaderCommonMultiplayer.Server.Transport;

namespace PBSLoaderCommonMultiplayer.Server
{
    internal static class Program
    {
        const string Usage = @"Uso:
  mp-servidor servir [--config servidor.toml]
  mp-servidor robos --endereco 127.0.0.1:7777 [--quantidade 31] [--segundos 30] [--espalhar 0] [--senha X]
  mp-servidor medir [--quantidade 31] [--segundos 20] [--espalhar 0]
";

        internal static int Main(string[] args)
        {
            string command = args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal) ? args[0] : "servir";
            Dictionary<string, string> options = ParseOptions(args);
            try
            {
                return command switch
                {
                    "servir" => ServeUntilCtrlC(options),
                    "robos" => RunBots(options),
                    "medir" => Measure(options),
                    _ => PrintUsage(),
                };
            }
            catch (Exception e) when (e is FormatException or OverflowException)
            {
                Console.Error.WriteLine("opção inválida: " + e.Message);
                return 2;
            }
        }

        static int PrintUsage()
        {
            Console.Error.Write(Usage);
            return 2;
        }

        internal static Dictionary<string, string> ParseOptions(string[] args)
        {
            var options = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal)) continue;
                string key = args[i].Substring(2);
                string value = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : "";
                options[key] = value;
            }
            return options;
        }

        static int ServeUntilCtrlC(Dictionary<string, string> options)
        {
            using var stop = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                stop.Cancel();
            };
            return Serve(options, stop.Token, PeriodicReport.EveryMinuteMs);
        }

        internal static int Serve(Dictionary<string, string> options, CancellationToken stop, long reportEveryMs)
        {
            string path = options.TryGetValue("config", out string? configPath) ? configPath : "servidor.toml";
            ServerConfigLoader.Result loaded = ServerConfigLoader.LoadFile(path);
            if (loaded.Config is not ServerConfig config)
            {
                Console.Error.WriteLine($"{path} tem problemas:");
                foreach (string error in loaded.Errors) Console.Error.WriteLine("  - " + error);
                return 1;
            }

            var log = new JsonlSessionLog(config.LogFolder, message => Console.Error.WriteLine(message));
            using var host = new RelayHost(config, log);
            host.Start();
            Console.WriteLine($"Servidor \"{config.ServerName}\" na porta UDP {host.Port}, mapa {config.MapName}, até {config.MaxPlayers} jogadores. Ctrl+C encerra.");

            var report = new PeriodicReport(host, reportEveryMs);
            host.Run(stop, report.MaybePrint);
            Console.WriteLine("Encerrando.");
            return 0;
        }

        internal static int RunBots(Dictionary<string, string> options)
        {
            if (!options.TryGetValue("endereco", out string? address) || !IPEndPoint.TryParse(address, out IPEndPoint? server))
                return PrintUsage();
            SwarmReport report = BotSwarm.Run(server, Int(options, "quantidade", 31), TimeSpan.FromSeconds(Int(options, "segundos", 30)),
                Int(options, "espalhar", 0), options.TryGetValue("senha", out string? password) ? password : "");
            Console.WriteLine(report);
            return report.Joined > 0 ? 0 : 1;
        }

        /// <summary>Servidor e robôs no mesmo processo, numa porta livre: é a medição de banda do ADR.</summary>
        static int Measure(Dictionary<string, string> options)
        {
            int count = Int(options, "quantidade", 31);
            var config = new ServerConfig("Medição", 0, ServerConfig.MaxPlayersLimit, ServerConfig.MaxPlayersLimit, "", "GraficosLab",
                Path.Combine(Path.GetTempPath(), "mp-servidor-medir"));
            using var host = new RelayHost(config, new JsonlSessionLog(config.LogFolder, _ => { }));
            host.Start();
            long sentBefore = 0;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            SwarmReport report = BotSwarm.Run(new IPEndPoint(IPAddress.Loopback, host.Port), count,
                TimeSpan.FromSeconds(Int(options, "segundos", 20)), Int(options, "espalhar", 0), "",
                () =>
                {
                    host.RunOnce();
                    if (sentBefore == 0 && host.Session.JoinedCount == count)
                    {
                        sentBefore = host.Statistics.BytesSent;
                        watch.Restart();
                    }
                });
            double seconds = watch.Elapsed.TotalSeconds;
            Console.WriteLine(report);
            Console.WriteLine(FormattableString.Invariant(
                $"servidor: {(host.Statistics.BytesSent - sentBefore) / 1024.0 / seconds:0.0} KB/s enviados com {host.Session.JoinedCount} jogadores | {host.Session.Stats}"));
            return 0;
        }

        static int Int(Dictionary<string, string> options, string key, int fallback) =>
            options.TryGetValue(key, out string? value) ? int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture) : fallback;

        sealed class PeriodicReport
        {
            public const long EveryMinuteMs = 60_000;
            readonly RelayHost _host;
            readonly long _everyMs;
            long _nextMs;
            long _lastSent;
            long _lastReceived;

            public PeriodicReport(RelayHost host, long everyMs)
            {
                _host = host;
                _everyMs = everyMs;
                _nextMs = everyMs;
            }

            public void MaybePrint(long nowMs)
            {
                if (nowMs < _nextMs) return;
                _nextMs = nowMs + _everyMs;
                long sent = _host.Statistics.BytesSent, received = _host.Statistics.BytesReceived;
                Console.WriteLine(FormattableString.Invariant(
                    $"[{DateTime.Now:HH:mm}] {_host.Session.JoinedCount} jogadores | entrada {(received - _lastReceived) / 1.024 / _everyMs:0.0} KB/s, saída {(sent - _lastSent) / 1.024 / _everyMs:0.0} KB/s | {_host.Session.Stats}"));
                _lastSent = sent;
                _lastReceived = received;
            }
        }
    }
}
