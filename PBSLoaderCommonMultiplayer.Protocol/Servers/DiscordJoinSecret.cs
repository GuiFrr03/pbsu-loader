using System.Text;

namespace PBSLoaderCommonMultiplayer.Protocol.Servers
{
    /// <summary>
    /// Texto que o Discord guarda no botão "Participar" de uma sala: o endereço do servidor dedicado. Quem o recebe é outro
    /// jogador, então tudo passa por <see cref="ServerAddress.TryParse"/> antes de virar conexão.
    /// </summary>
    public static class DiscordJoinSecret
    {
        const string Prefix = "mp1:";

        // O Discord aceita até 128 bytes no segredo.
        const int MaxBytes = 128;

        /// <summary>Segredo do servidor, ou null se o endereço não couber no limite do Discord.</summary>
        public static string? Encode(ServerAddress address)
        {
            string secret = Prefix + address;
            return Encoding.UTF8.GetByteCount(secret) <= MaxBytes ? secret : null;
        }

        public static bool TryParse(string? secret, out ServerAddress? address)
        {
            address = null;
            if (secret == null || !secret.StartsWith(Prefix, System.StringComparison.Ordinal)) return false;
            return ServerAddress.TryParse(secret.Substring(Prefix.Length), out address, out _);
        }

        /// <summary>
        /// Só servidor dedicado aberto convida pelo Discord. Senha desconhecida conta como fechada, e sala privada nunca convida:
        /// o endereço dela é do host e quem decide quem entra é ele.
        /// </summary>
        public static bool CanInvite(bool isPrivateRoom, bool? passwordRequired) => !isPrivateRoom && passwordRequired == false;
    }
}
