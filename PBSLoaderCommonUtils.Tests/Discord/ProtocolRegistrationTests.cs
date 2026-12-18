using System;
using System.Runtime.Versioning;
using Microsoft.Win32;
using PBSLoaderCommonUtils.Discord;
using Xunit;

namespace PBSLoaderCommonUtils.Tests.Discord
{
    [SupportedOSPlatform("windows")]
    public class ProtocolRegistrationTests : IDisposable
    {
        const string ClientId = "123456";
        readonly string _root = @"Software\PBSLoaderTests\" + Guid.NewGuid().ToString("N");

        [Fact]
        public void RegistersTheLaunchCommandOnce()
        {
            Assert.True(ProtocolRegistration.Register(ClientId, @"L:\Jogo\Game.exe", _root));
            Assert.False(ProtocolRegistration.Register(ClientId, @"L:\Jogo\Game.exe", _root));

            using RegistryKey command = Registry.CurrentUser.OpenSubKey(_root + @"\discord-123456\shell\open\command");
            Assert.Equal("\"L:\\Jogo\\Game.exe\"", command.GetValue(""));
            using RegistryKey protocol = Registry.CurrentUser.OpenSubKey(_root + @"\discord-123456");
            Assert.Equal("", protocol.GetValue("URL Protocol"));
        }

        [Fact]
        public void MovedGameIsRegisteredAgain()
        {
            ProtocolRegistration.Register(ClientId, @"L:\Antigo\Game.exe", _root);

            Assert.True(ProtocolRegistration.Register(ClientId, @"L:\Novo\Game.exe", _root));
        }

        [Fact]
        public void UnregisterRemovesEverything()
        {
            ProtocolRegistration.Register(ClientId, @"L:\Jogo\Game.exe", _root);

            ProtocolRegistration.Unregister(ClientId, _root);

            Assert.Null(Registry.CurrentUser.OpenSubKey(_root + @"\discord-123456"));
        }

        [Fact]
        public void EmptyPathWritesNothing()
        {
            Assert.False(ProtocolRegistration.Register(ClientId, " ", _root));
            Assert.Null(Registry.CurrentUser.OpenSubKey(_root));
        }

        public void Dispose() => Registry.CurrentUser.DeleteSubKeyTree(@"Software\PBSLoaderTests", throwOnMissingSubKey: false);
    }
}
