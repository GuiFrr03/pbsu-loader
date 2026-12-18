using PBSLoaderCommonMultiplayer.Protocol.Servers;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Servers
{
    public class DiscordJoinSecretTests
    {
        [Theory]
        [InlineData("jogar.exemplo.com:7777")]
        [InlineData("10.0.0.5:9000")]
        [InlineData("[::1]:7777")]
        public void EncodedAddressReadsBackEqual(string text)
        {
            ServerAddress.TryParse(text, out ServerAddress? address, out _);

            string? secret = DiscordJoinSecret.Encode(address!);

            Assert.True(DiscordJoinSecret.TryParse(secret, out ServerAddress? back));
            Assert.Equal(address, back);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("10.0.0.5:7777")]
        [InlineData("mp2:10.0.0.5:7777")]
        [InlineData("mp1:")]
        [InlineData("mp1:não é endereço")]
        [InlineData("mp1:10.0.0.5:80")]
        [InlineData("mp1:1.2.3:7777")]
        public void ForeignOrMalformedSecretsAreRejected(string? secret)
        {
            Assert.False(DiscordJoinSecret.TryParse(secret, out ServerAddress? address));
            Assert.Null(address);
        }

        [Fact]
        public void AddressOverTheDiscordLimitHasNoSecret()
        {
            var address = new ServerAddress(new string('a', 60) + "." + new string('b', 60) + ".com", 7777);

            Assert.Null(DiscordJoinSecret.Encode(address));
        }

        [Theory]
        [InlineData(false, false, true)]
        [InlineData(false, true, false)]
        [InlineData(false, null, false)]
        [InlineData(true, false, false)]
        public void OnlyOpenDedicatedServersInvite(bool isPrivate, bool? password, bool expected)
        {
            Assert.Equal(expected, DiscordJoinSecret.CanInvite(isPrivate, password));
        }
    }
}
