using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Threading;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Server.Bots;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Content;
using PBSLoaderCommonMultiplayer.Server.Listing;
using PBSLoaderCommonMultiplayer.Server.Logging;
using PBSLoaderCommonMultiplayer.Server.Traffic;
using PBSLoaderCommonMultiplayer.Server.Transport;
using PBSLoaderCommonMultiplayer.Server.Update;

namespace PBSLoaderCommonMultiplayer.Server
{
    internal static class Program
    {
        const string Usage = @"Uso:
  mp-servidor servir [--config servidor.toml]
  mp-servidor preparar [--config servidor.toml]
  mp-servidor robos --endereco 127.0.0.1:7777 [--quantidade 31] [--segundos 30] [--espalhar 0] [--senha X]
  mp-servidor medir [--quantidade 31] [--segundos 20] [--espalhar 0]
  mp-servidor chave-release --chave <arquivo>
  mp-servidor assinar-release --chave <arquivo> --zip mp-servidor-X.Y.Z.zip [--protocolo N]
";

        internal static int Main(string[] args)
        {
            string command = args.Length > 0 && !args[0].StartsWith("--", StringComparison.Ordinal) ? args[0] : "servir";
            Dictionary<string, string> options = ParseOptions(args);
            try
            {
                return command switch
                {
                    "servir" => ServeUntilCtrlC(args, options),
                    "preparar" => Prepare(options),
                    "robos" => RunBots(options),
                    "medir" => Measure(options),
                    "chave-release" => options.TryGetValue("chave", out string? keyPath) && keyPath.Length > 0
                        ? ReleaseTool.ShowKey(keyPath, Console.Out, Console.Error)
                        : PrintUsage(),
                    "assinar-release" => SignRelease(options),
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

        static int ServeUntilCtrlC(string[] args, Dictionary<string, string> options)
        {
            using var stop = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                stop.Cancel();
            };
            using PosixSignalRegistration terminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, signal =>
            {
                signal.Cancel = true;
                stop.Cancel();
            });
            UpdateEnvironment updates = UpdateEnvironment.Detect();
            int code = Serve(options, stop.Token, PeriodicReport.EveryMinuteMs, updates);
            if (code != ServerRestart.ExitCode || updates.RestartRequested != RestartMode.Relaunch || stop.IsCancellationRequested) return code;
            string processPath = Environment.ProcessPath ?? "dotnet";
            UpdateInstaller supervisor = NewInstaller(updates);
            return ServerRestart.Supervise(() => ServerRestart.ChildStartInfo(processPath, typeof(Program).Assembly.Location, args),
                stop.Token, Console.WriteLine,
                () => supervisor.HasPendingSwap,
                () => Guarded(() => supervisor.RollBackPending("caiu antes de abrir a porta"), false));
        }

        /// <summary>
        /// Sem <paramref name="updates"/> o atualizador fica de fora (testes e ferramentas). Devolve
        /// <see cref="ServerRestart.ExitCode"/> quando sai para trocar de versão.
        /// </summary>
        internal static int Serve(Dictionary<string, string> options, CancellationToken stop, long reportEveryMs, UpdateEnvironment? updates = null)
        {
            // A subida da versão pendente conta antes de ler o servidor.toml: uma versão que recusa a config também volta atrás.
            UpdateInstaller? installer = updates == null ? null : NewInstaller(updates);
            StartupAction recovered = installer == null ? StartupAction.Continue : Guarded(installer.RecoverPending, StartupAction.Continue);
            if (recovered == StartupAction.Stop) return 1;
            if (recovered == StartupAction.Restart) return RestartAfterRollback(options, updates!);

            if (LoadConfig(options) is not ServerConfig config) return 1;
            Updater? updater = installer == null ? null : CreateUpdater(config.Update, updates!, installer);
            if (updater != null && Guarded(installer!.ApplyStaged, StartupAction.Continue) == StartupAction.Restart) return updater.RequestRestart();

            var log = new JsonlSessionLog(config.LogFolder, message => Console.Error.WriteLine(message));
            if (config.Content.AutoPrepare && config.Content.MapFolder.Length > 0 && config.Content.BusFolder.Length > 0)
            {
                PrepareResult prepared = ContentPreparer.Prepare(config, log, Console.Out, () => DateTime.UtcNow);
                if (prepared.Catalog == null)
                {
                    Console.Error.WriteLine("Auto-preparação não concluída:");
                    foreach (string error in prepared.Errors) Console.Error.WriteLine("  - " + error);
                    return 1;
                }
                if (config.MapName.Length == 0) config = config with { MapName = prepared.Catalog.Map.Name };
                Console.WriteLine($"Conteúdo pronto automaticamente: mapa {prepared.Catalog.Map.Name}, {prepared.Catalog.Vehicles.Count} ônibus.");
            }

            ServerIdentity identity;
            try
            {
                identity = ServerIdentity.LoadOrCreate(config.IdentityFile);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                Console.Error.WriteLine($"Não deu para carregar a identidade do servidor ({config.IdentityFile}): {e.Message}");
                return 1;
            }
            Version? swapTo = null;
            using (identity)
            {
                var catalog = new CatalogSnapshot(config.Content.PreparedFolder);
                if (!TryStartContent(config, catalog, out ContentHttpHost? http)) return 1;
                try
                {
                    using var host = new RelayHost(config, log, identity);
                    if (config.Traffic.Enabled && config.Content.MapFolder.Length > 0 && config.MapName.Length > 0)
                    {
                        MapTrafficGraph graph = MapTrafficLoader.Load(config.Content.MapFolder, config.MapName);
                        if (graph.Lanes.Count > 0)
                        {
                            host.Session.Traffic = new TrafficSimulator(graph, config.Traffic);
                            Console.WriteLine($"Tráfego AI sincronizado: {graph.Lanes.Count} faixa(s), {graph.Signals.Count} gatilho(s) de semáforo, até {config.Traffic.MaxVehicles} veículos.");
                        }
                    }
                    using var catalogRefresh = new Timer(_ => _ = catalog.Current, null, 0, CatalogSnapshot.RecheckMs);
                    using Timer? zipWatcher = CreateZipWatcher(config, log, catalog);
                    if (http != null) host.Session.CatalogDigest = () => catalog.Latest?.Digest;
                    try
                    {
                        host.Start();
                    }
                    catch (InvalidOperationException e)
                    {
                        Console.Error.WriteLine($"Não deu para abrir o servidor: {e.Message} (outro servidor na mesma porta?).");
                        return 1;
                    }
                    Console.WriteLine($"Servidor \"{config.ServerName}\" na porta UDP {host.Port}, mapa {config.MapName}, até {config.MaxPlayers} jogadores. Identidade: {identity.ShortFingerprint}. Ctrl+C encerra.");
                    using DirectoryAnnouncer? announcer = config.Directory.Public
                        ? new DirectoryAnnouncer(config, host.Port, identity, () => host.Session.JoinedCount, () => catalog.Latest?.Digest,
                            Console.WriteLine, Console.Error.WriteLine)
                        : null;
                    announcer?.Start();
                    if (updater != null) Guarded(() => { updater.Installer.Confirm(); return true; }, false);
                    using UpdateService? updateService = updater?.Start();
                    using var loopStop = CancellationTokenSource.CreateLinkedTokenSource(stop);
                    var report = new PeriodicReport(host, http?.Stats, reportEveryMs);
                    var activity = new ConnectionActivity(host, http?.Stats);
                    host.Run(loopStop.Token, nowMs =>
                    {
                        report.MaybePrint(nowMs);
                        if (updateService?.ShouldRestart(activity.Count(), nowMs) != true) return;
                        swapTo = updateService.ReadyVersion;
                        loopStop.Cancel();
                    });
                }
                finally
                {
                    http?.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
            }
            if (updater != null && swapTo != null && !stop.IsCancellationRequested)
            {
                Console.WriteLine($"[Atualização] servidor vazio há {config.Update.IdleMinutes} min: trocando para a versão {ReleaseManifest.Format(swapTo)}.");
                // O servidor já parou: com a troca falhando, a volta é na mesma versão de antes.
                Guarded(() => updater.Installer.Apply(swapTo), false);
                return updater.RequestRestart();
            }
            Console.WriteLine("Encerrando.");
            return 0;
        }

        static UpdateInstaller NewInstaller(UpdateEnvironment updates) =>
            new(new UpdateLayout(updates.InstallFolder), updates.Current, Console.WriteLine, Console.Error.WriteLine, updates.UtcNow);

        /// <summary>Falha de disco no atualizador vira aviso: o servidor segue na versão que já tem.</summary>
        static T Guarded<T>(Func<T> step, T fallback)
        {
            try
            {
                return step();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"[Atualização] {e.Message}; seguindo sem mexer nos arquivos.");
                return fallback;
            }
        }

        /// <summary>A volta atrás aconteceu antes de ler o servidor.toml; o modo de reinício sai dele se ainda der para ler.</summary>
        static int RestartAfterRollback(Dictionary<string, string> options, UpdateEnvironment updates)
        {
            string path = options.TryGetValue("config", out string? configPath) ? configPath : "servidor.toml";
            RestartMode configured = ServerConfigLoader.LoadFile(path).Config?.Update.Restart ?? RestartMode.Automatic;
            updates.RestartRequested = ServerRestart.Effective(configured, updates.GetVariable, updates.FileExists, updates.ReadFile)
                ?? RestartMode.Exit;
            return ServerRestart.ExitCode;
        }

        /// <summary>Null quando desligado no servidor.toml ou pelo ambiente; o motivo vai para o console.</summary>
        static Updater? CreateUpdater(UpdateConfig config, UpdateEnvironment updates, UpdateInstaller installer)
        {
            if (!config.Enabled)
            {
                Console.WriteLine("[Atualização] desligada em servidor.toml ([atualizacao] habilitado = false).");
                return null;
            }
            if (ServerRestart.Effective(config.Restart, updates.GetVariable, updates.FileExists, updates.ReadFile) is not RestartMode mode)
            {
                Console.WriteLine("[Atualização] desligada: em Docker a versão nova vem pela imagem. Se o painel relança o servidor quando ele sai, use [atualizacao] reinicio = \"sair\".");
                return null;
            }
            string restart = mode == RestartMode.Exit ? $"sai com o código {ServerRestart.ExitCode} para ser relançado" : "relança a si mesmo";
            Console.WriteLine($"[Atualização] mp-servidor {ReleaseManifest.Format(updates.Current)}: procura versão nova a cada {config.CheckEveryHours} h; troca com o servidor vazio há {config.IdleMinutes} min e {restart}.");
            return new Updater(config, updates, installer, mode);
        }

        sealed record Updater(UpdateConfig Config, UpdateEnvironment Updates, UpdateInstaller Installer, RestartMode Mode)
        {
            public UpdateService Start()
            {
                var checker = new ReleaseChecker(new UpdateLayout(Updates.InstallFolder), Updates.Current, Updates.TrustedKey, Updates.ReleasesUrl,
                    Console.WriteLine, Console.Error.WriteLine, Updates.UtcNow, Updates.Handler);
                var service = new UpdateService(Config, checker, Console.WriteLine, Updates.MinuteMs);
                service.Start(Updates.FirstCheck);
                return service;
            }

            public int RequestRestart()
            {
                Updates.RestartRequested = Mode;
                return ServerRestart.ExitCode;
            }
        }

        // Quando auto_preparar está ativo, vigia novos .zip soltos em pasta_onibus/pasta_mapas e re-prepara em segundo plano.
        static Timer? CreateZipWatcher(ServerConfig config, ISessionLog log, CatalogSnapshot catalog)
        {
            if (!config.Content.AutoPrepare || config.Content.MapFolder.Length == 0 || config.Content.BusFolder.Length == 0)
                return null;
            int busy = 0;
            return new Timer(_ =>
            {
                if (Interlocked.Exchange(ref busy, 1) != 0) return;
                try
                {
                    int changed = ModArchiveImporter.SyncFolder(config.Content.MapFolder, isBusFolder: false, Console.Out)
                        + ModArchiveImporter.SyncFolder(config.Content.BusFolder, isBusFolder: true, Console.Out);
                    if (changed <= 0) return;
                    PrepareResult result = ContentPreparer.Prepare(config, log, Console.Out, () => DateTime.UtcNow);
                    if (result.Catalog != null)
                    {
                        _ = catalog.Current;
                        Console.WriteLine($"Novos mods preparados em tempo real: mapa {result.Catalog.Map.Name}, {result.Catalog.Vehicles.Count} ônibus.");
                    }
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    Console.Error.WriteLine($"Erro ao atualizar mods automaticamente: {e.Message}");
                }
                finally
                {
                    Interlocked.Exchange(ref busy, 0);
                }
            }, null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10));
        }

