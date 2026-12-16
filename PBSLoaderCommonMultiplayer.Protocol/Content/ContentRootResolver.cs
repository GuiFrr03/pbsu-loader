using System;
using System.IO;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>Raiz escolhida para o conteúdo baixado; <see cref="Problem"/> diz por que caiu na raiz reserva, se caiu.</summary>
    public sealed record ContentRootChoice(string Root, bool IsFallback, string? Problem);

    /// <summary>
    /// Onde fica o conteúdo baixado. A raiz não depende de onde o jogador instalou o jogo: o comprimento do caminho
    /// conta para o MAX_PATH do jogo, e uma instalação funda deixava mapas pela metade.
    /// </summary>
    public static class ContentRootResolver
    {
        public const string FolderName = "PBSMP";

        const string ProbeFileName = ".pbsmp-teste";

        /// <summary>
        /// Pasta <see cref="FolderName"/> no lugar pedido: vazio usa a raiz do disco do jogo, só a letra (<c>D</c>,
        /// <c>D:</c>, <c>D:\</c>) usa a raiz daquele disco e uma pasta absoluta recebe a <see cref="FolderName"/> dentro
        /// dela, para o conteúdo nunca se misturar com os arquivos do jogador. Caminho relativo devolve null.
        /// </summary>
        public static string? Preferred(string? configured, string gameDirectory)
        {
            string text = (configured ?? "").Trim().Trim('"').Trim();
            if (text.Length == 0) return Path.Combine(Path.GetPathRoot(Path.GetFullPath(gameDirectory))!, FolderName);
            if (IsDriveOnly(text)) return char.ToUpperInvariant(text[0]) + ":" + Path.DirectorySeparatorChar + FolderName;
            if (!Path.IsPathFullyQualified(text)) return null;
            string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(text));
            return string.Equals(Path.GetFileName(full), FolderName, StringComparison.OrdinalIgnoreCase) ? full : Path.Combine(full, FolderName);
        }

        static bool IsDriveOnly(string text) =>
            char.IsLetter(text[0]) && (text.Length == 1 || (text[1] == ':' && (text.Length == 2 || (text.Length == 3 && text[2] is '\\' or '/'))));

        /// <summary>A raiz pedida, se dá para usá-la; senão a <paramref name="fallback"/>, com o motivo.</summary>
        public static ContentRootChoice Choose(string? configured, string gameDirectory, string fallback, Func<string, bool> usable)
        {
            string? preferred = Preferred(configured, gameDirectory);
            if (preferred == null) return new ContentRootChoice(fallback, true, $"pasta configurada inválida (precisa ser absoluta): {configured}");
            if (!usable(preferred)) return new ContentRootChoice(fallback, true, $"não deu para criar ou gravar em {preferred}");
            return new ContentRootChoice(preferred, false, null);
        }

        /// <summary>Cria a pasta e confere que dá para gravar nela. Link ou junção é recusado, como no resto do conteúdo.</summary>
        public static bool CanUse(string root)
        {
            try
            {
                Directory.CreateDirectory(root);
                if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0) return false;
                string probe = Path.Combine(root, ProbeFileName);
                File.WriteAllText(probe, "");
                File.Delete(probe);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return false;
            }
        }

        /// <summary>
        /// Se a raiz antiga do mod (<paramref name="legacyRoot"/>, sempre a pasta fixa em UserData) pode ser apagada: só
        /// quando a escolhida é outra, sem uma estar dentro da outra, e a antiga existe e não é link.
        /// </summary>
        public static bool ShouldDeleteLegacy(string legacyRoot, ContentRootChoice choice)
        {
            if (choice.IsFallback) return false;
            string legacy = Path.TrimEndingDirectorySeparator(Path.GetFullPath(legacyRoot));
            string chosen = Path.TrimEndingDirectorySeparator(Path.GetFullPath(choice.Root));
            if (string.Equals(legacy, chosen, StringComparison.OrdinalIgnoreCase)) return false;
            if (IsInside(chosen, legacy) || IsInside(legacy, chosen)) return false;
            if (!Directory.Exists(legacy)) return false;
            return (File.GetAttributes(legacy) & FileAttributes.ReparsePoint) == 0;
        }

        static bool IsInside(string path, string folder) =>
            path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
