using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using PBSLoaderCommonMultiplayer.Protocol.Content;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>
    /// Leitura das imagens de uma pasta de letreiro, seja a <c>dest/&lt;linha&gt;/</c> do mapa, seja a pasta numerada do
    /// letreiro personalizado do jogo. Só entram os nomes de <see cref="SignPackage.LocalFiles"/>; o pacote da rede filtra
    /// de novo por <see cref="SignPackage.AllowedFiles"/>.
    /// </summary>
    public static class SignFolder
    {
        /// <summary>Prefixo do nome com que um letreiro personalizado circula na sala P2P.</summary>
        public const string CustomSignPrefix = "personalizado-";
        const int CustomSignHashChars = 12;

        static readonly IReadOnlyList<string> SortedFiles =
            SignPackage.LocalFiles.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();

        /// <summary>
        /// Imagens da pasta com nome conhecido, até <see cref="SignPackage.MaxImageBytes"/> e com dimensões aceitas pelo
        /// cabeçalho. Devolve null se nenhuma servir. Erros de disco e caminho longo demais sobem para quem chamou.
        /// </summary>
        public static Dictionary<string, byte[]>? ReadImages(string folder, CancellationToken token)
        {
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in SortedFiles)
            {
                token.ThrowIfCancellationRequested();
                string path = ContentPaths.ResolveInside(folder, name);
                if (!File.Exists(path) || new FileInfo(path).Length > SignPackage.MaxImageBytes) continue;
                byte[] bytes = File.ReadAllBytes(path);
                if (VehiclePreview.HasAcceptableSize(bytes)) files[name] = bytes;
            }
            return files.Count > 0 ? files : null;
        }

        /// <summary>
        /// Nome, tamanho e data de cada imagem conhecida da pasta. Serve para notar a troca de uma imagem sem reler todas a
        /// cada verificação.
        /// </summary>
        public static string Fingerprint(string folder)
        {
            var text = new StringBuilder();
            foreach (string name in SortedFiles)
            {
                var info = new FileInfo(Path.Combine(folder, name));
                if (!info.Exists) continue;
                text.Append(name).Append(':').Append(info.Length).Append(':').Append(info.LastWriteTimeUtc.Ticks).Append(';');
            }
            return text.ToString();
        }

        /// <summary>
        /// Nome do letreiro personalizado na rede, tirado do hash do pacote: dois jogadores com as mesmas imagens dividem o
        /// download, e o nome não colide com uma pasta <c>dest/</c> do mapa.
        /// </summary>
        public static string CustomSignName(ReadOnlySpan<byte> packageSha256)
        {
            if (packageSha256.Length * 2 < CustomSignHashChars)
                throw new ArgumentException("hash too short for a sign name", nameof(packageSha256));
            return CustomSignPrefix + Convert.ToHexString(packageSha256)[..CustomSignHashChars].ToLowerInvariant();
        }
    }
}
