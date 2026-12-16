using System;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>Manifesto, caminho ou destino recusado. Repetir não adianta: o conteúdo do servidor está errado ou é hostil.</summary>
    public sealed class ContentRejectedException : Exception
    {
        public ContentRejectedException(string reason) : base(reason)
        {
        }
    }

    /// <summary>
    /// Mapa que entraria incompleto porque arquivos dele passariam do limite de caminho do Windows na raiz de instalação.
    /// Repetir não adianta enquanto a raiz for a mesma.
    /// </summary>
    public sealed class ContentPathTooLongException : Exception
    {
        public ContentPathTooLongException(int skippedFiles, string example)
            : base($"map would be incomplete: {skippedFiles} file(s) exceed the Windows path limit, e.g. {example}")
        {
            SkippedFiles = skippedFiles;
        }

        public int SkippedFiles { get; }
    }

    /// <summary>Bloco ou arquivo que não confere com o manifesto. Baixar ou copiar de novo pode resolver.</summary>
    public sealed class ContentIntegrityException : Exception
    {
        public ContentIntegrityException(string reason) : base(reason)
        {
        }
    }
}
