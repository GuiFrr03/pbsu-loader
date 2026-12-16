using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Update;
using PBSLoaderCommonMultiplayer.Tests.Content;
using Xunit;
using ServerProgram = PBSLoaderCommonMultiplayer.Server.Program;

namespace PBSLoaderCommonMultiplayer.Tests.Server
{
    /// <summary>Pacotes, envelopes e um GitHub de mentira para os testes do atualizador.</summary>
    internal static class UpdateKit
    {
        public static readonly Version Current = new(1, 0, 0);
        public static readonly Version Next = new(1, 1, 0);

        public static byte[] Zip(params (string Name, string Text)[] entries)
        {
            using var memory = new MemoryStream();
            using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach ((string name, string text) in entries)
                {
                    using Stream stream = archive.CreateEntry(name).Open();
                    stream.Write(Encoding.UTF8.GetBytes(text));
                }
            }
            return memory.ToArray();
        }

        public static byte[] ReleaseZip(string dll = "nova") => Zip((ReleaseArchive.EntryAssembly, dll), ("lib/novo.dll", "lib"), ("LEIA-ME.md", "leia"));

        public static ReleaseManifest ManifestFor(Version version, byte[] zip, ushort protocol = ProtocolLimits.Version, long? size = null) =>
            new(ReleaseManifest.ProductName, version, protocol, ReleaseManifest.ZipName(version),
                Convert.ToHexString(SHA256.HashData(zip)).ToLowerInvariant(), size ?? zip.Length);

        public static byte[] ReleaseList(Version version) => JsonSerializer.SerializeToUtf8Bytes(new[]
        {
            new
            {
                tag_name = ReleaseManifest.TagName(version),
                draft = false,
                prerelease = false,
                assets = new[]
                {
                    new { name = ReleaseManifest.ZipName(version), browser_download_url = "https://github.test/zip" },
                    new { name = ReleaseManifest.EnvelopeName(version), browser_download_url = "https://github.test/envelope" },
                },
            },
        });

        /// <summary>Responde cada endereço com os bytes dados; o resto é 404.</summary>
        public static FakeGitHub GitHub(byte[] list, byte[] envelope, byte[] zip) => new(new Dictionary<string, byte[]>
        {
            ["https://api.github.test/releases"] = list,
            ["https://github.test/envelope"] = envelope,
            ["https://github.test/zip"] = zip,
        });

        public static readonly Uri ReleasesUrl = new("https://api.github.test/releases");

        public static void WriteInstalled(TempFolder install, string dll = "velha")
        {
            install.Write(ReleaseArchive.EntryAssembly, Encoding.UTF8.GetBytes(dll));
            install.Write("servidor.toml", Encoding.UTF8.GetBytes("config do operador"));
        }

        public static void Stage(UpdateLayout layout, Version version, string dll = "nova")
        {
            string folder = layout.StagedFolder(version);
            Directory.CreateDirectory(Path.Combine(folder, "lib"));
            File.WriteAllText(Path.Combine(folder, ReleaseArchive.EntryAssembly), dll);
            File.WriteAllText(Path.Combine(folder, "lib", "novo.dll"), "lib");
        }

