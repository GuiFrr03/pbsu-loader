using System;
using System.Linq;
using System.Net;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Servers
{
    public class ServerListTests
    {
        long _now = 1000;
        uint _token;
        readonly ServerList _list;

        public ServerListTests()
        {
            _list = new ServerList(() => _now, () => _token++);
        }

        static readonly ServerIdentity TestIdentity = ServerIdentity.Create();

        static byte[] Answer(uint token, ushort version = ProtocolLimits.Version, string name = "Servidor") =>
            new InfoResponse(token, version, name, "Mapa", 3, 32, false, null,
                TestIdentity.PublicKey, TestIdentity.SignInfo(token, version, null)).Encode();

        static uint TokenOf(byte[] packet) => InfoRequest.Decode(packet).Token;

        static readonly IPEndPoint Lan = new(IPAddress.Parse("192.168.0.5"), 7777);

        [Fact]
        public void IpFavoriteIsQueriedAndAnswered()
        {
            Assert.True(_list.AddFavorite("192.168.0.5", out ServerEntry? entry, out _));
            Assert.Equal(ServerState.Querying, entry!.State);
            Assert.Empty(_list.TakeResolves());

            var query = _list.TakeDueQueries().Single();
            Assert.Equal(Lan, query.Target);
            Assert.Empty(_list.TakeDueQueries());
            _now += 40;
            Assert.True(_list.Receive(Lan, Answer(TokenOf(query.Packet))));
            Assert.Equal(ServerState.Online, entry.State);
            Assert.Equal(40, entry.PingMs);
            Assert.Equal("Servidor", entry.Info!.ServerName);
        }

        [Fact]
        public void TokenZeroIsNeverUsed()
        {
            _token = 0;
            _list.AddFavorite("192.168.0.5", out _, out _);
            Assert.Equal(1u, TokenOf(_list.TakeDueQueries().Single().Packet));
        }

        [Fact]
        public void HostNameIsResolvedFirst()
        {
            _list.AddFavorite("exemplo.com:9000", out ServerEntry? entry, out _);
            Assert.Equal(ServerState.Resolving, entry!.State);
            Assert.Empty(_list.TakeDueQueries());
            Assert.Same(entry, _list.TakeResolves().Single());
            Assert.Empty(_list.TakeResolves());

            _list.Resolved(entry, IPAddress.Parse("::ffff:10.0.0.1"));
            Assert.Equal(new IPEndPoint(IPAddress.Parse("10.0.0.1"), 9000), _list.TakeDueQueries().Single().Target);
        }

        [Fact]
        public void UnknownNameCanBeRetriedByRefresh()
        {
            _list.AddFavorite("nao-existe.com", out ServerEntry? entry, out _);
            _list.TakeResolves();
            _list.Resolved(entry!, null);
            Assert.Equal(ServerState.NotFound, entry!.State);
            Assert.Empty(_list.TakeResolves());
            _list.Refresh();
            Assert.Equal(ServerState.Resolving, entry.State);
            Assert.Single(_list.TakeResolves());
        }

        [Fact]
        public void SilentNamedServerIsResolvedAgainOnRefresh()
        {
            _list.AddFavorite("meu-servidor.example", out ServerEntry? entry, out _);
            _list.Resolved(_list.TakeResolves().Single(), IPAddress.Parse("10.0.0.1"));
            _list.TakeDueQueries();
            _now += ServerList.QueryTimeoutMs + 1;
            _list.Tick();
            Assert.Equal(ServerState.NoResponse, entry!.State);
            _list.Refresh();
            Assert.Equal(ServerState.Resolving, entry.State);
            _list.Resolved(_list.TakeResolves().Single(), IPAddress.Parse("10.0.0.2"));
            Assert.Equal(IPAddress.Parse("10.0.0.2"), _list.TakeDueQueries().Single().Target.Address);
        }

        [Fact]
        public void SilentServerTimesOutAndIsRequeriedNoSoonerThanTheMinimum()
        {
            _list.AddFavorite("192.168.0.5", out ServerEntry? entry, out _);
            _list.TakeDueQueries();
            _now += ServerList.QueryTimeoutMs;
            _list.Tick();
            Assert.Equal(ServerState.Querying, entry!.State);
            _now += 1;
            _list.Tick();
            Assert.Equal(ServerState.NoResponse, entry.State);
            Assert.Null(entry.PingMs);

            _list.Refresh();
            var query = _list.TakeDueQueries().Single();
            Assert.Equal(ServerState.Querying, entry.State);
            _now += 100;
            Assert.True(_list.Receive(Lan, Answer(TokenOf(query.Packet))));
            _list.Refresh();
            Assert.Empty(_list.TakeDueQueries());
            _now += ServerList.MinRequeryMs;
            Assert.Single(_list.TakeDueQueries());
        }

        [Fact]
        public void RefreshDoesNotResendAPendingQuery()
        {
            _list.AddFavorite("192.168.0.5", out _, out _);
            _list.TakeDueQueries();
            _list.Refresh();
            Assert.Empty(_list.TakeDueQueries());
        }

        [Fact]
        public void OldInfoStaysVisibleWhileRequerying()
        {
            _list.AddFavorite("192.168.0.5", out ServerEntry? entry, out _);
            _list.Receive(Lan, Answer(TokenOf(_list.TakeDueQueries().Single().Packet)));
            _now += ServerList.MinRequeryMs;
            _list.Refresh();
            _list.TakeDueQueries();
            Assert.Equal(ServerState.Online, entry!.State);
            Assert.NotNull(entry.Info);
        }

        [Fact]
        public void OtherVersionIsIncompatible()
        {
            _list.AddFavorite("192.168.0.5", out ServerEntry? entry, out _);
            _list.Receive(Lan, Answer(TokenOf(_list.TakeDueQueries().Single().Packet), version: 1));
            Assert.Equal(ServerState.Incompatible, entry!.State);
        }

        [Fact]
        public void AnswersThatDoNotMatchAreIgnored()
        {
            _list.AddFavorite("192.168.0.5", out ServerEntry? entry, out _);
            uint token = TokenOf(_list.TakeDueQueries().Single().Packet);
            Assert.False(_list.Receive(Lan, Answer(token + 100)));
            Assert.False(_list.Receive(new IPEndPoint(IPAddress.Parse("192.168.0.6"), 7777), Answer(token)));
            Assert.False(_list.Receive(Lan, new byte[] { 1, 2, 3 }));
            Assert.Equal(ServerState.Querying, entry!.State);
            Assert.Single(_list.Entries);
        }

        [Fact]
        public void BroadcastAnswersBecomeLanEntriesAndCanBeFavorited()
        {
            uint token = TokenOf(_list.TakeBroadcast());
            _now += 15;
            Assert.True(_list.Receive(Lan, Answer(token, name: "Da LAN")));
            Assert.True(_list.Receive(Lan, Answer(token, name: "Da LAN")));
            ServerEntry lan = _list.Entries.Single();
            Assert.Equal(ServerOrigin.Lan, lan.Origin);
            Assert.Equal(15, lan.PingMs);
            Assert.Empty(_list.FavoriteTexts);

            Assert.True(_list.AddFavorite("192.168.0.5:7777", out ServerEntry? favorite, out _));
            Assert.Same(lan, favorite);
            Assert.Equal(ServerOrigin.Favorite, lan.Origin);
            Assert.Equal(new[] { "192.168.0.5:7777" }, _list.FavoriteTexts);
        }

        [Fact]
        public void BroadcastAnswerUpdatesAKnownFavorite()
        {
            _list.AddFavorite("192.168.0.5", out ServerEntry? entry, out _);
            uint token = TokenOf(_list.TakeBroadcast());
            Assert.True(_list.Receive(Lan, Answer(token)));
            Assert.Single(_list.Entries);
            Assert.Equal(ServerState.Online, entry!.State);
        }

        [Fact]
        public void LateOrMissingBroadcastAnswersAreIgnored()
        {
            Assert.False(_list.Receive(Lan, Answer(0)));
            uint token = TokenOf(_list.TakeBroadcast());
            _now += ServerList.QueryTimeoutMs + 1;
            Assert.False(_list.Receive(Lan, Answer(token)));
            Assert.Empty(_list.Entries);
        }

        [Fact]
        public void LanEntriesAreCapped()
        {
            uint token = TokenOf(_list.TakeBroadcast());
            for (int i = 0; i < ServerList.MaxLanEntries + 5; i++)
                _list.Receive(new IPEndPoint(IPAddress.Parse("10.0.0.1"), 2000 + i), Answer(token));
            Assert.Equal(ServerList.MaxLanEntries, _list.Entries.Count);
        }

        [Fact]
        public void FavoritesLoadSkippingBadAndRepeatedTextAndKeepOrder()
        {
            _list.TakeBroadcast();
            _list.LoadFavorites(new[] { "b.com", "lixo_", "a.com:8000", "B.COM:7777" });
            Assert.Equal(new[] { "b.com:7777", "a.com:8000" }, _list.FavoriteTexts);
            _list.LoadFavorites(null);
            Assert.False(_list.AddFavorite("b.com", out _, out string? error));
            Assert.Equal("Esse servidor já está na lista.", error);
            Assert.False(_list.AddFavorite("", out _, out error));
            Assert.Equal("Digite um endereço.", error);
        }

        [Fact]
        public void FavoritesComeBeforeLanEntries()
        {
            uint token = TokenOf(_list.TakeBroadcast());
            _list.Receive(Lan, Answer(token));
            _list.AddFavorite("a.com", out ServerEntry? favorite, out _);
            Assert.Same(favorite, _list.Entries[0]);
            _list.Remove(favorite!);
            Assert.Equal(ServerOrigin.Lan, _list.Entries.Single().Origin);
        }

        [Fact]
        public void FavoritesAreCapped()
        {
            for (int i = 0; i < ServerList.MaxFavorites; i++) Assert.True(_list.AddFavorite($"s{i}.com", out _, out _));
            Assert.False(_list.AddFavorite("mais.com", out _, out string? error));
            Assert.Contains("tire algum", error);
        }

        [Fact]
        public void BroadcastAnswerFromAnotherInterfaceWithSameKeyAndPortIsDeduplicated()
        {
            _list.AddFavorite("127.0.0.1:7777", out ServerEntry? favorite, out _);
            uint queryToken = TokenOf(_list.TakeDueQueries().Single().Packet);
            Assert.True(_list.Receive(new IPEndPoint(IPAddress.Loopback, 7777), Answer(queryToken, name: "Local")));

            uint broadcastToken = TokenOf(_list.TakeBroadcast());
            Assert.False(_list.Receive(new IPEndPoint(IPAddress.Parse("192.168.0.5"), 7777), Answer(broadcastToken, name: "Local")));
            Assert.Single(_list.Entries);
            Assert.Same(favorite, _list.Entries[0]);
        }

        [Fact]
        public void FavoriteAnswerPrunesEarlierLanDuplicateWithSameKeyAndPort()
        {
            uint broadcastToken = TokenOf(_list.TakeBroadcast());
            Assert.True(_list.Receive(new IPEndPoint(IPAddress.Parse("192.168.0.5"), 7777), Answer(broadcastToken, name: "Local")));
            Assert.False(_list.Receive(new IPEndPoint(IPAddress.Parse("172.20.0.1"), 7777), Answer(broadcastToken, name: "Local")));
            Assert.Single(_list.Entries);

            _list.AddFavorite("127.0.0.1:7777", out ServerEntry? favorite, out _);
            uint queryToken = TokenOf(_list.TakeDueQueries().Single().Packet);
            Assert.True(_list.Receive(new IPEndPoint(IPAddress.Loopback, 7777), Answer(queryToken, name: "Local")));
            Assert.Single(_list.Entries);
            Assert.Same(favorite, _list.Entries[0]);
        }

        [Fact]
        public void ConstructorNeedsClockAndTokens()
        {
            Assert.Throws<ArgumentNullException>(() => new ServerList(null!, () => 1));
            Assert.Throws<ArgumentNullException>(() => new ServerList(() => 0, null!));
        }
    }
}
