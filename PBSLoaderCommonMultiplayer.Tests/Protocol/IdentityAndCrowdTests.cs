using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Joining;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Session;
using PBSLoaderCommonMultiplayer.Tests.Content;
using PBSLoaderCommonMultiplayer.Tests.Server;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Protocol
{
    public class IdentityAndCrowdTests
    {
        static readonly byte[] SampleDigest = Enumerable.Range(1, ProtocolLimits.CatalogDigestBytes).Select(i => (byte)i).ToArray();
        static readonly VehicleChoice SampleBus = new("bus.ini", "skin.txt", 1);

        [Fact]
        public void ServerIdentitySignsAndVerifiesInfoAndChallengeWithDomainSeparation()
        {
            using ServerIdentity a = ServerIdentity.Create();
            using ServerIdentity b = ServerIdentity.Create();
            byte[] nonce = Enumerable.Range(0, ProtocolLimits.NonceBytes).Select(i => (byte)(i + 5)).ToArray();

            byte[] infoSig = a.SignInfo(42, ProtocolLimits.Version, SampleDigest);
            Assert.True(ServerIdentity.VerifyInfo(a.PublicKey, 42, ProtocolLimits.Version, SampleDigest, infoSig));
            Assert.False(ServerIdentity.VerifyInfo(a.PublicKey, 43, ProtocolLimits.Version, SampleDigest, infoSig));
            Assert.False(ServerIdentity.VerifyInfo(a.PublicKey, 42, ProtocolLimits.Version, null, infoSig));
            Assert.False(ServerIdentity.VerifyInfo(b.PublicKey, 42, ProtocolLimits.Version, SampleDigest, infoSig));

            byte[] chalSig = a.SignChallenge(ProtocolLimits.Version, nonce, SampleDigest);
            Assert.True(ServerIdentity.VerifyChallenge(a.PublicKey, ProtocolLimits.Version, nonce, SampleDigest, chalSig));
            Assert.False(ServerIdentity.VerifyChallenge(a.PublicKey, ProtocolLimits.Version, new byte[ProtocolLimits.NonceBytes], SampleDigest, chalSig));
            Assert.False(ServerIdentity.VerifyChallenge(b.PublicKey, ProtocolLimits.Version, nonce, SampleDigest, chalSig));
            // Assinatura de Info não vale para Challenge e ponto inválido/tamanho errado retorna false sem exceção.
            Assert.False(ServerIdentity.VerifyChallenge(a.PublicKey, ProtocolLimits.Version, nonce, SampleDigest, infoSig));
            Assert.False(ServerIdentity.VerifyChallenge(new byte[ProtocolLimits.PublicKeyBytes], ProtocolLimits.Version, nonce, SampleDigest, chalSig));
            Assert.False(ServerIdentity.VerifyChallenge(new byte[3], ProtocolLimits.Version, nonce, SampleDigest, chalSig));
            Assert.False(ServerIdentity.VerifyChallenge(a.PublicKey, ProtocolLimits.Version, new byte[3], SampleDigest, chalSig));

            Assert.Equal(64, a.Fingerprint.Length);
            Assert.Equal(19, a.ShortFingerprint.Length);
            Assert.Equal("", ServerIdentity.ShortFingerprintOf(""));
        }

        [Fact]
        public void ServerIdentityPersistsToDiskAndRefusesCorruptKeyWithoutOverwriting()
        {
            using var temp = new TempFolder();
            string keyPath = temp.Sub("identidade.key");

            string fingerprint;
            using (ServerIdentity created = ServerIdentity.LoadOrCreate(keyPath))
            {
                fingerprint = created.Fingerprint;
                Assert.True(File.Exists(keyPath));
            }
            using (ServerIdentity reloaded = ServerIdentity.LoadOrCreate(keyPath))
            {
                Assert.Equal(fingerprint, reloaded.Fingerprint);
            }

            byte[] corrupt = { 1, 2, 3, 4, 5 };
            File.WriteAllBytes(keyPath, corrupt);
            Assert.Throws<InvalidDataException>(() => ServerIdentity.LoadOrCreate(keyPath));
            // Nunca sobrescreve um arquivo existente corrompido.
            Assert.Equal(corrupt, File.ReadAllBytes(keyPath));
        }

        [Fact]
        public void JoinHandshakeBlocksForgedSignatureOrUnexpectedServerKey()
        {
            using ServerIdentity real = ServerIdentity.Create();
            using ServerIdentity imposter = ServerIdentity.Create();
            byte[] nonce = Enumerable.Range(0, ProtocolLimits.NonceBytes).Select(i => (byte)i).ToArray();

            // Chave diferente da esperada -> IdentityMismatch sem mandar Join.
            var handshake = new JoinHandshake("Ana", SampleDigest, "segredo", SampleBus, 0, real.PublicKey);
            byte[] imposterChallenge = new Challenge(nonce, true, SampleDigest, imposter.PublicKey,
                imposter.SignChallenge(ProtocolLimits.Version, nonce, SampleDigest)).Encode();
            Assert.Null(handshake.Receive(imposterChallenge));
            Assert.Equal(JoinState.IdentityMismatch, handshake.State);

            // Assinatura adulterada -> IdentityMismatch.
            var handshake2 = new JoinHandshake("Ana", SampleDigest, null, SampleBus, 0, real.PublicKey);
            byte[] badSig = real.SignChallenge(ProtocolLimits.Version, nonce, SampleDigest);
            badSig[0] ^= 0xFF;
            Assert.Null(handshake2.Receive(new Challenge(nonce, false, SampleDigest, real.PublicKey, badSig).Encode()));
            Assert.Equal(JoinState.IdentityMismatch, handshake2.State);

            // Chave correta + assinatura válida -> envia Join e grava ServerPublicKey.
            var ok = new JoinHandshake("Ana", SampleDigest, null, SampleBus, 0, real.PublicKey);
            byte[] goodChallenge = new Challenge(nonce, false, SampleDigest, real.PublicKey,
                real.SignChallenge(ProtocolLimits.Version, nonce, SampleDigest)).Encode();
            Assert.NotNull(ok.Receive(goodChallenge));
            Assert.Equal(JoinState.AwaitingWelcome, ok.State);
            Assert.Equal(real.PublicKey, ok.ServerPublicKey);
        }

        [Fact]
        public void ServerListDropsInfoResponseWithForgedSignature()
        {
            using ServerIdentity real = ServerIdentity.Create();
            var list = new ServerList(() => 1000, () => 7u);
            var ip = new IPEndPoint(IPAddress.Loopback, 7777);
            list.AddFavorite("127.0.0.1:7777", out ServerEntry? entry, out _);
            uint token = InfoRequest.Decode(list.TakeDueQueries().Single().Packet).Token;

            byte[] badSig = real.SignInfo(token, ProtocolLimits.Version, SampleDigest);
            badSig[0] ^= 0x55;
            byte[] forged = new InfoResponse(token, ProtocolLimits.Version, "Falso", "Mapa", 0, 32, false, SampleDigest, real.PublicKey, badSig).Encode();
            Assert.False(list.Receive(ip, forged));
            Assert.Equal(ServerState.Querying, entry!.State);

            byte[] valid = new InfoResponse(token, ProtocolLimits.Version, "Real", "Mapa", 0, 32, false, SampleDigest,
                real.PublicKey, real.SignInfo(token, ProtocolLimits.Version, SampleDigest)).Encode();
            Assert.True(list.Receive(ip, valid));
            Assert.Equal(ServerState.Online, entry.State);
        }

        [Fact]
        public void ServerTrustStoreEnforcesTofuDetectsMismatchAndRecoversFromCorruptIndex()
        {
            using var temp = new TempFolder();
            using ServerIdentity first = ServerIdentity.Create();
            using ServerIdentity second = ServerIdentity.Create();

            var store = new ServerTrustStore(temp.Path);
            Assert.Equal(TrustOutcome.FirstUse, store.Check("127.0.0.1:7777", first.PublicKey).Outcome);

            string fp = store.Trust("127.0.0.1:7777", first.PublicKey);
            Assert.Equal(first.Fingerprint, fp);

            // Recarrega do disco: mesma chave é confirmada, outra chave dá Mismatch.
            var reloaded = new ServerTrustStore(temp.Path);
            Assert.Equal(TrustOutcome.Trusted, reloaded.Check("127.0.0.1:7777", first.PublicKey).Outcome);
            TrustCheck mismatch = reloaded.Check("127.0.0.1:7777", second.PublicKey);
            Assert.Equal(TrustOutcome.Mismatch, mismatch.Outcome);
            Assert.Equal(first.Fingerprint, mismatch.SavedFingerprint);
            Assert.Equal(second.Fingerprint, mismatch.PresentedFingerprint);

            // Confirmação explícita atualiza e Forget remove.
            reloaded.Trust("127.0.0.1:7777", second.PublicKey);
            Assert.Equal(TrustOutcome.Trusted, reloaded.Check("127.0.0.1:7777", second.PublicKey).Outcome);
            Assert.True(reloaded.Forget("127.0.0.1:7777"));
            Assert.False(reloaded.Forget("127.0.0.1:7777"));

            // Arquivo corrompido não derruba o cliente.
            temp.Write(ServerTrustStore.FileName, System.Text.Encoding.UTF8.GetBytes("{quebrado"));
            var recovered = new ServerTrustStore(temp.Path);
            Assert.Equal(TrustOutcome.FirstUse, recovered.Check("127.0.0.1:7777", first.PublicKey).Outcome);
        }

        [Fact]
        public void ServerConfigRefusesIdentityInsidePreparedContentFolder()
        {
            string toml = @"
[servidor]
nome = ""Teste""
identidade = ""conteudo/identidade.key""
[mapa]
nome = ""GraficosLab""
[conteudo]
pasta_preparada = ""conteudo""
";
            ServerConfigLoader.Result result = ServerConfigLoader.Parse(toml, Path.GetTempPath());
            Assert.Null(result.Config);
            Assert.Contains(result.Errors, e => e.Contains("pasta_preparada"));
        }

        [Fact]
        public void CrowdNearRateSlowsFrom20HzTo10HzAboveThreshold()
        {
            Assert.Equal(InterestPolicy.NearIntervalMs, InterestPolicy.NearIntervalFor(InterestPolicy.CrowdedNearThreshold));
            Assert.Equal(InterestPolicy.CrowdedNearIntervalMs, InterestPolicy.NearIntervalFor(InterestPolicy.CrowdedNearThreshold + 1));
            Assert.Equal(InterestPolicy.CrowdedNearIntervalMs, InterestPolicy.IntervalMs(Vector3.Zero, new Vector3(10, 0, 0), InterestPolicy.CrowdedNearThreshold + 1));

            // 15 jogadores no mesmo ponto (14 vizinhos próximos > 12): o intervalo de repasse passa para 100 ms (10 Hz).
            var h = new SessionHarness(maxPlayers: 20, maxPerAddress: 20);
            int[] peers = Enumerable.Range(1, 15).Select(i => h.Join($"p{i}", vehicle: SampleBus, address: SessionHarness.Address(i))).ToArray();
            void SendPos(int peer, uint seq, Vector3 pos)
            {
                var snap = new VehicleSnapshot(seq, (uint)h.Now, LightFlags.None, 0, VehicleExtras.EngineOn, 0, 0,
                    new[] { new SectionPose(pos, Quaternion.Identity, Vector3.Zero) });
                h.Session.OnPacket(peer, snap.Encode(), h.Now);
            }
            for (int i = 0; i < peers.Length; i++) SendPos(peers[i], 1, new Vector3(i, 0, 0));
            h.Session.Tick(h.Now);
            h.Transport.Sent.Clear();

            // 50 ms depois: como há 14 vizinhos em 200 m, ainda não repassa.
            h.Now += 50;
            for (int i = 0; i < peers.Length; i++) SendPos(peers[i], 2, new Vector3(i, 0, 0));
            h.Session.Tick(h.Now);
            Assert.Empty(h.Transport.Sent);

            // 100 ms depois do primeiro envio: repassa normalmente.
            h.Now += 50;
            h.Session.Tick(h.Now);
            Assert.NotEmpty(h.Transport.Sent);
        }
    }
}