        // O HTTP sobe antes do relé: com a porta TCP ocupada, o servidor sai com a explicação em vez de cair já anunciado.
        static bool TryStartContent(ServerConfig config, CatalogSnapshot catalog, out ContentHttpHost? http)
        {
            http = null;
            if (!File.Exists(Path.Combine(config.Content.PreparedFolder, ContentPreparer.CatalogFileName)))
            {
                Console.WriteLine($"Sem conteúdo preparado em {config.Content.PreparedFolder}: rode \"mp-servidor preparar\" para os jogadores baixarem mapa e ônibus.");
                return true;
            }
            try
            {
                http = ContentHttpHost.StartAsync(config.Content.PreparedFolder, catalog, config.Port, HttpLimits.Default).GetAwaiter().GetResult();
            }
            catch (IOException e)
            {
                Console.Error.WriteLine($"Não deu para servir o conteúdo na porta TCP {config.Port} (ocupada?): {e.Message}");
                return false;
            }
            Console.WriteLine($"Conteúdo de {config.Content.PreparedFolder} por HTTP na porta TCP {http.Port}.");
            return true;
        }

        internal static int Prepare(Dictionary<string, string> options)
        {
            if (LoadConfig(options) is not ServerConfig config) return 1;
            var log = new JsonlSessionLog(config.LogFolder, message => Console.Error.WriteLine(message));
            PrepareResult result = ContentPreparer.Prepare(config, log, Console.Out, () => DateTime.UtcNow);
            if (result.Catalog == null)
            {
                Console.Error.WriteLine("Preparação não concluída:");
                foreach (string error in result.Errors) Console.Error.WriteLine("  - " + error);
                return 1;
            }
            Console.WriteLine($"Catálogo gravado em {Path.Combine(config.Content.PreparedFolder, ContentPreparer.CatalogFileName)}: mapa {result.Catalog.Map.Name}, {result.Catalog.Vehicles.Count} ônibus.");
            return 0;
        }

