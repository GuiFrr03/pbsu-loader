using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace PBSLoaderCommonMultiplayer.Server.Update
{
    /// <summary>Onde o atualizador guarda cada coisa, sempre dentro da pasta de instalação do mp-servidor.</summary>
    internal sealed class UpdateLayout
    {
        public const string StateFolderName = "atualizacao";
        public const string PreviousFolderName = "anterior";
        const string PartialSuffix = ".parcial";

        public UpdateLayout(string installFolder)
        {
            InstallFolder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installFolder));
            StateFolder = Path.Combine(InstallFolder, StateFolderName);
            PreviousFolder = Path.Combine(InstallFolder, PreviousFolderName);
        }

        public string InstallFolder { get; }

        public string StateFolder { get; }

        /// <summary>Cópia dos arquivos que a última troca substituiu, para a volta atrás.</summary>
        public string PreviousFolder { get; }

        public string DiscardFolder => Path.Combine(StateFolder, "descartados");

        public string PendingFile => Path.Combine(StateFolder, "pendente.json");

        public string HistoryFile => Path.Combine(StateFolder, "historico.jsonl");

        public string RefusedFile => Path.Combine(StateFolder, "recusadas.txt");

        public string StagedFolder(Version version) => Path.Combine(StateFolder, ReleaseManifest.Format(version));

        public string PartialFolder(Version version) => StagedFolder(version) + PartialSuffix;

        public static bool IsPartialFolder(string name) => name.EndsWith(PartialSuffix, StringComparison.Ordinal);

        public string Installed(string relative) => Path.Combine(InstallFolder, relative);

        public string Previous(string relative) => Path.Combine(PreviousFolder, relative);

        /// <summary>Versões que já foram desfeitas ou falharam ao trocar: não são baixadas de novo.</summary>
        public HashSet<Version> Refused()
        {
            var refused = new HashSet<Version>();
            if (!File.Exists(RefusedFile)) return refused;
            foreach (string line in File.ReadAllLines(RefusedFile))
            {
                if (ReleaseManifest.ParseVersion(line.Trim()) is Version version) refused.Add(version);
            }
            return refused;
        }

        public void Refuse(Version version)
        {
            Directory.CreateDirectory(StateFolder);
            File.AppendAllLines(RefusedFile, new[] { ReleaseManifest.Format(version) });
        }

        /// <summary>
        /// Uma linha JSON por operação (baixada, aplicada, confirmada, desfeita, falhou), só acrescentada: é o registro de
        /// quando e para qual versão o binário mudou.
        /// </summary>
        public void AppendHistory(DateTime utc, string operation, Version from, Version to, string detail = "")
        {
            Directory.CreateDirectory(StateFolder);
            string line = JsonSerializer.Serialize(new
            {
                time = utc.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                operation,
                from = ReleaseManifest.Format(from),
                to = ReleaseManifest.Format(to),
                detail,
            });
            File.AppendAllLines(HistoryFile, new[] { line });
        }
    }
}
