using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using PBSLoaderCommonMultiplayer.Protocol.Validation;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>
    /// Toda regra que separa um caminho vindo da rede de um caminho no disco. Nenhum caminho do manifesto chega ao
    /// sistema de arquivos sem passar por aqui.
    /// </summary>
    public static class ContentPaths
    {
        public const int MaxDepth = 16;

        // Folga abaixo do MAX_PATH de 260 para a raiz [MP] e o sufixo do temporário.
        public const int MaxPathChars = 240;

        // Limite portátil para caminhos relativos dentro de um mod: garante suporte a pastas + texturas de até 64+ chars
        // na maioria das instalações Windows sem estourar MAX_PATH (259) no cliente.
        public const int MaxSafeRelativePathChars = 140;

        /// <summary>Marcador da raiz criada pelo multiplayer; reservado, nunca vem num manifesto.</summary>
        public const string OwnerMarkerFileName = "pbsmp-instalado.json";

        public const string TemporarySuffix = ".mp-tmp";

        // O jogo abre os arquivos do mod pela API Win32 sem prefixo de caminho longo.
        const int MaxAbsolutePathChars = 259;

        // Só o que um mod clássico usa (levantamento de L:\mods no ADR-MP2), mais a malha e a textura do pacote de
        // visualização. Nada que execute: .dll, .exe, .lua, .zip e .rar ficam de fora, e o carregador de scripts nunca é
        // acionado pela rede.
        static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".ini", ".txt", ".json", ".3ds", ".obj", ".mtl", ".glb",
            ".png", ".jpg", ".jpeg", ".bmp", ".tga", ".pbscompressed", ".ogg", ".wav",
            ".pbsmesh", ".pbstex",
        };

        static StringComparison PathComparison =>
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        /// <summary>
        /// Caminho relativo com <c>/</c>, quando cada segmento é um nome seguro, a extensão é permitida e o nome não é o
        /// marcador. Caso contrário, null.
        /// </summary>
        public static string? NormalizeFilePath(string? relativePath)
        {
            string[]? segments = SafeSegments(relativePath);
            if (segments == null) return null;
            string last = segments[segments.Length - 1];
            if (string.Equals(last, OwnerMarkerFileName, StringComparison.OrdinalIgnoreCase)) return null;
            if (last.EndsWith(TemporarySuffix, StringComparison.OrdinalIgnoreCase)) return null;
            if (!AllowedExtensions.Contains(Path.GetExtension(last))) return null;
            return string.Join("/", segments);
        }

        /// <summary>Caminho relativo de pasta com <c>/</c>, quando cada segmento é um nome seguro; caso contrário, null.</summary>
        public static string? NormalizeFolderPath(string? relativePath)
        {
            string[]? segments = SafeSegments(relativePath);
            return segments == null ? null : string.Join("/", segments);
        }

        static string[]? SafeSegments(string? relativePath)
        {
            if (string.IsNullOrEmpty(relativePath) || relativePath.Length > MaxPathChars) return null;
            string[] segments = relativePath.Split('/', '\\');
            if (segments.Length > MaxDepth) return null;
            foreach (string segment in segments)
                if (!TextRules.IsSafeFileName(segment)) return null;
            return segments;
        }

        /// <summary>
        /// Caminho absoluto de <paramref name="normalizedPath"/> dentro de <paramref name="root"/>. Lança
        /// <see cref="ContentRejectedException"/> se ele sair da raiz, passar por junção/link ou ultrapassar o limite
        /// do Windows.
        /// </summary>
        public static string ResolveInside(string root, string normalizedPath)
        {
            if (!TryResolveInside(root, normalizedPath, out string? full))
                throw new ContentRejectedException("path too long for the game: " + normalizedPath);
            return full!;
        }

        /// <summary>
        /// Versão que devolve <c>false</c> apenas quando o caminho absoluto ultrapassa o limite do Windows
        /// (<see cref="MaxAbsolutePathChars"/>). Violações de segurança (travessia, link/junção, nome inválido)
        /// continuam lançando <see cref="ContentRejectedException"/>.
        /// </summary>
        public static bool TryResolveInside(string root, string normalizedPath, [NotNullWhen(true)] out string? fullPath)
        {
            if (NormalizeFilePath(normalizedPath) != normalizedPath) throw new ContentRejectedException("path is not normalized");
            string fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            string full = Path.GetFullPath(Path.Combine(fullRoot, normalizedPath.Replace('/', Path.DirectorySeparatorChar)));
            if (!full.StartsWith(fullRoot + Path.DirectorySeparatorChar, PathComparison))
                throw new ContentRejectedException("path leaves the root");
            // Uma junção já existente dentro da raiz levaria a gravação para fora dela sem mudar o texto do caminho.
            if (IsLink(fullRoot) || PassesThroughLink(fullRoot, full)) throw new ContentRejectedException("path goes through a link");
            if (full.Length + TemporarySuffix.Length > MaxAbsolutePathChars)
            {
                fullPath = null;
                return false;
            }
            fullPath = full;
            return true;
        }

        /// <summary>
        /// Se algum nível de <paramref name="full"/> abaixo de <paramref name="fullRoot"/> (exclusive) é link ou junção.
        /// Os dois caminhos já vêm absolutos e normalizados.
        /// </summary>
        public static bool PassesThroughLink(string fullRoot, string full)
        {
            for (string? dir = full; dir != null && dir.Length > fullRoot.Length; dir = Path.GetDirectoryName(dir))
            {
                if (IsLink(dir)) return true;
            }
            return false;
        }

        static bool IsLink(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return false;
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
    }
}
