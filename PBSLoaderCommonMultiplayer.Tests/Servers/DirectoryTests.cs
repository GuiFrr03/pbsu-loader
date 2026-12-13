using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Listing;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Servers
{
    public sealed class DirectoryTests
    {
        [Fact]
        public void SignAndVerifyAnnounceAndRemoveRoundTrip()
        {
            using ServerIdentity id = ServerIdentity.Create();
            using ServerIdentity other = ServerIdentity.Create();

            var announce = new DirectoryAnnounce(
                Timestamp: 1735000000,
                Port: 7777,
                HostOverride: "Jogar.PBS-Loader.Tech",
                Name: "Linha Expressa",
                Map: "Guarulhos",
                Players: 5,
                MaxPlayers: 32,
                PasswordRequired: true,
                ProtocolVersion: ProtocolLimits.Version,
                CatalogDigest: new string('A', 64));

            byte[] sig = DirectoryProtocol.SignAnnounce(id, announce);
            Assert.Equal(ServerIdentity.SignatureBytes, sig.Length);
            Assert.True(DirectoryProtocol.VerifyAnnounce(id.PublicKey, announce, sig));
            Assert.False(DirectoryProtocol.VerifyAnnounce(other.PublicKey, announce, sig));
            Assert.False(DirectoryProtocol.VerifyAnnounce(id.PublicKey, announce with { Players = 6 }, sig));

            byte[] announceJson = DirectoryProtocol.WriteSignedAnnounceJson(id, announce);
            using (JsonDocument doc = JsonDocument.Parse(announceJson))
            {
                JsonElement root = doc.RootElement;
                Assert.Equal(Convert.ToHexString(id.PublicKey).ToLowerInvariant(), root.GetProperty("publicKey").GetString());
                Assert.Equal("jogar.pbs-loader.tech", root.GetProperty("hostOverride").GetString());
                Assert.Equal(new string('a', 64), root.GetProperty("catalogDigest").GetString());
                byte[] parsedSig = Convert.FromHexString(root.GetProperty("signature").GetString()!);
                Assert.True(DirectoryProtocol.VerifyAnnounce(id.PublicKey, announce, parsedSig));
            }

            var remove = new DirectoryRemove(1735000045, 7777);
            byte[] remSig = DirectoryProtocol.SignRemove(id, remove);
            Assert.True(DirectoryProtocol.VerifyRemove(id.PublicKey, remove, remSig));
            Assert.False(DirectoryProtocol.VerifyRemove(id.PublicKey, remove with { Port = 7778 }, remSig));

            byte[] removeJson = DirectoryProtocol.WriteSignedRemoveJson(id, remove);
            using (JsonDocument doc = JsonDocument.Parse(removeJson))
            {
                byte[] parsedSig = Convert.FromHexString(doc.RootElement.GetProperty("signature").GetString()!);
                Assert.True(DirectoryProtocol.VerifyRemove(id.PublicKey, remove, parsedSig));
            }
        }

        [Fact]
        public void ValidatesDirectoryUrls()
        {
            Assert.True(DirectoryProtocol.IsValidDirectoryUrl(DirectoryProtocol.DefaultDirectoryUrl));
            Assert.True(DirectoryProtocol.IsValidDirectoryUrl("http://127.0.0.1:8787"));
            Assert.False(DirectoryProtocol.IsValidDirectoryUrl(""));
            Assert.False(DirectoryProtocol.IsValidDirectoryUrl("   "));
            Assert.False(DirectoryProtocol.IsValidDirectoryUrl("ftp://diretorio.pbs-loader.tech"));
            Assert.False(DirectoryProtocol.IsValidDirectoryUrl("https://diretorio.pbs-loader.tech?x=1"));
            Assert.False(DirectoryProtocol.IsValidDirectoryUrl("https://user:pass@diretorio.pbs-loader.tech"));
        }

        [Fact]
        public void ParseServerListFiltersMalformedDeduplicatesAndAcceptsValid()
        {
            using ServerIdentity id1 = ServerIdentity.Create();
            using ServerIdentity id2 = ServerIdentity.Create();
            string pub1 = Convert.ToHexString(id1.PublicKey).ToLowerInvariant();
            string pub2 = Convert.ToHexString(id2.PublicKey).ToLowerInvariant();

            string json = $@"{{
                ""servers"": [
                    {{
                        ""host"": ""203.0.113.10"", ""port"": 7777, ""publicKey"": ""{pub1}"", ""fingerprint"": ""{id1.Fingerprint}"",
                        ""name"": ""Servidor SP"", ""map"": ""Mapa SP"", ""players"": 4, ""maxPlayers"": 32,
                        ""passwordRequired"": false, ""protocolVersion"": 3, ""catalogDigest"": """"
                    }},
                    {{
                        ""host"": ""203.0.113.11"", ""port"": 7777, ""publicKey"": ""{pub1}"",
                        ""name"": ""Duplicado"", ""map"": ""Mapa SP"", ""players"": 1, ""maxPlayers"": 32,
                        ""passwordRequired"": false, ""protocolVersion"": 3, ""catalogDigest"": """"
                    }},
                    {{
                        ""host"": ""2001:db8::1"", ""port"": 7778, ""publicKey"": ""{pub2}"",
                        ""name"": ""Servidor IPv6"", ""map"": ""Mapa RJ"", ""players"": 0, ""maxPlayers"": 16,
                        ""passwordRequired"": true, ""protocolVersion"": 3, ""catalogDigest"": ""{new string('b', 64)}""
                    }},
                    {{ ""host"": ""bad host"", ""port"": 7777, ""publicKey"": ""{pub2}"", ""name"": ""X"", ""map"": ""Y"", ""players"": 0, ""maxPlayers"": 10, ""passwordRequired"": false, ""protocolVersion"": 3 }},
                    {{ ""host"": ""203.0.113.12"", ""port"": 80, ""publicKey"": ""{pub2}"", ""name"": ""X"", ""map"": ""Y"", ""players"": 0, ""maxPlayers"": 10, ""passwordRequired"": false, ""protocolVersion"": 3 }},
                    {{ ""host"": ""203.0.113.13"", ""port"": 7777, ""publicKey"": ""{pub2}"", ""fingerprint"": ""0000"", ""name"": ""X"", ""map"": ""Y"", ""players"": 0, ""maxPlayers"": 10, ""passwordRequired"": false, ""protocolVersion"": 3 }},
                    {{ ""host"": ""203.0.113.14"", ""port"": 7777, ""publicKey"": ""{pub2}"", ""name"": ""X"", ""map"": ""Y"", ""players"": 20, ""maxPlayers"": 10, ""passwordRequired"": false, ""protocolVersion"": 3 }},
                    {{ ""host"": ""203.0.113.15"", ""port"": 7777, ""publicKey"": ""zz"", ""name"": ""X"", ""map"": ""Y"", ""players"": 0, ""maxPlayers"": 10, ""passwordRequired"": false, ""protocolVersion"": 3 }}
                ]
            }}";

            IReadOnlyList<DirectoryServer> servers = DirectoryClient.ParseServerList(Encoding.UTF8.GetBytes(json));
            Assert.Equal(2, servers.Count);
            Assert.Equal("203.0.113.10:7777", servers[0].Address.ToString());
            Assert.Equal("Servidor SP", servers[0].Name);
            Assert.Equal(id1.Fingerprint, servers[0].Fingerprint);
            Assert.Equal("[2001:db8::1]:7778", servers[1].Address.ToString());
            Assert.True(servers[1].PasswordRequired);

            Assert.Throws<InvalidDataException>(() => DirectoryClient.ParseServerList(Encoding.UTF8.GetBytes("{")));
            Assert.Throws<InvalidDataException>(() => DirectoryClient.ParseServerList(Encoding.UTF8.GetBytes("{}")));
            Assert.Throws<InvalidDataException>(() => DirectoryClient.ParseServerList(new byte[DirectoryProtocol.MaxResponseBytes + 1]));
        }

        [Fact]
        public async Task FetchAsyncHandlesSuccessHttpErrorAndOversizedResponses()
        {
            using ServerIdentity id = ServerIdentity.Create();
            string pub = Convert.ToHexString(id.PublicKey).ToLowerInvariant();
            string okBody = $@"{{""servers"":[{{""host"":""jogar.pbs-loader.tech"",""port"":7777,""publicKey"":""{pub}"",""name"":""Oficial"",""map"":""Guarulhos"",""players"":7,""maxPlayers"":32,""passwordRequired"":false,""protocolVersion"":3,""catalogDigest"":""""}}]}}";

            using var okHttp = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(okBody, Encoding.UTF8, "application/json"),
            }));
            IReadOnlyList<DirectoryServer> list = await DirectoryClient.FetchAsync(okHttp, "https://diretorio.pbs-loader.tech/");
            Assert.Single(list);
            Assert.Equal("jogar.pbs-loader.tech:7777", list[0].Address.ToString());

            await Assert.ThrowsAsync<InvalidDataException>(() => DirectoryClient.FetchAsync(okHttp, "ftp://invalido"));

            using var hugeHttp = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(new byte[DirectoryProtocol.MaxResponseBytes + 10]),
            }));
            await Assert.ThrowsAsync<InvalidDataException>(() => DirectoryClient.FetchAsync(hugeHttp, "https://diretorio.pbs-loader.tech"));

            using var failHttp = new HttpClient(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
            await Assert.ThrowsAsync<HttpRequestException>(() => DirectoryClient.FetchAsync(failHttp, "https://diretorio.pbs-loader.tech"));
        }

        [Fact]
        public void ServerListAppliesPublicDirectoryWithoutDuplicatingFavoritesAndPromotesCleanly()
        {
            long now = 1000;
            uint token = 1;
            var list = new ServerList(() => now, () => token++);

            using ServerIdentity favId = ServerIdentity.Create();
            using ServerIdentity pubId1 = ServerIdentity.Create();
            using ServerIdentity pubId2 = ServerIdentity.Create();

            Assert.True(list.AddFavorite("203.0.113.10:7777", out ServerEntry? favEntry, out _));
            Assert.NotNull(favEntry);

            DirectoryServer MakeDir(ServerIdentity id, string host, int port, string name) => new(
                new ServerAddress(host, port),
                id.Fingerprint,
                id.ShortFingerprint,
                id.PublicKey,
                name,
                "Mapa SP",
                3,
                32,
                false,
                ProtocolLimits.Version,
                "");

            list.ApplyDirectory(new[]
            {
                MakeDir(favId, "203.0.113.10", 7777, "Meu Favorito"),
                MakeDir(pubId1, "203.0.113.20", 7777, "Publico IP"),
                MakeDir(pubId2, "jogar.pbs-loader.tech", 7778, "Publico DNS"),
            });

            Assert.Equal(3, list.Entries.Count);
            Assert.Equal(ServerOrigin.Favorite, list.Entries[0].Origin);
            Assert.Equal("Meu Favorito", list.Entries[0].DirectoryInfo?.Name);
            Assert.Equal(ServerOrigin.Public, list.Entries[1].Origin);
            Assert.Equal(ServerState.Querying, list.Entries[1].State);
            Assert.Equal(ServerOrigin.Public, list.Entries[2].Origin);
            Assert.Equal(ServerState.Resolving, list.Entries[2].State);

            // Promove Publico IP para favorito
            Assert.True(list.AddFavorite("203.0.113.20:7777", out ServerEntry? promoted, out _));
            Assert.Equal(ServerOrigin.Favorite, promoted!.Origin);

            // Nova resposta do diretório sem Publico DNS remove apenas a entrada pública ausente (mantém favoritos)
            list.ApplyDirectory(Array.Empty<DirectoryServer>());
            Assert.Equal(2, list.Entries.Count);
            Assert.All(list.Entries, e => Assert.Equal(ServerOrigin.Favorite, e.Origin));

            // Deduplicação proativa: como favEntry já conhece favId, outro IP com a mesma chave não cria duplicata.
            list.ApplyDirectory(new[] { MakeDir(favId, "203.0.113.99", 7777, "Mesmo Servidor") });
            Assert.Equal(2, list.Entries.Count);

            // Deduplicação reativa: favorito sem chave conhecida + entrada pública em outro host -> resposta UDP remove a duplicata pública.
            var list2 = new ServerList(() => now, () => token++);
            Assert.True(list2.AddFavorite("203.0.113.50:7777", out ServerEntry? fav2, out _));
            list2.ApplyDirectory(new[] { MakeDir(favId, "203.0.113.99", 7777, "Mesmo Servidor") });
            Assert.Equal(2, list2.Entries.Count);
            var queries = list2.TakeDueQueries();
            var favQuery = queries.First(q => q.Target.Equals(fav2!.EndPoint));
            uint favToken = InfoRequest.Decode(favQuery.Packet).Token;
            byte[] sig = favId.SignInfo(favToken, ProtocolLimits.Version, null);
            var infoResp = new InfoResponse(favToken, ProtocolLimits.Version, "Fav", "Mapa", 1, 32, false, null, favId.PublicKey, sig);
            now += 25;
            Assert.True(list2.Receive(fav2!.EndPoint!, infoResp.Encode()));
            Assert.DoesNotContain(list2.Entries, e => e.Origin == ServerOrigin.Public && e.Address.Host == "203.0.113.99");
            Assert.Single(list2.Entries);
        }

        [Fact]
        public void ServerConfigParsesAndValidatesDirectorySection()
        {
            string defaultsToml = @"
[servidor]
nome = ""Teste""
[mapa]
nome = ""Mapa""
";
            ServerConfigLoader.Result def = ServerConfigLoader.Parse(defaultsToml, Path.GetTempPath());
            Assert.Empty(def.Errors);
            Assert.NotNull(def.Config);
            Assert.False(def.Config!.Directory.Public);
            Assert.Equal("", def.Config.Directory.PublicHost);
            Assert.Equal(DirectoryProtocol.DefaultDirectoryUrl, def.Config.Directory.Url);

            string customToml = @"
[servidor]
nome = ""Teste""
[mapa]
nome = ""Mapa""
[diretorio]
publico = true
endereco_publico = ""Jogar.PBS-Loader.Tech""
url = ""https://diretorio.pbs-loader.tech/""
";
            ServerConfigLoader.Result custom = ServerConfigLoader.Parse(customToml, Path.GetTempPath());
            Assert.Empty(custom.Errors);
            Assert.True(custom.Config!.Directory.Public);
            Assert.Equal("jogar.pbs-loader.tech", custom.Config.Directory.PublicHost);
            Assert.Equal("https://diretorio.pbs-loader.tech", custom.Config.Directory.Url);

            string badToml = @"
[servidor]
nome = ""Teste""
[mapa]
nome = ""Mapa""
[diretorio]
publico = true
endereco_publico = ""host:7777""
url = ""ftp://errado""
";
            ServerConfigLoader.Result bad = ServerConfigLoader.Parse(badToml, Path.GetTempPath());
            Assert.Null(bad.Config);
            Assert.Contains(bad.Errors, e => e.Contains("endereco_publico"));
            Assert.Contains(bad.Errors, e => e.Contains("diretorio.url"));
        }

        [Fact]
        public async Task DirectoryAnnouncerPostsSignedHeartbeatAndDeletesOnDispose()
        {
            using ServerIdentity id = ServerIdentity.Create();
            var config = new ServerConfig("Linha 01", 7777, 32, 4, "", "Guarulhos", Path.GetTempPath())
            {
                Directory = new DirectoryConfig(true, "jogar.pbs-loader.tech", "https://diretorio.pbs-loader.tech"),
            };

            var seen = new List<(HttpMethod Method, string Url, string Body)>();
            var infoLogs = new List<string>();
            var errorLogs = new List<string>();
            DateTimeOffset clock = DateTimeOffset.FromUnixTimeSeconds(1735000000);
            HttpStatusCode nextStatus = HttpStatusCode.OK;

            var handler = new StubHandler(req =>
            {
                string body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                seen.Add((req.Method, req.RequestUri!.ToString(), body));
                return new HttpResponseMessage(nextStatus) { Content = new StringContent("{\"ok\":true}") };
            });

            byte[] digest = Enumerable.Repeat((byte)0xAB, ProtocolLimits.CatalogDigestBytes).ToArray();
            using (var announcer = new DirectoryAnnouncer(config, 7777, id, () => 9, () => digest,
                infoLogs.Add, errorLogs.Add, handler, () => clock))
            {
                Assert.True(await announcer.AnnounceOnceAsync());
                Assert.Single(infoLogs);
                Assert.Empty(errorLogs);
                Assert.Single(seen);
                Assert.Equal(HttpMethod.Post, seen[0].Method);
                Assert.Equal("https://diretorio.pbs-loader.tech/v1/announce", seen[0].Url);

                using (JsonDocument doc = JsonDocument.Parse(seen[0].Body))
                {
                    JsonElement r = doc.RootElement;
                    var parsed = new DirectoryAnnounce(
                        r.GetProperty("timestamp").GetInt64(),
                        r.GetProperty("port").GetInt32(),
                        r.GetProperty("hostOverride").GetString()!,
                        r.GetProperty("name").GetString()!,
                        r.GetProperty("map").GetString()!,
                        r.GetProperty("players").GetInt32(),
                        r.GetProperty("maxPlayers").GetInt32(),
                        r.GetProperty("passwordRequired").GetBoolean(),
                        (ushort)r.GetProperty("protocolVersion").GetInt32(),
                        r.GetProperty("catalogDigest").GetString()!);
                    Assert.Equal(9, parsed.Players);
                    Assert.True(DirectoryProtocol.VerifyAnnounce(id.PublicKey, parsed, Convert.FromHexString(r.GetProperty("signature").GetString()!)));
                }

                // Erro HTTP deve logar apenas uma vez dentro da janela de cooldown
                nextStatus = HttpStatusCode.Forbidden;
                Assert.False(await announcer.AnnounceOnceAsync());
                Assert.False(await announcer.AnnounceOnceAsync());
                Assert.Single(errorLogs);

                nextStatus = HttpStatusCode.OK;
            }

            // Dispose envia DELETE assinado automaticamente porque anunciou ao menos uma vez
            Assert.Equal(HttpMethod.Delete, seen[^1].Method);
            using (JsonDocument doc = JsonDocument.Parse(seen[^1].Body))
            {
                JsonElement r = doc.RootElement;
                var rem = new DirectoryRemove(r.GetProperty("timestamp").GetInt64(), r.GetProperty("port").GetInt32());
                Assert.True(DirectoryProtocol.VerifyRemove(id.PublicKey, rem, Convert.FromHexString(r.GetProperty("signature").GetString()!)));
            }
        }

        sealed class StubHandler : HttpMessageHandler
        {
            readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

            public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
                Task.FromResult(_respond(request));
        }
    }
}
