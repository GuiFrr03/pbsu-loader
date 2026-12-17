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

        /// <summary>Quadros do LED frontal, na ordem em que se alternam.</summary>
        public static readonly IReadOnlyList<string> FrontFiles = new[] { "1.png", "2.png", "3.png", "1.jpg", "2.jpg", "3.jpg" };

        // Uma imagem por classe, como o jogo: sem ela a peça fica com a textura do próprio ônibus, nunca com a de outra
        // classe (era assim que a lona aparecia no LED e o LED na lona).
        static readonly Dictionary<DisplaySlot, string> SingleFiles = new()
        {
            [DisplaySlot.BackDigital] = "capelinhaDigital.png",
            [DisplaySlot.RouteCloth] = "lonaLinha.png",
            [DisplaySlot.DestinationCloth] = "lonaDestino.png",
            [DisplaySlot.RoutePlate] = "capelinhaPVC.png",
            [DisplaySlot.SidePlate] = "placa1.png",
            [DisplaySlot.FrontPlate1] = "placa2.png",
            [DisplaySlot.FrontPlate2] = "placa3.png",
            [DisplaySlot.Scroll1] = "scrollPanel1.png",
            [DisplaySlot.Scroll2] = "scrollPanel2.png",
            [DisplaySlot.Scroll3] = "scrollPanel3.png",
        };

        // Nomes que a 0.10.2 já aceita na rede. Um pacote com nome fora desta lista é recusado inteiro por ela, então as
        // imagens novas ficam só na leitura local.
        static readonly string[] WireFiles =
        {
            "1.png", "2.png", "3.png", "lonaDestino.png", "lona.png", "1.jpg", "2.jpg", "3.jpg",
            "capelinhaDigital.png", "lonaLinha.png", "capelinhaPVC.png", "placa1.png", "placa2.png", "placa3.png",
        };

        /// <summary>Nomes que podem ir num pacote para a sala.</summary>
        public static readonly IReadOnlyCollection<string> AllowedFiles = new HashSet<string>(WireFiles, StringComparer.OrdinalIgnoreCase);

        /// <summary>Nomes lidos de uma pasta de letreiro no disco: os da rede e os que só a leitura local usa.</summary>
        public static readonly IReadOnlyCollection<string> LocalFiles =
            new HashSet<string>(WireFiles.Concat(SingleFiles.Values), StringComparer.OrdinalIgnoreCase);

        /// <summary>Imagem da classe de letreiro, ou null para o LED frontal (que usa <see cref="FrontFiles"/>) e para None.</summary>
        public static string? FileFor(DisplaySlot slot) => SingleFiles.TryGetValue(slot, out string? name) ? name : null;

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
