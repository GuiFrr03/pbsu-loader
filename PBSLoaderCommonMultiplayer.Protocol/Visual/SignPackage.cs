using System;
using System.Collections.Generic;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>
    /// Imagens do letreiro de um jogador (pasta <c>dest/&lt;linha&gt;/</c> do mapa ou a do letreiro personalizado) num único pacote, para a sala P2P mandar
    /// o letreiro a quem não o tem instalado. Só entram os nomes de arquivo que o fantoche usa.
    /// </summary>
    public static class SignPackage
    {
        public const byte FormatVersion = 1;
        public const int MaxImageBytes = 8 << 20;
        public const int MaxPackageBytes = 24 << 20;
        const int MaxFileNameBytes = 32;

        public static readonly IReadOnlyList<string> FrontFiles = new[] { "1.png", "2.png", "3.png", "lonaDestino.png", "lona.png", "1.jpg", "2.jpg", "3.jpg" };
        public static readonly IReadOnlyList<string> BackFiles = new[] { "capelinhaDigital.png", "lonaLinha.png", "capelinhaPVC.png", "1.png" };
        public static readonly IReadOnlyList<string> PlateFiles = new[] { "placa1.png", "placa2.png", "placa3.png", "1.png" };

        public static readonly IReadOnlyCollection<string> AllowedFiles =
            new HashSet<string>(FrontFiles.Concat(BackFiles).Concat(PlateFiles), StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Empacota as imagens em ordem de nome, para o mesmo letreiro dar o mesmo hash em qualquer máquina. Devolve null se
        /// nenhuma imagem servir ou se o pacote passar de <see cref="MaxPackageBytes"/>.
        /// </summary>
        public static byte[]? Pack(IReadOnlyDictionary<string, byte[]> files)
        {
            var accepted = files
                .Where(f => AllowedFiles.Contains(f.Key) && f.Value.Length > 0 && f.Value.Length <= MaxImageBytes)
                .OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (accepted.Count == 0) return null;

            var writer = new PacketWriter().WriteByte(FormatVersion).WriteByte((byte)accepted.Count);
            foreach (KeyValuePair<string, byte[]> file in accepted)
                writer.WriteString(file.Key, MaxFileNameBytes).WriteUInt32((uint)file.Value.Length).WriteBytes(file.Value);
            return writer.Length <= MaxPackageBytes ? writer.ToArray() : null;
        }

        /// <summary>
        /// Abre um pacote recebido de outro jogador. Qualquer desvio (versão, nome fora da lista, nome repetido, tamanho)
        /// recusa o pacote inteiro com null.
        /// </summary>
        public static Dictionary<string, byte[]>? Unpack(ReadOnlySpan<byte> package)
        {
            if (package.Length == 0 || package.Length > MaxPackageBytes) return null;
            try
            {
                var reader = new PacketReader(package);
                if (reader.ReadByte() != FormatVersion) return null;
                int count = reader.ReadByte();
                if (count == 0 || count > AllowedFiles.Count) return null;

                var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < count; i++)
                {
                    string name = reader.ReadString(MaxFileNameBytes);
                    uint length = reader.ReadUInt32();
                    if (!AllowedFiles.Contains(name) || files.ContainsKey(name) || length == 0 || length > MaxImageBytes) return null;
                    files[name] = reader.ReadBytes((int)length);
                }
                reader.EnsureEnd();
                return files;
            }
            catch (MalformedPacketException)
            {
                return null;
            }
        }
    }
}