        static ServerConfig? LoadConfig(Dictionary<string, string> options)
        {
            string path = options.TryGetValue("config", out string? configPath) ? configPath : "servidor.toml";
            ServerConfigLoader.Result loaded = ServerConfigLoader.LoadFile(path);
            if (loaded.Config != null) return loaded.Config;
            Console.Error.WriteLine($"{path} tem problemas:");
            foreach (string error in loaded.Errors) Console.Error.WriteLine("  - " + error);
            return null;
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

        static int SignRelease(Dictionary<string, string> options)
        {
            if (!options.TryGetValue("chave", out string? keyPath) || keyPath.Length == 0
                || !options.TryGetValue("zip", out string? zipPath) || zipPath.Length == 0)
                return PrintUsage();
            ushort protocol = options.ContainsKey("protocolo")
                ? checked((ushort)Int(options, "protocolo", ProtocolLimits.Version))
                : ProtocolLimits.Version;
            if (protocol == 0) return PrintUsage();
            return ReleaseTool.Sign(keyPath, zipPath, protocol, ReleaseTrust.PublicKey, Console.Out, Console.Error);
        }

        static int Int(Dictionary<string, string> options, string key, int fallback) =>
            options.TryGetValue(key, out string? value) ? int.Parse(value, NumberStyles.Integer, CultureInfo.InvariantCulture) : fallback;

        /// <summary>Quem ainda usa o servidor: vagas ocupadas, inclusive em handshake, e download de conteúdo correndo no HTTP.</summary>
        sealed class ConnectionActivity
        {
            readonly RelayHost _host;
            readonly HttpStats? _http;
            long _lastHttpBytes;

            public ConnectionActivity(RelayHost host, HttpStats? http)
            {
                _host = host;
                _http = http;
            }

            public int Count()
            {
                long sent = _http == null ? 0 : Interlocked.Read(ref _http.BytesSent);
                bool downloading = sent != _lastHttpBytes;
                _lastHttpBytes = sent;
                return _host.Session.SlotCount + (downloading ? 1 : 0);
            }
        }

        sealed class PeriodicReport
        {
            public const long EveryMinuteMs = 60_000;
            readonly RelayHost _host;
            readonly HttpStats? _http;
            readonly long _everyMs;
            long _nextMs;
            long _lastSent;
            long _lastReceived;

            public PeriodicReport(RelayHost host, HttpStats? http, long everyMs)
            {
                _host = host;
                _http = http;
                _everyMs = everyMs;
                _nextMs = everyMs;
            }

            public void MaybePrint(long nowMs)
            {
                if (nowMs < _nextMs) return;
                _nextMs = nowMs + _everyMs;
                long sent = _host.Statistics.BytesSent, received = _host.Statistics.BytesReceived;
                Console.WriteLine(FormattableString.Invariant(
                    $"[{DateTime.Now:HH:mm}] {_host.Session.JoinedCount} jogadores | entrada {(received - _lastReceived) / 1.024 / _everyMs:0.0} KB/s, saída {(sent - _lastSent) / 1.024 / _everyMs:0.0} KB/s | {_host.Session.Stats}{(_http == null ? "" : " | " + _http)}"));
                _lastSent = sent;
                _lastReceived = received;
            }
        }
    }
}