        public static string Read(TempFolder folder, string relative) => File.ReadAllText(folder.Sub(relative));
    }

    internal static class UpdateInstallerStartup
    {
        /// <summary>A mesma ordem do Serve: pendente primeiro, depois a versão preparada.</summary>
        public static StartupAction OnStartup(this UpdateInstaller installer)
        {
            StartupAction recovered = installer.RecoverPending();
            return recovered != StartupAction.Continue ? recovered : installer.ApplyStaged();
        }
    }

    internal sealed class FakeGitHub : HttpMessageHandler
    {
        readonly Dictionary<string, byte[]> _responses;

        public FakeGitHub(Dictionary<string, byte[]> responses) => _responses = responses;

        public List<HttpRequestMessage> Requests { get; } = new();

        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (Status != HttpStatusCode.OK) return Task.FromResult(new HttpResponseMessage(Status));
            return Task.FromResult(_responses.TryGetValue(request.RequestUri!.ToString(), out byte[]? body)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    public class UpdateServiceTests
    {
        readonly List<string> _info = new();
        readonly List<string> _warn = new();
        static readonly DateTime Now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

        UpdateInstaller Installer(UpdateLayout layout, Version current) => new(layout, current, _info.Add, _warn.Add, () => Now);

        ReleaseChecker Checker(UpdateLayout layout, byte[] trustedKey, FakeGitHub github) =>
            new(layout, UpdateKit.Current, trustedKey, UpdateKit.ReleasesUrl, _info.Add, _warn.Add, () => Now, github);

        // ---------- servidor.toml ----------

        [Fact]
        public void ConfigTurnsTheUpdaterOnByDefault()
        {
            ServerConfigLoader.Result loaded = ServerConfigLoader.Parse("[mapa]\nnome = \"M\"", Path.GetTempPath());
            Assert.Equal(UpdateConfig.Default, loaded.Config!.Update);
            Assert.True(loaded.Config.Update.Enabled);
        }

        [Theory]
        [InlineData("automatico", "Automatic")]
        [InlineData("relancar", "Relaunch")]
        [InlineData("sair", "Exit")]
        public void ConfigReadsTheUpdateSection(string restart, string expectedMode)
        {
            ServerConfigLoader.Result loaded = ServerConfigLoader.Parse(
                $"[mapa]\nnome = \"M\"\n[atualizacao]\nhabilitado = false\nverificar_a_cada_horas = 12\nminutos_vazio = 3\nreinicio = \"{restart}\"",
                Path.GetTempPath());
            Assert.Equal(new UpdateConfig(false, 12, 3, Enum.Parse<RestartMode>(expectedMode)), loaded.Config!.Update);
        }

        [Fact]
        public void ConfigListsEveryBadUpdateValue()
        {
            ServerConfigLoader.Result loaded = ServerConfigLoader.Parse(
                "[mapa]\nnome = \"M\"\n[atualizacao]\nhabilitado = \"sim\"\nverificar_a_cada_horas = 0\nminutos_vazio = 2000\nreinicio = \"talvez\"",
                Path.GetTempPath());
            Assert.Null(loaded.Config);
            Assert.Contains(loaded.Errors, e => e.Contains("atualizacao.habilitado"));
            Assert.Contains(loaded.Errors, e => e.Contains("atualizacao.verificar_a_cada_horas"));
            Assert.Contains(loaded.Errors, e => e.Contains("atualizacao.minutos_vazio"));
            Assert.Contains(loaded.Errors, e => e.Contains("atualizacao.reinicio"));
        }

        [Fact]
        public void TheKitExampleConfigStillLoads()
        {
            string kit = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "PBSLoaderCommonMultiplayer.Server", "kit", "servidor.exemplo.toml");
            string text = File.ReadAllText(kit).Replace("nome = \"\"", "nome = \"M\"");
            ServerConfigLoader.Result loaded = ServerConfigLoader.Parse(text, Path.GetTempPath());
            Assert.Empty(loaded.Errors);
            Assert.Equal(UpdateConfig.Default, loaded.Config!.Update);
        }

        // ---------- zip da release ----------

        [Fact]
        public void ArchiveExtractsTheReleaseFiles()
        {
            using var folder = new TempFolder();
            Assert.True(ReleaseArchive.Extract(UpdateKit.ReleaseZip(), folder.Sub("x"), out string reason), reason);
            Assert.Equal("nova", File.ReadAllText(folder.Sub("x/mp-servidor.dll")));
            Assert.Equal("lib", File.ReadAllText(folder.Sub("x/lib/novo.dll")));
        }

        [Theory]
        [InlineData("../fora.dll")]
        [InlineData("/raiz.dll")]
        [InlineData("C:/unidade.dll")]
        [InlineData("a/./b.dll")]
        [InlineData("a//b.dll")]
        [InlineData("anterior/x.dll")]
        [InlineData("ATUALIZACAO/x.dll")]
        [InlineData("servidor.toml")]
        [InlineData("ctl\u0001.dll")]
        public void ArchiveRefusesUnsafeOrReservedEntries(string name)
        {
            using var folder = new TempFolder();
            byte[] zip = UpdateKit.Zip((ReleaseArchive.EntryAssembly, "x"), (name, "mal"));
            Assert.False(ReleaseArchive.Extract(zip, folder.Sub("x"), out string reason));
            Assert.NotEmpty(reason);
            Assert.False(File.Exists(Path.Combine(folder.Path, "fora.dll")));
        }

        [Fact]
        public void ArchiveRefusesPackagesWithoutTheServerOrTooBigOrBroken()
        {
            using var folder = new TempFolder();
            Assert.False(ReleaseArchive.Extract(UpdateKit.Zip(("outro.dll", "x")), folder.Sub("a"), out string missing));
            Assert.Contains(ReleaseArchive.EntryAssembly, missing);

            Assert.False(ReleaseArchive.Extract(UpdateKit.ReleaseZip(new string('x', 100)), folder.Sub("b"), out string big, maxExtractedBytes: 50));
            Assert.Contains("50 bytes", big);

            Assert.False(ReleaseArchive.Extract(new byte[] { 1, 2, 3, 4 }, folder.Sub("c"), out string broken));
            Assert.Contains("corrompido", broken);

            var many = Enumerable.Range(0, ReleaseArchive.MaxEntries + 1).Select(i => ($"f{i}.txt", "")).ToArray();
            Assert.False(ReleaseArchive.Extract(UpdateKit.Zip(many), folder.Sub("d"), out string tooMany));
            Assert.Contains("arquivos", tooMany);
        }

        // ---------- troca, confirmação e volta atrás ----------

        [Fact]
        public void ApplySwapsTheFilesKeepsThePreviousOnesAndConfirmsOnTheNextStart()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install);
            var layout = new UpdateLayout(install.Path);
            UpdateKit.Stage(layout, UpdateKit.Next);

            Assert.True(Installer(layout, UpdateKit.Current).Apply(UpdateKit.Next));

            Assert.Equal("nova", UpdateKit.Read(install, "mp-servidor.dll"));
            Assert.Equal("lib", UpdateKit.Read(install, "lib/novo.dll"));
            Assert.Equal("velha", UpdateKit.Read(install, "anterior/mp-servidor.dll"));
            Assert.Equal("config do operador", UpdateKit.Read(install, "servidor.toml"));
            Assert.False(Directory.Exists(layout.StagedFolder(UpdateKit.Next)));
            Assert.True(File.Exists(layout.PendingFile));

            UpdateInstaller started = Installer(layout, UpdateKit.Next);
            Assert.Equal(StartupAction.Continue, started.OnStartup());
            started.Confirm();

            Assert.False(File.Exists(layout.PendingFile));
            string history = File.ReadAllText(layout.HistoryFile);
            Assert.Contains("\"operation\":\"aplicada\",\"from\":\"1.0.0\",\"to\":\"1.1.0\"", history);
            Assert.Contains("\"operation\":\"confirmada\"", history);
            Assert.Contains(_info, line => line.Contains("versão 1.1.0 confirmada"));
        }

        [Fact]
        public void ConfirmIgnoresAPendingSwapOfAnotherVersion()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install);
            var layout = new UpdateLayout(install.Path);
            UpdateKit.Stage(layout, UpdateKit.Next);
            Installer(layout, UpdateKit.Current).Apply(UpdateKit.Next);

            Installer(layout, UpdateKit.Current).Confirm();
            Installer(layout, UpdateKit.Current).Confirm();

            Assert.True(File.Exists(layout.PendingFile));
        }

        [Fact]
        public void AVersionThatNeverOpensThePortIsRolledBackAndRefused()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install);
            var layout = new UpdateLayout(install.Path);
            UpdateKit.Stage(layout, UpdateKit.Next);
            Installer(layout, UpdateKit.Current).Apply(UpdateKit.Next);
            for (int start = 0; start < UpdateInstaller.MaxUnconfirmedStarts; start++)
                Assert.Equal(StartupAction.Continue, Installer(layout, UpdateKit.Next).OnStartup());

            Assert.Equal(StartupAction.Restart, Installer(layout, UpdateKit.Next).OnStartup());

            Assert.Equal("velha", UpdateKit.Read(install, "mp-servidor.dll"));
            Assert.False(File.Exists(install.Sub("lib/novo.dll")));
            Assert.False(File.Exists(layout.PendingFile));
            Assert.Contains(UpdateKit.Next, layout.Refused());
            Assert.Contains("\"operation\":\"desfeita\"", File.ReadAllText(layout.HistoryFile));
            Assert.Contains(_warn, line => line.Contains("sem abrir a porta"));

            UpdateKit.Stage(layout, UpdateKit.Next);
            Assert.Null(Installer(layout, UpdateKit.Current).FindStaged());
        }

        [Fact]
        public void StartupAppliesAStagedVersionAndCleansLeftovers()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install);
            var layout = new UpdateLayout(install.Path);
            UpdateKit.Stage(layout, UpdateKit.Next);
            UpdateKit.Stage(layout, new Version(0, 9, 0));
            Directory.CreateDirectory(layout.PartialFolder(new Version(1, 2, 0)));
            Directory.CreateDirectory(layout.DiscardFolder);
            File.WriteAllText(Path.Combine(layout.DiscardFolder, "lixo"), "x");
            install.Write("anterior/antiga.dll", Encoding.UTF8.GetBytes("de duas versões atrás"));

            Assert.Equal(StartupAction.Restart, Installer(layout, UpdateKit.Current).OnStartup());

            Assert.Equal("nova", UpdateKit.Read(install, "mp-servidor.dll"));
            Assert.False(Directory.Exists(layout.StagedFolder(new Version(0, 9, 0))));
            Assert.False(Directory.Exists(layout.PartialFolder(new Version(1, 2, 0))));
            Assert.False(File.Exists(install.Sub("anterior/antiga.dll")));
            Assert.Contains(_info, line => line.Contains("aplicando na subida a versão 1.1.0"));
        }

        [Fact]
        public void StartupWithNothingToDoContinues()
        {
            using var install = new TempFolder();
            var layout = new UpdateLayout(install.Path);
            Assert.Equal(StartupAction.Continue, Installer(layout, UpdateKit.Current).OnStartup());
            Directory.CreateDirectory(layout.StateFolder);
            Assert.Equal(StartupAction.Continue, Installer(layout, UpdateKit.Current).OnStartup());
            Assert.Empty(_warn);
        }

        [Fact]
        public void StartupRestoresASwapInterruptedHalfway()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install, dll: "nova");
            install.Write("anterior/mp-servidor.dll", Encoding.UTF8.GetBytes("velha"));
            install.Write("lib/novo.dll", Encoding.UTF8.GetBytes("lib"));
            var layout = new UpdateLayout(install.Path);
            WritePending(layout, new PendingUpdate("1.1.0", "1.0.0", 0, new[] { "mp-servidor.dll" }, new[] { "lib/novo.dll" }));

            Assert.Equal(StartupAction.Continue, Installer(layout, UpdateKit.Current).OnStartup());

            Assert.Equal("velha", UpdateKit.Read(install, "mp-servidor.dll"));
            Assert.False(File.Exists(install.Sub("lib/novo.dll")));
            Assert.False(File.Exists(layout.PendingFile));
            Assert.Contains(_warn, line => line.Contains("ficou pela metade"));
        }

        [Fact]
        public void StartupDropsThePendingSwapWhenTheOperatorUpdatedByHand()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install, dll: "manual");
            install.Write("anterior/mp-servidor.dll", Encoding.UTF8.GetBytes("velha"));
            var layout = new UpdateLayout(install.Path);
            WritePending(layout, new PendingUpdate("1.1.0", "1.0.0", 0, new[] { "mp-servidor.dll" }, Array.Empty<string>()));

            Assert.Equal(StartupAction.Continue, Installer(layout, new Version(2, 0, 0)).OnStartup());

            Assert.Equal("manual", UpdateKit.Read(install, "mp-servidor.dll"));
            Assert.False(File.Exists(layout.PendingFile));
        }

        [Theory]
        [InlineData("não é json")]
        [InlineData("{\"version\":\"1.1.0\",\"previous\":\"1.0.0\",\"starts\":0,\"replaced\":[\"../../fora.dll\"],\"added\":[]}")]
        [InlineData("{\"version\":\"x\",\"previous\":\"1.0.0\",\"starts\":0,\"replaced\":[],\"added\":[]}")]
        [InlineData("{\"version\":\"1.1.0\",\"previous\":\"1.0.0\",\"starts\":0}")]
        [InlineData("null")]
        public void StartupIgnoresAnUnreadableOrUnsafePendingFile(string json)
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install);
            var layout = new UpdateLayout(install.Path);
            install.Write("atualizacao/pendente.json", Encoding.UTF8.GetBytes(json));

            Assert.Equal(StartupAction.Continue, Installer(layout, UpdateKit.Next).OnStartup());

            Assert.False(File.Exists(layout.PendingFile));
            Assert.Equal("velha", UpdateKit.Read(install, "mp-servidor.dll"));
            Assert.Contains(_warn, line => line.Contains("ilegível"));
        }

        [Fact]
        public void AFailedSwapPutsTheOldFilesBackAndRefusesTheVersion()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install);
            Directory.CreateDirectory(install.Sub("lib/novo.dll"));
            var layout = new UpdateLayout(install.Path);
            UpdateKit.Stage(layout, UpdateKit.Next);

            Assert.Equal(StartupAction.Continue, Installer(layout, UpdateKit.Current).OnStartup());

            Assert.Equal("velha", UpdateKit.Read(install, "mp-servidor.dll"));
            Assert.Contains(UpdateKit.Next, layout.Refused());
            Assert.False(File.Exists(layout.PendingFile));
            Assert.False(Directory.Exists(layout.StagedFolder(UpdateKit.Next)));
            Assert.Contains("\"operation\":\"falhou\"", File.ReadAllText(layout.HistoryFile));
            Assert.Contains(_warn, line => line.Contains("Atualize à mão"));
        }

        [Fact]
        public void RestoreReportsFilesThatCouldNotGoBack()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install, dll: "nova");
            install.Write("anterior/mp-servidor.dll", Encoding.UTF8.GetBytes("velha"));
            var layout = new UpdateLayout(install.Path);
            // Um arquivo ocupando o caminho da pasta de descartados impede tirar o arquivo novo do lugar.
            install.Write("atualizacao/descartados", Array.Empty<byte>());
            WritePending(layout, new PendingUpdate("1.1.0", "1.0.0", 0, new[] { "mp-servidor.dll" }, Array.Empty<string>()));

            Installer(layout, UpdateKit.Current).OnStartup();

            Assert.Contains(_warn, line => line.Contains("não voltaram"));
        }

        static void WritePending(UpdateLayout layout, PendingUpdate pending)
        {
            Directory.CreateDirectory(layout.StateFolder);
            File.WriteAllBytes(layout.PendingFile,
                JsonSerializer.SerializeToUtf8Bytes(pending, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        }

        // ---------- busca e download ----------

        [Fact]
        public async Task CheckerStagesASignedRelease()
        {
            using var install = new TempFolder();
            var layout = new UpdateLayout(install.Path);
            using ServerIdentity key = ServerIdentity.Create();
            byte[] zip = UpdateKit.ReleaseZip();
            var github = UpdateKit.GitHub(UpdateKit.ReleaseList(UpdateKit.Next), ReleaseEnvelope.Create(UpdateKit.ManifestFor(UpdateKit.Next, zip), key), zip);
            using ReleaseChecker checker = Checker(layout, key.PublicKey, github);

            Assert.Equal(UpdateKit.Next, await checker.CheckAsync(CancellationToken.None));

            Assert.Equal("nova", File.ReadAllText(Path.Combine(layout.StagedFolder(UpdateKit.Next), "mp-servidor.dll")));
            Assert.Contains("\"operation\":\"baixada\"", File.ReadAllText(layout.HistoryFile));
            Assert.Empty(_warn);
            Assert.Equal("mp-servidor/1.0.0", github.Requests[0].Headers.UserAgent.ToString());
            Assert.Contains("application/vnd.github+json", github.Requests[0].Headers.Accept.ToString());

            github.Requests.Clear();
            Assert.Equal(UpdateKit.Next, await checker.CheckAsync(CancellationToken.None));
            Assert.Single(github.Requests);
        }

        [Fact]
        public async Task CheckerFindsNothingWhenThereIsNoNewerRelease()
        {
            using var install = new TempFolder();
            using ServerIdentity key = ServerIdentity.Create();
            var github = UpdateKit.GitHub(UpdateKit.ReleaseList(UpdateKit.Current), Array.Empty<byte>(), Array.Empty<byte>());
            using ReleaseChecker checker = Checker(new UpdateLayout(install.Path), key.PublicKey, github);

            Assert.Null(await checker.CheckAsync(CancellationToken.None));
            Assert.Empty(_warn);
        }

        public enum Tampering
        {
            ForeignKey,
            EnvelopeOfAnotherVersion,
            WrongHash,
            ShorterThanPromised,
            LongerThanPromised,
            UnsafeZip,
            ListUnavailable,
        }

        [Theory]
        [InlineData(Tampering.ForeignKey, "assinatura")]
        [InlineData(Tampering.EnvelopeOfAnotherVersion, "envelope assinado é da versão 1.2.0")]
        [InlineData(Tampering.WrongHash, "SHA-256")]
        [InlineData(Tampering.ShorterThanPromised, "o manifesto diz")]
        [InlineData(Tampering.LongerThanPromised, "passa de")]
        [InlineData(Tampering.UnsafeZip, "caminho inválido")]
        [InlineData(Tampering.ListUnavailable, "respondeu 500")]
        public async Task CheckerRefusesATamperedRelease(Tampering tampering, string expected)
        {
            using var install = new TempFolder();
            var layout = new UpdateLayout(install.Path);
            using ServerIdentity key = ServerIdentity.Create();
            using ServerIdentity stranger = ServerIdentity.Create();
            byte[] zip = tampering == Tampering.UnsafeZip
                ? UpdateKit.Zip((ReleaseArchive.EntryAssembly, "x"), ("../fora.dll", "x"))
                : UpdateKit.ReleaseZip();
            ReleaseManifest manifest = tampering switch
            {
                Tampering.EnvelopeOfAnotherVersion => UpdateKit.ManifestFor(new Version(1, 2, 0), zip),
                Tampering.WrongHash => UpdateKit.ManifestFor(UpdateKit.Next, zip) with { Sha256 = new string('0', 64) },
                Tampering.ShorterThanPromised => UpdateKit.ManifestFor(UpdateKit.Next, zip, size: zip.Length + 10),
                Tampering.LongerThanPromised => UpdateKit.ManifestFor(UpdateKit.Next, zip, size: zip.Length - 10),
                _ => UpdateKit.ManifestFor(UpdateKit.Next, zip),
            };
            byte[] envelope = ReleaseEnvelope.Create(manifest, tampering == Tampering.ForeignKey ? stranger : key);
            var github = UpdateKit.GitHub(UpdateKit.ReleaseList(UpdateKit.Next), envelope, zip);
            if (tampering == Tampering.ListUnavailable) github.Status = HttpStatusCode.InternalServerError;
            using ReleaseChecker checker = Checker(layout, key.PublicKey, github);

            Assert.Null(await checker.CheckAsync(CancellationToken.None));

            Assert.Contains(_warn, line => line.Contains(expected));
            Assert.False(Directory.Exists(layout.StagedFolder(UpdateKit.Next)));
            Assert.False(Directory.Exists(layout.PartialFolder(UpdateKit.Next)));
            Assert.False(File.Exists(Path.Combine(layout.StateFolder, "fora.dll")));
        }

        [Fact]
        public async Task CheckerRefusesAnOversizedAnnouncedDownload()
        {
            using var install = new TempFolder();
            using ServerIdentity key = ServerIdentity.Create();
            var github = new SizedResponse(ReleaseSelector.MaxListBytes + 1);
            using var oversized = new ReleaseChecker(new UpdateLayout(install.Path), UpdateKit.Current, key.PublicKey, UpdateKit.ReleasesUrl,
                _info.Add, _warn.Add, () => Now, github);

            Assert.Null(await oversized.CheckAsync(CancellationToken.None));
            Assert.Contains(_warn, line => line.Contains("passa de"));
        }

        [Fact]
        public async Task CheckerSkipsAVersionRolledBackBefore()
        {
            using var install = new TempFolder();
            var layout = new UpdateLayout(install.Path);
            layout.Refuse(UpdateKit.Next);
            using ServerIdentity key = ServerIdentity.Create();
            var github = UpdateKit.GitHub(UpdateKit.ReleaseList(UpdateKit.Next), Array.Empty<byte>(), Array.Empty<byte>());
            using ReleaseChecker checker = Checker(layout, key.PublicKey, github);

            Assert.Null(await checker.CheckAsync(CancellationToken.None));
            Assert.Single(github.Requests);
            Assert.Contains(_info, line => line.Contains("já foi desfeita"));
        }

        [Fact]
        public async Task CheckerWarnsAboutAProtocolJumpAndStillStages()
        {
            using var install = new TempFolder();
            var layout = new UpdateLayout(install.Path);
            using ServerIdentity key = ServerIdentity.Create();
            byte[] zip = UpdateKit.ReleaseZip();
            ReleaseManifest manifest = UpdateKit.ManifestFor(UpdateKit.Next, zip, protocol: ProtocolLimits.Version + 1);
            using ReleaseChecker checker = Checker(layout, key.PublicKey,
                UpdateKit.GitHub(UpdateKit.ReleaseList(UpdateKit.Next), ReleaseEnvelope.Create(manifest, key), zip));

            Assert.Equal(UpdateKit.Next, await checker.CheckAsync(CancellationToken.None));
            Assert.Contains(_warn, line => line.Contains($"usa o protocolo {ProtocolLimits.Version + 1}"));
        }

        sealed class SizedResponse : HttpMessageHandler
        {
            readonly long _length;

            public SizedResponse(long length) => _length = length;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var content = new ByteArrayContent(new byte[1]);
                content.Headers.ContentLength = _length;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
            }
        }

        // ---------- quando trocar ----------

        [Fact]
        public async Task TheServiceAsksForARestartOnlyWithAReadyVersionAndAnEmptyServer()
        {
            using var install = new TempFolder();
            using ServerIdentity key = ServerIdentity.Create();
            byte[] zip = UpdateKit.ReleaseZip();
            var github = UpdateKit.GitHub(UpdateKit.ReleaseList(UpdateKit.Next), ReleaseEnvelope.Create(UpdateKit.ManifestFor(UpdateKit.Next, zip), key), zip);
            var config = new UpdateConfig(true, 6, 2, RestartMode.Automatic);
            using var service = new UpdateService(config, Checker(new UpdateLayout(install.Path), key.PublicKey, github), _info.Add, minuteMs: 1000);

            Assert.False(service.ShouldRestart(0, 0));
            Assert.False(service.ShouldRestart(0, 5000));

            await service.CheckOnceAsync();
            Assert.Equal(UpdateKit.Next, service.ReadyVersion);
            Assert.True(service.ShouldRestart(0, 5000));

            Assert.False(service.ShouldRestart(3, 6000));
            Assert.False(service.ShouldRestart(0, 7000));
            Assert.False(service.ShouldRestart(0, 8999));
            Assert.True(service.ShouldRestart(0, 9000));
            Assert.Contains(_info, line => line.Contains("pronta; troca quando o servidor ficar 2 min sem jogadores"));
        }

        [Fact]
        public void TheServiceChecksOnItsTimerAndStopsCleanly()
        {
            using var install = new TempFolder();
            using ServerIdentity key = ServerIdentity.Create();
            var github = UpdateKit.GitHub(UpdateKit.ReleaseList(UpdateKit.Current), Array.Empty<byte>(), Array.Empty<byte>());
            var service = new UpdateService(UpdateConfig.Default, Checker(new UpdateLayout(install.Path), key.PublicKey, github), _info.Add);
            service.Start(TimeSpan.Zero);
            SpinWait.SpinUntil(() => github.Requests.Count > 0, 5000);
            service.Dispose();
            Assert.NotEmpty(github.Requests);
        }

        // ---------- reinício ----------

        static string? SystemdProc(string path) => path switch
        {
            "/proc/self/stat" => "4242 (mp (servidor)) S 1 4242 4242 0 -1",
            "/proc/1/comm" => "systemd\n",
            _ => null,
        };

        [Theory]
        [InlineData("4242 (dotnet) S 900 4242", "bash")]
        [InlineData("sem parêntese", "systemd")]
        [InlineData("4242 (dotnet)", "systemd")]
        [InlineData(null, "systemd")]
        public void ATerminalThatInheritedInvocationIdIsNotTakenForSystemd(string? stat, string parent)
        {
            RestartMode? mode = ServerRestart.Effective(RestartMode.Automatic, name => name == "INVOCATION_ID" ? "abc" : null, _ => false,
                path => path == "/proc/self/stat" ? stat : parent);
            Assert.Equal(RestartMode.Relaunch, mode);
        }

        [Fact]
        public void TheRealEnvironmentPointsAtThisBuildAndReadsFilesSafely()
        {
            using var folder = new TempFolder();
            string file = folder.Write("stat", Encoding.UTF8.GetBytes("conteúdo"));

            UpdateEnvironment detected = UpdateEnvironment.Detect();

            Assert.Equal(Path.GetFullPath(AppContext.BaseDirectory), Path.GetFullPath(detected.InstallFolder));
            Assert.Equal(3, detected.Current.ToString().Split('.').Length);
            Assert.Equal(ReleaseTrust.PublicKey, detected.TrustedKey);
            Assert.InRange(detected.FirstCheck, TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(12));
            Assert.Equal("conteúdo", detected.ReadFile(file));
            Assert.Null(detected.ReadFile(folder.Sub("nao-existe/stat")));
            Assert.Null(detected.ReadFile(folder.Path));
        }

        [Fact]
        public void ApplyStagedWaitsWhileThePreviousSwapIsUnconfirmed()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install);
            var layout = new UpdateLayout(install.Path);
            UpdateKit.Stage(layout, UpdateKit.Next);
            Installer(layout, UpdateKit.Current).Apply(UpdateKit.Next);
            UpdateKit.Stage(layout, new Version(1, 2, 0), dll: "mais nova");

            Assert.Equal(StartupAction.Continue, Installer(layout, UpdateKit.Next).OnStartup());

            Assert.Equal("nova", UpdateKit.Read(install, "mp-servidor.dll"));
            Assert.Equal("velha", UpdateKit.Read(install, "anterior/mp-servidor.dll"));
        }

        [Fact]
        public void ARollbackThatCannotRestoreEverythingStopsAndKeepsThePendingSwap()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install, dll: "nova");
            install.Write("anterior/mp-servidor.dll", Encoding.UTF8.GetBytes("velha"));
            install.Write("atualizacao/descartados", Array.Empty<byte>());
            var layout = new UpdateLayout(install.Path);
            WritePending(layout, new PendingUpdate("1.1.0", "1.0.0", UpdateInstaller.MaxUnconfirmedStarts, new[] { "mp-servidor.dll" }, Array.Empty<string>()));

            Assert.Equal(StartupAction.Stop, Installer(layout, UpdateKit.Next).OnStartup());

            Assert.True(File.Exists(layout.PendingFile));
            Assert.DoesNotContain(UpdateKit.Next, layout.Refused());
        }

        [Fact]
        public void TheSupervisorCanRollBackAVersionItDidNotStartFrom()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install);
            var layout = new UpdateLayout(install.Path);
            UpdateKit.Stage(layout, UpdateKit.Next);
            Installer(layout, UpdateKit.Current).Apply(UpdateKit.Next);
            UpdateInstaller supervisor = Installer(layout, new Version(0, 9, 0));

            Assert.True(supervisor.HasPendingSwap);
            Assert.True(supervisor.RollBackPending("caiu"));

            Assert.Equal("velha", UpdateKit.Read(install, "mp-servidor.dll"));
            Assert.False(supervisor.HasPendingSwap);
            Assert.Contains(UpdateKit.Next, layout.Refused());
            Assert.False(supervisor.RollBackPending("de novo"));
        }

        [Fact]
        public void ArchiveRefusesEntriesThatOnlyDifferInCase()
        {
            using var folder = new TempFolder();
            byte[] zip = UpdateKit.Zip((ReleaseArchive.EntryAssembly, "x"), ("Lib.dll", "a"), ("lib.dll", "b"));
            Assert.False(ReleaseArchive.Extract(zip, folder.Sub("x"), out string reason));
            Assert.Contains("repetido", reason);
        }

        [Fact]
        public async Task ABrokenSignedZipIsRefusedForGood()
        {
            using var install = new TempFolder();
            var layout = new UpdateLayout(install.Path);
            using ServerIdentity key = ServerIdentity.Create();
            byte[] zip = UpdateKit.ReleaseZip();
            ReleaseManifest manifest = UpdateKit.ManifestFor(UpdateKit.Next, zip) with { Sha256 = new string('0', 64) };
            using ReleaseChecker checker = Checker(layout, key.PublicKey,
                UpdateKit.GitHub(UpdateKit.ReleaseList(UpdateKit.Next), ReleaseEnvelope.Create(manifest, key), zip));

            Assert.Null(await checker.CheckAsync(CancellationToken.None));
            Assert.Contains(UpdateKit.Next, layout.Refused());
        }

        [Fact]
        public async Task AForeignSignatureDoesNotBlockTheVersion()
        {
            using var install = new TempFolder();
            var layout = new UpdateLayout(install.Path);
            using ServerIdentity key = ServerIdentity.Create();
            using ServerIdentity stranger = ServerIdentity.Create();
            byte[] zip = UpdateKit.ReleaseZip();
            using ReleaseChecker checker = Checker(layout, key.PublicKey,
                UpdateKit.GitHub(UpdateKit.ReleaseList(UpdateKit.Next), ReleaseEnvelope.Create(UpdateKit.ManifestFor(UpdateKit.Next, zip), stranger), zip));

            Assert.Null(await checker.CheckAsync(CancellationToken.None));
            Assert.DoesNotContain(UpdateKit.Next, layout.Refused());
        }

        [Fact]
        public void TheSupervisorRetriesThenRollsBackAVersionThatKeepsFalling()
        {
            bool pending = true;
            int rollBacks = 0;
            var codes = new Queue<int>(new[] { 1, 1, 0 });

            int code = ServerRestart.Supervise(() => ShellExit(codes.Dequeue()), CancellationToken.None, _info.Add,
                () => pending, () =>
                {
                    rollBacks++;
                    pending = false;
                    return true;
                });

            Assert.Equal(0, code);
            Assert.Equal(1, rollBacks);
            Assert.Contains(_info, line => line.Contains("saiu com o código 1 antes de confirmar"));
            Assert.Contains(_info, line => line.Contains("voltando para a versão anterior"));
        }

        [Fact]
        public void TheSupervisorGivesUpWhenTheRollbackFails()
        {
            var codes = new Queue<int>(new[] { 1, 1, 0 });
            int code = ServerRestart.Supervise(() => ShellExit(codes.Dequeue()), CancellationToken.None, _info.Add, () => true, () => false);
            Assert.Equal(1, code);
            Assert.Single(codes);
        }

        [Fact]
        public void TheSupervisorReturnsAFailureWithoutAPendingSwap()
        {
            var codes = new Queue<int>(new[] { 2, 0 });
            int code = ServerRestart.Supervise(() => ShellExit(codes.Dequeue()), CancellationToken.None, _info.Add, () => false, () => true);
            Assert.Equal(2, code);
        }

        [Theory]
        [InlineData("Automatic", null, null, false, "Relaunch")]
        [InlineData("Automatic", null, "abc", false, "Exit")]
        [InlineData("Automatic", null, null, true, null)]
        [InlineData("Exit", null, null, true, "Exit")]
        [InlineData("Relaunch", null, "abc", false, "Relaunch")]
        [InlineData("Relaunch", "1", null, false, "Exit")]
        [InlineData("Automatic", "1", null, true, "Exit")]
        public void RestartModeFollowsTheConfigAndTheEnvironment(string configured, string? supervised, string? systemd, bool docker,
            string? expected)
        {
            var variables = new Dictionary<string, string?> { [ServerRestart.SupervisedVariable] = supervised, ["INVOCATION_ID"] = systemd };
            RestartMode? mode = ServerRestart.Effective(Enum.Parse<RestartMode>(configured), name => variables.GetValueOrDefault(name),
                path => docker && path == "/.dockerenv", SystemdProc);
            Assert.Equal(expected, mode?.ToString());
        }

        [Fact]
        public void TheChildRepeatsTheSameCommandAndIsMarkedAsSupervised()
        {
            string[] args = { "servir", "--config", "meu servidor.toml" };

            ProcessStartInfo apphost = ServerRestart.ChildStartInfo(@"C:\srv\mp-servidor.exe", @"C:\srv\mp-servidor.dll", args);
            Assert.Equal(args, apphost.ArgumentList);
            Assert.Equal("1", apphost.Environment[ServerRestart.SupervisedVariable]);
            Assert.False(apphost.UseShellExecute);

            ProcessStartInfo dotnet = ServerRestart.ChildStartInfo("/usr/bin/dotnet", "/srv/mp-servidor.dll", args);
            Assert.Equal(new[] { "/srv/mp-servidor.dll" }.Concat(args), dotnet.ArgumentList);
        }

        static ProcessStartInfo ShellExit(int code) => OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", $"/c exit {code}") { UseShellExecute = false }
            : new ProcessStartInfo("/bin/sh", $"-c \"exit {code}\"") { UseShellExecute = false };

        [Fact]
        public void TheSupervisorRelaunchesWhileTheChildAsksForIt()
        {
            var codes = new Queue<int>(new[] { ServerRestart.ExitCode, ServerRestart.ExitCode, 3 });
            int launches = 0;

            int code = ServerRestart.Supervise(() =>
            {
                launches++;
                return ShellExit(codes.Dequeue());
            }, CancellationToken.None, _info.Add, () => false, () => false);

            Assert.Equal(3, code);
            Assert.Equal(3, launches);
            Assert.Equal(3, _info.Count(line => line.Contains("reiniciando")));
        }

        [Fact]
        public void TheSupervisorStopsAChildThatIgnoresCtrlC()
        {
            ProcessStartInfo sleeper = OperatingSystem.IsWindows()
                ? new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1") { UseShellExecute = false, RedirectStandardOutput = true }
                : new ProcessStartInfo("/bin/sleep", "30") { UseShellExecute = false };
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
            var watch = Stopwatch.StartNew();

            int code = ServerRestart.Supervise(() => sleeper, stop.Token, _info.Add, () => true, () => true, childShutdownGraceMs: 100);

            Assert.NotEqual(ServerRestart.ExitCode, code);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20));
        }
    }

    [Collection("console")]
    public class UpdateServeTests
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

        static int FreePort()
        {
            using var probe = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
        }

        static string Config(TempFolder folder, string update = "") => folder.Write("servidor.toml", Encoding.UTF8.GetBytes(
            $"[servidor]\nporta = {FreePort()}\n[mapa]\nnome = \"GraficosLab\"\n{update}"));

        static UpdateEnvironment Environment(TempFolder install, byte[] trustedKey, HttpMessageHandler? github = null, bool docker = false) =>
            new(install.Path, UpdateKit.Current, trustedKey)
            {
                ReleasesUrl = UpdateKit.ReleasesUrl,
                Handler = github,
                GetVariable = _ => null,
                FileExists = path => docker && path == "/.dockerenv",
                FirstCheck = TimeSpan.Zero,
                MinuteMs = 1,
            };

        [Fact]
        public void ServeAppliesAStagedVersionBeforeOpeningThePort()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install);
            UpdateKit.Stage(new UpdateLayout(install.Path), UpdateKit.Next);
            string config = Config(install);
            using ServerIdentity key = ServerIdentity.Create();
            UpdateEnvironment updates = Environment(install, key.PublicKey);

            (int code, string output) = Capture(() => ServerProgram.Serve(new Dictionary<string, string> { ["config"] = config },
                CancellationToken.None, 60_000, updates));

            Assert.Equal(ServerRestart.ExitCode, code);
            Assert.Equal(RestartMode.Relaunch, updates.RestartRequested);
            Assert.Equal("nova", UpdateKit.Read(install, "mp-servidor.dll"));
            Assert.DoesNotContain("Servidor \"", output);
        }

        [Fact]
        public void ServeDownloadsConfirmsAndSwapsWhenTheServerIsEmpty()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install);
            string config = Config(install, "[atualizacao]\nminutos_vazio = 1\nreinicio = \"sair\"");
            using ServerIdentity key = ServerIdentity.Create();
            byte[] zip = UpdateKit.ReleaseZip();
            var github = UpdateKit.GitHub(UpdateKit.ReleaseList(UpdateKit.Next), ReleaseEnvelope.Create(UpdateKit.ManifestFor(UpdateKit.Next, zip), key), zip);
            UpdateEnvironment updates = Environment(install, key.PublicKey, github);
            using var safety = new CancellationTokenSource(TimeSpan.FromSeconds(20));

            (int code, string output) = Capture(() => ServerProgram.Serve(new Dictionary<string, string> { ["config"] = config },
                safety.Token, 60_000, updates));

            Assert.Equal(ServerRestart.ExitCode, code);
            Assert.Equal(RestartMode.Exit, updates.RestartRequested);
            Assert.Contains("Servidor \"", output);
            Assert.Contains("trocando para a versão 1.1.0", output);
            Assert.Equal("nova", UpdateKit.Read(install, "mp-servidor.dll"));
            Assert.Equal("velha", UpdateKit.Read(install, "anterior/mp-servidor.dll"));
        }

        [Fact]
        public void ServeConfirmsAPendingSwapOnceThePortIsOpen()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install);
            var layout = new UpdateLayout(install.Path);
            UpdateKit.Stage(layout, UpdateKit.Next);
            new UpdateInstaller(layout, UpdateKit.Current, _ => { }, _ => { }, () => DateTime.UtcNow).Apply(UpdateKit.Next);
            string config = Config(install);
            using ServerIdentity key = ServerIdentity.Create();
            var updates = new UpdateEnvironment(install.Path, UpdateKit.Next, key.PublicKey)
            {
                ReleasesUrl = UpdateKit.ReleasesUrl,
                Handler = new FakeGitHub(new()),
                GetVariable = _ => null,
                FileExists = _ => false,
            };
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(400));

            (int code, string output) = Capture(() => ServerProgram.Serve(new Dictionary<string, string> { ["config"] = config },
                stop.Token, 60_000, updates));

            Assert.Equal(0, code);
            Assert.False(File.Exists(layout.PendingFile));
            Assert.Contains("versão 1.1.0 confirmada", output);
        }

        [Fact]
        public void APendingVersionThatRejectsTheConfigStillRollsBack()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install);
            var layout = new UpdateLayout(install.Path);
            UpdateKit.Stage(layout, UpdateKit.Next);
            new UpdateInstaller(layout, UpdateKit.Current, _ => { }, _ => { }, () => DateTime.UtcNow).Apply(UpdateKit.Next);
            string config = install.Write("servidor.toml", Encoding.UTF8.GetBytes("[servidor]\nporta = 1"));
            using ServerIdentity key = ServerIdentity.Create();
            var updates = new UpdateEnvironment(install.Path, UpdateKit.Next, key.PublicKey) { GetVariable = _ => null, FileExists = _ => false };
            var options = new Dictionary<string, string> { ["config"] = config };

            int[] codes = Enumerable.Range(0, UpdateInstaller.MaxUnconfirmedStarts + 1)
                .Select(_ => Capture(() => ServerProgram.Serve(options, CancellationToken.None, 60_000, updates)).Code)
                .ToArray();

            Assert.Equal(new[] { 1, 1, ServerRestart.ExitCode }, codes);
            Assert.Equal(RestartMode.Relaunch, updates.RestartRequested);
            Assert.Equal("velha", UpdateKit.Read(install, "mp-servidor.dll"));
        }

        [Fact]
        public void ADiskFailureInTheUpdaterDoesNotStopTheServer()
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install);
            Directory.CreateDirectory(install.Sub("lib/novo.dll"));
            var layout = new UpdateLayout(install.Path);
            UpdateKit.Stage(layout, UpdateKit.Next);
            Directory.CreateDirectory(layout.RefusedFile);
            string config = Config(install);
            using ServerIdentity key = ServerIdentity.Create();
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

            (int code, string output) = Capture(() => ServerProgram.Serve(new Dictionary<string, string> { ["config"] = config },
                stop.Token, 60_000, Environment(install, key.PublicKey)));

            Assert.Equal(0, code);
            Assert.Contains("seguindo sem mexer nos arquivos", output);
            Assert.Contains("Servidor \"", output);
        }

        [Theory]
        [InlineData("[atualizacao]\nhabilitado = false", false, "desligada em servidor.toml")]
        [InlineData("", true, "desligada: em Docker")]
        public void ServeRunsWithoutTheUpdaterWhenItIsOff(string section, bool docker, string expected)
        {
            using var install = new TempFolder();
            UpdateKit.WriteInstalled(install);
            UpdateKit.Stage(new UpdateLayout(install.Path), UpdateKit.Next);
            string config = Config(install, section);
            using ServerIdentity key = ServerIdentity.Create();
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

            (int code, string output) = Capture(() => ServerProgram.Serve(new Dictionary<string, string> { ["config"] = config },
                stop.Token, 60_000, Environment(install, key.PublicKey, docker: docker)));

            Assert.Equal(0, code);
            Assert.Contains(expected, output);
            Assert.Equal("velha", UpdateKit.Read(install, "mp-servidor.dll"));
        }
    }
}
