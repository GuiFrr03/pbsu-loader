using System;
using System.Globalization;
using System.Linq;
using System.Net;

namespace PBSLoaderCommonMultiplayer.Protocol.Servers
{
    /// <summary>Endereço de servidor como o jogador digita: <c>host</c>, <c>host:porta</c>, <c>IPv4:porta</c> ou <c>[IPv6]:porta</c>.</summary>
    public sealed record ServerAddress(string Host, int Port)
    {
        /// <summary>Porta do servidor quando o texto não traz uma; a mesma do <c>servidor.toml</c> de exemplo.</summary>
        public const int DefaultPort = 7777;

        /// <summary>Maior texto aceito, para não guardar nem resolver lixo vindo da área de transferência.</summary>
        public const int MaxTextLength = 255;

        /// <summary>
        /// Lê <paramref name="text"/>. Em caso de falha, <paramref name="error"/> traz o motivo para mostrar junto ao campo.
        /// Portas abaixo de 1024 são recusadas, como na config do servidor.
        /// </summary>
        public static bool TryParse(string? text, out ServerAddress? address, out string? error)
        {
            address = null;
            error = null;
            string value = (text ?? "").Trim();
            if (value.Length == 0) return Fail("Digite um endereço.", out error);
            if (value.Length > MaxTextLength) return Fail("Endereço longo demais.", out error);

            string host;
            string? portText = null;
            if (value.StartsWith("[", StringComparison.Ordinal))
            {
                int close = value.IndexOf(']');
                if (close < 0) return Fail("Falta o ']' do endereço IPv6.", out error);
                host = value.Substring(1, close - 1);
                string rest = value.Substring(close + 1);
                if (rest.Length > 0)
                {
                    if (rest[0] != ':') return Fail("Depois do ']' só pode vir ':porta'.", out error);
                    portText = rest.Substring(1);
                }
                if (!IPAddress.TryParse(host, out IPAddress? ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6)
                    return Fail("Endereço IPv6 inválido.", out error);
            }
            else
            {
                int colon = value.IndexOf(':');
                if (colon >= 0 && value.IndexOf(':', colon + 1) >= 0) return Fail("Endereço IPv6 vai entre colchetes: [::1]:7777.", out error);
                host = colon >= 0 ? value.Substring(0, colon) : value;
                if (colon >= 0) portText = value.Substring(colon + 1);
                if (!IsHostName(host) || (LooksLikeIPv4(host) && !IsFullIPv4(host))) return Fail("Nome ou IP inválido.", out error);
            }

            int port = DefaultPort;
            if (portText != null && (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port < 1024 || port > 65535))
                return Fail("A porta vai de 1024 a 65535.", out error);
            address = new ServerAddress(host.ToLowerInvariant(), port);
            return true;
        }

        /// <summary>O texto que volta a ser lido igual por <see cref="TryParse"/>; é o que fica nos favoritos.</summary>
        public override string ToString() =>
            (Host.Contains(':') ? "[" + Host + "]" : Host) + ":" + Port.ToString(CultureInfo.InvariantCulture);

        static bool IsHostName(string host)
        {
            if (host.Length == 0 || host.Length > 253) return false;
            foreach (string label in host.Split('.'))
            {
                if (label.Length == 0 || label.Length > 63 || label[0] == '-' || label[label.Length - 1] == '-') return false;
                foreach (char c in label)
                    if (!(c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-')) return false;
            }
            return true;
        }

        static bool LooksLikeIPv4(string host) => host.All(c => c is '.' or (>= '0' and <= '9')) || IPAddress.TryParse(host, out _);

        // O IPAddress.TryParse aceita formas curtas e hexadecimais ("192.168.1", "7777", "0x7f.1") que viram outro endereço; só quatro octetos decimais valem.
        static bool IsFullIPv4(string host) => IPAddress.TryParse(host, out IPAddress? ip) && ip.ToString() == host;

        static bool Fail(string message, out string? error)
        {
            error = message;
            return false;
        }
    }
}
