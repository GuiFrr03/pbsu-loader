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

        internal void Failed(string message) => Note = "Sem prévia: " + message;

        public void Dispose()
        {
            if (Texture != null) UnityEngine.Object.Destroy(Texture);
            Texture = null;
        }
    }
}
