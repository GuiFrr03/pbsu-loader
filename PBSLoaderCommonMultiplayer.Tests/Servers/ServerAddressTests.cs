using PBSLoaderCommonMultiplayer.Protocol.Servers;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Servers
{
    public class ServerAddressTests
    {
        [Theory]
        [InlineData("exemplo.com", "exemplo.com", 7777)]
        [InlineData("  Exemplo.COM:9000 ", "exemplo.com", 9000)]
        [InlineData("192.168.0.10:7778", "192.168.0.10", 7778)]
        [InlineData("[::1]:8000", "::1", 8000)]
        [InlineData("[fe80::1]", "fe80::1", 7777)]
        [InlineData("meu-servidor", "meu-servidor", 7777)]
        public void ValidAddressesAreRead(string text, string host, int port)
        {
            Assert.True(ServerAddress.TryParse(text, out ServerAddress? address, out string? error));
            Assert.Null(error);
            Assert.Equal(new ServerAddress(host, port), address);
        }

        [Theory]
        [InlineData(null, "Digite um endereço.")]
        [InlineData("   ", "Digite um endereço.")]
        [InlineData("[::1", "Falta o ']' do endereço IPv6.")]
        [InlineData("[::1]x", "Depois do ']' só pode vir ':porta'.")]
        [InlineData("[1.2.3.4]:8000", "Endereço IPv6 inválido.")]
        [InlineData("[zz]", "Endereço IPv6 inválido.")]
        [InlineData("::1", "Endereço IPv6 vai entre colchetes: [::1]:7777.")]
        [InlineData("servidor_ruim", "Nome ou IP inválido.")]
        [InlineData("-a.com", "Nome ou IP inválido.")]
        [InlineData("a-.com", "Nome ou IP inválido.")]
        [InlineData("a..com", "Nome ou IP inválido.")]
        [InlineData(":7777", "Nome ou IP inválido.")]
        [InlineData("192.168.1:7777", "Nome ou IP inválido.")]
        [InlineData("7777", "Nome ou IP inválido.")]
        [InlineData("10.0.0.256", "Nome ou IP inválido.")]
        [InlineData("010.0.0.1", "Nome ou IP inválido.")]
        [InlineData("0x7f.1:7777", "Nome ou IP inválido.")]
        [InlineData("0x7f000001", "Nome ou IP inválido.")]
        [InlineData("a.com:80", "A porta vai de 1024 a 65535.")]
        [InlineData("a.com:70000", "A porta vai de 1024 a 65535.")]
        [InlineData("a.com:-1", "A porta vai de 1024 a 65535.")]
        [InlineData("a.com:", "A porta vai de 1024 a 65535.")]
        public void InvalidAddressesSayWhy(string? text, string expected)
        {
            Assert.False(ServerAddress.TryParse(text, out ServerAddress? address, out string? error));
            Assert.Null(address);
            Assert.Equal(expected, error);
        }

        [Fact]
        public void OverlongTextAndLabelsAreRefused()
        {
            Assert.False(ServerAddress.TryParse(new string('a', ServerAddress.MaxTextLength + 1), out _, out string? error));
            Assert.Equal("Endereço longo demais.", error);
            Assert.False(ServerAddress.TryParse(new string('a', 64) + ".com", out _, out _));
            Assert.False(ServerAddress.TryParse(string.Join(".", System.Linq.Enumerable.Repeat(new string('a', 60), 5)), out _, out _));
        }

        [Theory]
        [InlineData("exemplo.com", "exemplo.com:7777")]
        [InlineData("[::1]:8000", "[::1]:8000")]
        public void TextRoundTrips(string text, string expected)
        {
            ServerAddress.TryParse(text, out ServerAddress? address, out _);
            Assert.Equal(expected, address!.ToString());
            Assert.True(ServerAddress.TryParse(address.ToString(), out ServerAddress? again, out _));
            Assert.Equal(address, again);
        }
    }
}
