using System;
using System.Net;
using System.Net.Sockets;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>
    /// Para onde o download pode se conectar. O catálogo pode apontar outra hospedagem (<c>url_base</c>); com o servidor na
    /// internet, um catálogo hostil não pode usar o cliente para fazer pedidos à rede local dele (roteador, NAS). A regra é
    /// conferida no endereço da conexão, depois do DNS, então nome que resolve para endereço privado também é recusado.
    /// </summary>
    public static class ContentAddressPolicy
    {
        /// <summary>Se o cliente pode abrir conexão para <paramref name="target"/> num servidor em <paramref name="server"/>.</summary>
        public static bool IsAllowed(IPAddress target, IPAddress server) => IsLocal(server) || !IsLocal(target);

        /// <summary>
        /// Loopback, rede privada, link-local, CGNAT, faixas reservadas, ULA do IPv6, multicast ou endereço não especificado,
        /// inclusive quando o IPv4 vem dentro de um IPv6 (mapeado, compatível, NAT64 ou 6to4). Teredo conta como local,
        /// porque o IPv4 dele vem ofuscado.
        /// </summary>
        public static bool IsLocal(IPAddress address)
        {
            if (EmbeddedIPv4(address) is IPAddress inner) address = inner;
            if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any)) return true;
            return address.AddressFamily == AddressFamily.InterNetworkV6 ? IsLocalIPv6(address) : IsLocalIPv4(address.GetAddressBytes());
        }

        static bool IsLocalIPv4(byte[] b) =>
            b[0] == 10
            || b[0] == 0
            || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
            || (b[0] == 192 && b[1] == 168)
            || (b[0] == 192 && b[1] == 0 && b[2] == 0)
            || (b[0] == 198 && (b[1] & 0xFE) == 18)
            || (b[0] == 169 && b[1] == 254)
            || (b[0] == 100 && b[1] >= 64 && b[1] <= 127)
            || b[0] >= 224;

        // RFC 8215 (64:ff9b:1::/48, NAT64 de uso local) e RFC 4380 (Teredo, 2001::/32).
        static bool IsLocalIPv6(IPAddress address)
        {
            byte[] b = address.GetAddressBytes();
            bool localNat64 = b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b[4] == 0x00 && b[5] == 0x01;
            bool teredo = b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x00 && b[3] == 0x00;
            return address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || (b[0] & 0xFE) == 0xFC
                || localNat64 || teredo;
        }

        // IPv4-mapeado (::ffff:a.b.c.d), IPv4-compatível (::a.b.c.d), NAT64 bem conhecido (64:ff9b::/96, RFC 6052) e 6to4
        // (2002:aabb:ccdd::/48, RFC 3056).
        static IPAddress? EmbeddedIPv4(IPAddress address)
        {
            if (address.IsIPv4MappedToIPv6) return address.MapToIPv4();
            if (address.AddressFamily != AddressFamily.InterNetworkV6) return null;
            byte[] b = address.GetAddressBytes();
            if (b[0] == 0x20 && b[1] == 0x02) return new IPAddress(b.AsSpan(2, 4));
            bool zeroMiddle = IsZero(b.AsSpan(4, 8));
            bool nat64 = b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && zeroMiddle;
            bool compatible = IsZero(b.AsSpan(0, 4)) && zeroMiddle && !IsZero(b.AsSpan(12, 4))
                && !IPAddress.IsLoopback(address);
            return nat64 || compatible ? new IPAddress(b.AsSpan(12, 4)) : null;
        }

        static bool IsZero(ReadOnlySpan<byte> bytes)
        {
            foreach (byte value in bytes) if (value != 0) return false;
            return true;
        }
    }
}
