using System;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>Só a thread principal mexe nela.</summary>
    internal sealed class PreviewImage : IDisposable
    {
        internal Texture2D? Texture { get; private set; }

        internal string Note { get; private set; } = "Carregando a prévia…";

        internal void Load(byte[]? bytes)
        {
            if (bytes == null)
            {
                Note = "Este ônibus não tem prévia.";
                return;
            }
            if (!PBSLoaderCommonMultiplayer.Protocol.Content.VehiclePreview.HasAcceptableSize(bytes))
            {
                Note = "A prévia do servidor não é uma imagem aceita.";
                return;
            }
            var texture = new Texture2D(2, 2) { hideFlags = HideFlags.DontUnloadUnusedAsset };
            if (!ImageConversion.LoadImage(texture, bytes))
            {
                UnityEngine.Object.Destroy(texture);
                Note = "A prévia do servidor não é uma imagem válida.";
                return;
            }
            Texture = texture;
            Note = "";
        }

        const long RetryAfterMs = 10_000;
        long? _failedAtMs;

        internal void Failed(string message, long nowMs)
        {
            Note = "Sem prévia: " + message;
            _failedAtMs = nowMs;
        }

        /// <summary>A prévia fere as regras de conteúdo; ela só muda com um manifesto novo, que tem outra chave, então não há nova tentativa.</summary>
        internal void Rejected()
        {
            Note = "A prévia do servidor não é uma imagem aceita.";
            _failedAtMs = null;
        }

        /// <summary>Uma falha de rede pode passar; a tela pede a prévia a cada quadro, então a nova tentativa espera.</summary>
        internal bool CanRetry(long nowMs) => _failedAtMs is long failed && nowMs - failed >= RetryAfterMs;

        public void Dispose()
        {
            if (Texture != null) UnityEngine.Object.Destroy(Texture);
            Texture = null;
        }
    }
}
