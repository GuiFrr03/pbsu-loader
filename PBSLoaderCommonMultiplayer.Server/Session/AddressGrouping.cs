using System.Net;
using System.Net.Sockets;

namespace PBSLoaderCommonMultiplayer.Server.Session
{
    /// <summary>
    /// Chave usada nos limites por endereço. No IPv6 cada assinante recebe um /64 inteiro: contar endereço por
    /// endereço deixaria uma só pessoa ocupar o servidor trocando de origem.
    /// </summary>
    internal static class AddressGrouping
    {
        public static IPAddress KeyOf(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6) return address.MapToIPv4();
            if (address.AddressFamily != AddressFamily.InterNetworkV6) return address;
            byte[] bytes = address.GetAddressBytes();
            for (int i = 8; i < bytes.Length; i++) bytes[i] = 0;
            return new IPAddress(bytes);
        }
    }
}
