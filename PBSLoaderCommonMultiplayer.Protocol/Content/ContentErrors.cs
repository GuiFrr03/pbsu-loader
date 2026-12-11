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

    /// <summary>Bloco ou arquivo que não confere com o manifesto. Baixar ou copiar de novo pode resolver.</summary>
    public sealed class ContentIntegrityException : Exception
    {
        public ContentIntegrityException(string reason) : base(reason)
        {
        }
    }
}
