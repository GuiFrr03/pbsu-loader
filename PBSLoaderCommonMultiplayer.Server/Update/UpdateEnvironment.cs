using System;
using System.IO;
using System.Net.Http;
using PBSLoaderCommonMultiplayer.Server.Config;

namespace PBSLoaderCommonMultiplayer.Server.Update
{
    /// <summary>O que o atualizador precisa saber de fora do servidor.toml; os testes trocam cada parte.</summary>
    internal sealed class UpdateEnvironment
    {
        static readonly TimeSpan FirstCheckBase = TimeSpan.FromMinutes(2);
        const int FirstCheckJitterSeconds = 600;

        public UpdateEnvironment(string installFolder, Version current, byte[] trustedKey)
        {
            InstallFolder = installFolder;
            Current = current;
            TrustedKey = trustedKey;
        }

        public string InstallFolder { get; }

        public Version Current { get; }

        public byte[] TrustedKey { get; }

        public Uri ReleasesUrl { get; init; } = ReleaseChecker.DefaultReleasesUrl;

        public HttpMessageHandler? Handler { get; init; }

        public Func<string, string?> GetVariable { get; init; } = Environment.GetEnvironmentVariable;

        public Func<string, bool> FileExists { get; init; } = File.Exists;

        /// <summary>Texto do arquivo, ou null se ele não existe ou não pode ser lido (o /proc só existe no Linux).</summary>
        public Func<string, string?> ReadFile { get; init; } = ReadIfPresent;

        public Func<DateTime> UtcNow { get; init; } = () => DateTime.UtcNow;

        // Sem o atraso aleatório, todos os servidores reiniciados juntos consultariam o GitHub no mesmo minuto.
        public TimeSpan FirstCheck { get; init; } = FirstCheckBase + TimeSpan.FromSeconds(Random.Shared.Next(FirstCheckJitterSeconds));

        public long MinuteMs { get; init; } = 60_000;

        /// <summary>Preenchido pelo Serve quando ele sai para trocar de versão.</summary>
        public RestartMode? RestartRequested { get; set; }

        static string? ReadIfPresent(string path)
        {
            try
            {
                return File.ReadAllText(path);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        public static UpdateEnvironment Detect() =>
            new(AppContext.BaseDirectory, ReleaseManifest.Normalize(typeof(Program).Assembly.GetName().Version ?? new Version(0, 0, 0)),
                ReleaseTrust.PublicKey);
    }
}
