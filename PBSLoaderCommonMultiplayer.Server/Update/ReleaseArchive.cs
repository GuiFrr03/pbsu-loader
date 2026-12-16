using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace PBSLoaderCommonMultiplayer.Server.Update
{
    /// <summary>
    /// Extrai o zip de uma release já conferida para a pasta de preparo. Mesmo assinado, o zip é tratado como entrada
    /// externa: caminho que sai da pasta, nome reservado ou tamanho acima do teto recusam o pacote inteiro.
    /// </summary>
    internal static class ReleaseArchive
    {
        public const int MaxEntries = 2000;
        public const long MaxExtractedBytes = 512L << 20;
        public const string EntryAssembly = "mp-servidor.dll";

        // O atualizador guarda o próprio estado nessas pastas, e a config do operador nunca vem no pacote.
        static readonly string[] ReservedTopLevel = { UpdateLayout.StateFolderName, UpdateLayout.PreviousFolderName };
        const string OperatorConfig = "servidor.toml";

        public static bool Extract(byte[] zip, string folder, out string reason, long maxExtractedBytes = MaxExtractedBytes)
        {
            try
            {
                return ExtractEntries(zip, folder, maxExtractedBytes, out reason);
            }
            catch (InvalidDataException e)
            {
                reason = "zip da release corrompido: " + e.Message;
                return false;
            }        }

        static bool ExtractEntries(byte[] zip, string folder, long maxExtractedBytes, out string reason)
        {
            using var archive = new ZipArchive(new MemoryStream(zip, writable: false), ZipArchiveMode.Read);
            if (archive.Entries.Count > MaxEntries)
            {
                reason = $"zip da release com mais de {MaxEntries} arquivos";
                return false;
            }
            string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
            Directory.CreateDirectory(root);
            long total = 0;
            bool hasEntryAssembly = false;
            // Sem distinção de maiúsculas: no Windows "A.dll" e "a.dll" são o mesmo arquivo.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string name = entry.FullName.Replace('\\', '/');
                if (name.EndsWith('/')) continue;
                if (!IsSafeRelativePath(name))
                {
                    reason = "caminho inválido no zip da release: " + name;
                    return false;
                }
                string top = name.Split('/')[0];
                if (ReservedTopLevel.Contains(top, StringComparer.OrdinalIgnoreCase) || name.Equals(OperatorConfig, StringComparison.OrdinalIgnoreCase))
                {
                    reason = "zip da release traz um nome reservado: " + name;
                    return false;
                }
                string target = Path.GetFullPath(Path.Combine(root, name));
                if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                {
                    reason = "caminho inválido no zip da release: " + name;
                    return false;
                }
                if (!seen.Add(name))
                {
                    reason = "arquivo repetido no zip da release: " + name;
                    return false;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                long budget = maxExtractedBytes - total;
                long written = CopyLimited(entry, target, budget);
                if (written < 0)
                {
                    reason = $"zip da release passa de {maxExtractedBytes} bytes extraídos";
                    return false;
                }
                total += written;
                hasEntryAssembly |= name.Equals(EntryAssembly, StringComparison.OrdinalIgnoreCase);
            }
            if (!hasEntryAssembly)
            {
                reason = $"zip da release sem {EntryAssembly} na raiz";
                return false;
            }
            reason = "";
            return true;
        }

        /// <summary>Bytes gravados, ou -1 se a entrada passar de <paramref name="budget"/> (o tamanho declarado no zip não vale).</summary>
        static long CopyLimited(ZipArchiveEntry entry, string target, long budget)
        {
            using Stream source = entry.Open();
            using var destination = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            byte[] buffer = new byte[81920];
            long written = 0;
            int read;
            while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
            {
                written += read;
                if (written > budget) return -1;
                destination.Write(buffer, 0, read);
            }
            return written;
        }

        /// <summary>Caminho relativo com '/' que não sai da pasta: sem raiz, unidade, "..", "." nem caractere de controle.</summary>
        internal static bool IsSafeRelativePath(string name)
        {
            if (name.Length == 0 || name.StartsWith('/') || name.Contains(':') || name.Any(char.IsControl)) return false;
            return name.Split('/').All(segment => segment.Length > 0 && segment != "." && segment != "..");
        }
    }
}
