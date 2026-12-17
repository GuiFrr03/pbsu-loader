using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Host;
using PBSLoaderCommonMultiplayer.Protocol.Joining;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using PBSLoaderCommonMultiplayer.Protocol.Wire;
using PBSLoaderCommonMultiplayer.Tests.Content;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Host
{
    public class PrivateRoomTests
    {
        internal sealed class FakeHostTransport : IPrivateHostTransport
        {
            public readonly Dictionary<int, List<(byte[] Packet, bool Reliable)>> Sent = new();
            public readonly Dictionary<int, byte[]?> Disconnected = new();
            public Func<int, bool> CanSend = _ => true;

            public void Send(int peerId, byte[] packet, bool reliable)
            {
                if (!Sent.TryGetValue(peerId, out List<(byte[], bool)>? list)) Sent[peerId] = list = new();
                list.Add((packet, reliable));
            }

            public void Disconnect(int peerId, byte[]? reasonPacket) => Disconnected[peerId] = reasonPacket;

            public bool CanSendReliable(int peerId) => CanSend(peerId);

            public List<byte[]> OfType(int peerId, MessageType type) =>
                Sent.TryGetValue(peerId, out List<(byte[] Packet, bool Reliable)>? list)
                    ? list.Where(x => MessageCodec.PeekType(x.Packet) == type).Select(x => x.Packet).ToList()
                    : new List<byte[]>();

            public void ClearSent() => Sent.Clear();
        }

        [Fact]
        public void PrivateRoomDigestAndVisualTransferMessagesRoundTrip()
        {
            byte[] sentinel = CatalogDigest.CreatePrivateRoomDigest();
            Assert.Equal(ProtocolLimits.CatalogDigestBytes, sentinel.Length);
            Assert.True(CatalogDigest.IsPrivateRoom(sentinel));
            Assert.False(CatalogDigest.IsPrivateRoom(new byte[32]));
            Assert.False(CatalogDigest.IsPrivateRoom(SHA256.HashData(Encoding.UTF8.GetBytes("outro"))));

            byte[] sha = SHA256.HashData(Encoding.UTF8.GetBytes("bus-blob"));
            byte[] offerWire = new VisualOffer(7, sha, 123456).Encode();
            VisualOffer offer = VisualOffer.Decode(offerWire);
            Assert.Equal((ushort)7, offer.PlayerId);
            Assert.Equal(sha, offer.VisualSha256);
            Assert.Equal(123456u, offer.TotalBytes);

            byte[] reqWire = new VisualRequest(sha).Encode();
            Assert.Equal(sha, VisualRequest.Decode(reqWire).VisualSha256);

            var payload = new byte[] { 1, 2, 3, 4, 5, 6 };
            byte[] chunkWire = new VisualChunk(sha, 10, 20, payload).Encode();
            VisualChunk chunk = VisualChunk.Decode(chunkWire);
            Assert.Equal(sha, chunk.VisualSha256);
            Assert.Equal(10u, chunk.Offset);
            Assert.Equal(20u, chunk.TotalBytes);
            Assert.Equal(payload, chunk.Data);

            Assert.Throws<ArgumentException>(() => new VisualChunk(sha, 0, 10, Array.Empty<byte>()).Encode());
            Assert.Throws<ArgumentException>(() => new VisualChunk(sha, 18, 20, payload).Encode());
            Assert.Throws<MalformedPacketException>(() => VisualChunk.Decode(new byte[] { (byte)MessageType.VisualChunk, 1, 2 }));
        }

        [Fact]
        public void VisualBlobCodecPacksAndUnpacksLod0PackageWithIntegrityChecks()
        {
            using var folder = new TempFolder();
            string rawDir = Path.Combine(folder.Path, "bus_raw");

            var mesh = new MeshData(
                new[] { 0f, 0f, 0f, 1f, 0f, 0f, 0f, 1f, 0f },
                new[] { 0f, 0f, 1f, 0f, 0f, 1f, 0f, 0f, 1f },
                new[] { 0f, 0f, 1f, 0f, 0f, 1f },
                new[] { new[] { 0, 1, 2 } });
            byte[] texChain = new byte[TextureMips.ChainBytes(8, 8, TextureCodec.Dxt1, 2)];
            new Random(42).NextBytes(texChain);

            using (var export = new RawVisualExport(rawDir))
            {
                int mIdx = export.AddMesh(mesh);
                int tIdx = export.AddTexture(8, 8, TextureCodec.Dxt1, 2, texChain);
                var section = new VisualSection("cabine", IdentityMatrix());
                var material = new VisualMaterial(
                    "Standard",
                    new[] { 1f, 1f, 1f, 1f },
                    new[] { new VisualTextureSlot("_MainTex", tIdx, new[] { 1f, 1f, 0f, 0f }) },
                    2000,
                    Array.Empty<string>(),
                    new Dictionary<string, float>(),
                    new Dictionary<string, float[]>(),
                    -1);
                var part = new VisualPart("carroceria", 0, mIdx, new[] { 0 }, IdentityMatrix(), null);
                export.Commit(new[] { section }, new[] { part }, new[] { material });
            }

            (byte[] blob, byte[] sha, string hex) = VisualBlobCodec.PackFolder(rawDir);
            Assert.Equal(32, sha.Length);
            Assert.Equal(64, hex.Length);
            Assert.Equal(sha, SHA256.HashData(blob));

            LoadedVisualPackage loaded = VisualBlobCodec.UnpackToLoaded(blob);
            Assert.Equal(0, loaded.Package.Lod);
            Assert.Single(loaded.Meshes);
            Assert.Equal(3, loaded.Meshes[0].VertexCount);
            Assert.Single(loaded.Textures);
            Assert.Equal(texChain, loaded.Textures[0]);

            // Blob corrompido é rejeitado com segurança.
            byte[] broken = (byte[])blob.Clone();
            broken[broken.Length / 2] ^= 0xFF;
            Assert.Throws<ContentRejectedException>(() => VisualBlobCodec.UnpackToLoaded(broken));
            Assert.Throws<ContentRejectedException>(() => VisualBlobCodec.UnpackToLoaded(ReadOnlySpan<byte>.Empty));
        }

        [Fact]
        public void LocalModCatalogScansMapsBusesSkinsAndCreatesLocalGameSelection()
        {
            using var folder = new TempFolder();
            string mapsDir = Path.Combine(folder.Path, "mapas");
            string busesDir = Path.Combine(folder.Path, "onibus");
            Directory.CreateDirectory(mapsDir);
            Directory.CreateDirectory(busesDir);

            File.WriteAllText(Path.Combine(mapsDir, "Guarulhos.map.txt"), "[map]\nbaseDir=Guarulhos\n");
            File.WriteAllText(Path.Combine(mapsDir, "CCS Beta.map.txt"), "[map]\nbaseDir=CCS\n");

            File.WriteAllText(Path.Combine(busesDir, "urbanuss.ini"), "[mod]\nname=Busscar Urbanuss\npreview=foto.png\n[config]\nbaseDir=urbanuss\n[folders]\nskins=Pinturas\n");
            Directory.CreateDirectory(Path.Combine(busesDir, "urbanuss", "Pinturas"));
            File.WriteAllBytes(Path.Combine(busesDir, "urbanuss", "foto.png"), new byte[] { 1, 2, 3, 4 });
            File.WriteAllText(Path.Combine(busesDir, "urbanuss", "Pinturas", "sp_trans.txt"), "[skin]\nskin001=pintura.png\n");
            File.WriteAllBytes(Path.Combine(busesDir, "urbanuss", "Pinturas", "pintura.png"), new byte[] { 5, 6, 7, 8 });

            File.WriteAllText(Path.Combine(busesDir, "sem_skin.ini"), "[mod]\nname=Simples\n[config]\nbaseDir=simples\n");
            Directory.CreateDirectory(Path.Combine(busesDir, "simples"));

            File.WriteAllText(Path.Combine(busesDir, "solta.ini"), "[mod]\nname=Com Imagem Solta\n[config]\nbaseDir=solta\n");
            Directory.CreateDirectory(Path.Combine(busesDir, "solta", "skins"));
            File.WriteAllBytes(Path.Combine(busesDir, "solta", "skins", "vermelho.png"), new byte[] { 9, 8, 7, 6 });

            IReadOnlyList<LocalMapInfo> maps = LocalModCatalog.ScanMaps(mapsDir);
            Assert.Equal(2, maps.Count);
            Assert.NotNull(LocalModCatalog.FindMap(mapsDir, "guarulhos"));
            Assert.NotNull(LocalModCatalog.FindMap(mapsDir, "CCS Beta.map.txt"));
            Assert.Null(LocalModCatalog.FindMap(mapsDir, "Inexistente"));

            IReadOnlyList<LocalBusInfo> buses = LocalModCatalog.ScanBuses(busesDir);
            Assert.Equal(3, buses.Count);
            LocalBusInfo urbanuss = buses.Single(b => b.Id == "urbanuss.ini");
            Assert.Equal("Busscar Urbanuss", urbanuss.DisplayName);
            Assert.NotNull(urbanuss.PreviewPath);
            Assert.Equal("Pinturas", urbanuss.SkinsSubDir);
            Assert.Equal(new[] { "sp_trans.txt" }, urbanuss.Skins);
            Assert.NotNull(LocalModCatalog.FindSkinPreview(urbanuss, "sp_trans.txt"));

            LocalBusInfo loose = buses.Single(b => b.Id == "solta.ini");
            Assert.Equal(new[] { "vermelho.png" }, loose.Skins);
            Assert.NotNull(LocalModCatalog.FindSkinPreview(loose, "vermelho.png"));
            GameSelection withLoose = GameSelection.CreateLocal(maps[0], loose, "vermelho.png");
            Assert.Equal("vermelho.png", withLoose.Vehicle.Skin);

            GameSelection withSkin = GameSelection.CreateLocal(maps[0], urbanuss, "sp_trans.txt");
            Assert.Equal("urbanuss.ini", withSkin.Vehicle.VehicleId);
            Assert.Equal("sp_trans.txt", withSkin.Vehicle.Skin);

            LocalBusInfo noSkin = buses.Single(b => b.Id == "sem_skin.ini");
            GameSelection withoutSkin = GameSelection.CreateLocal(maps[0], noSkin, null);
            Assert.Equal("default.txt", withoutSkin.Vehicle.Skin);
            Assert.Equal("", withoutSkin.Prefs.Single(p => p.Key == "skinDoMod").Text);
            Assert.Equal(new GamePref("ativarGridPrasArvores", null, 0, DefaultNumber: 1), withoutSkin.Prefs.Single(p => p.Key == "ativarGridPrasArvores"));
            Assert.Equal(new GamePref("usarTriggerPrasArvores", null, 0, DefaultNumber: 1), withoutSkin.Prefs.Single(p => p.Key == "usarTriggerPrasArvores"));
        }

        [Fact]
        public void PrivateRoomEngineHandlesInfoHandshakeSnapshotsVisualRelayEvictionAndKick()
        {
            var transport = new FakeHostTransport();
            using ServerIdentity identity = ServerIdentity.Create();
            var engine = new PrivateRoomEngine(
                transport,
                identity,
                new PrivateRoomConfig("Sala do Lucas", "CCS Beta", MaxPlayers: 4, Password: "123", SnapshotRateHz: 20),
                nowMs: 1000);

            // 1. Consulta sem conexão devolve sentinela P2P assinada.
            byte[]? infoBytes = engine.HandleUnconnectedInfo(new InfoRequest(99u).Encode());
            Assert.NotNull(infoBytes);
            InfoResponse info = InfoResponse.Decode(infoBytes!);
            Assert.True(CatalogDigest.IsPrivateRoom(info.CatalogSha256));
            Assert.True(info.PasswordRequired);
            Assert.Equal("Sala do Lucas", info.ServerName);
            Assert.Equal("CCS Beta", info.MapName);
            Assert.True(ServerIdentity.VerifyInfo(info.ServerPublicKey, info.Token, info.ProtocolVersion, info.CatalogSha256, info.Signature));

            // 2. Senha errada é recusada.
            Assert.Null(engine.AcceptConnection(1, new Hello(ProtocolLimits.Version, "Invad").Encode(), 1010));
            engine.OnPeerConnected(1);
            Challenge chBad = Challenge.Decode(Assert.Single(transport.OfType(1, MessageType.Challenge)));
            byte[] wrongProof = PasswordProof.Compute(PasswordProof.DeriveKey("errada"), chBad.Nonce);
            engine.OnPacket(1, new Join(wrongProof, new VehicleChoice("a.ini", "s.txt", 1)).Encode(), 1020);
            Assert.True(transport.Disconnected.ContainsKey(1));
            Assert.Equal(RejectReason.WrongPassword, Rejected.Decode(transport.Disconnected[1]!).Reason);

            // 3. Jogadores 10 (Host) e 20 (Amigo) entram com qualquer ônibus local.
            ushort id1 = JoinPeer(engine, transport, peerId: 10, "Lucas", "123", new VehicleChoice("meu_bus.ini", "skin_a.txt", 1), 1100);
            ushort id2 = JoinPeer(engine, transport, peerId: 20, "Pedro", "123", new VehicleChoice("outro_bus.ini", "default.txt", 1), 1200);
            Assert.Equal(2, engine.JoinedCount);

            // 4. Snapshot + relógio são repassados no Tick.
            var snap = new VehicleSnapshot(1, 100, LightFlags.LowBeam, 0, VehicleExtras.EngineOn, 0, 0,
                new[] { new SectionPose(new Vector3(10, 0, 20), Quaternion.Identity, Vector3.UnitZ) });
            engine.OnPacket(10, snap.Encode(), 1250);
            engine.Tick(2300);
            Assert.NotEmpty(transport.OfType(20, MessageType.SnapshotBatch));
            Assert.NotEmpty(transport.OfType(20, MessageType.ServerClock));
            Assert.Empty(transport.OfType(10, MessageType.SnapshotBatch));

            // 5. Fluxo completo de oferta, pedido sob demanda e retransmissão de visual P2P em blocos.
            transport.ClearSent();
            var fakeBlob = new byte[VisualChunk.MaxChunkBytes * 2 + 500];
            new Random(7).NextBytes(fakeBlob);
            byte[] blobSha = SHA256.HashData(fakeBlob);

            engine.OnPacket(10, new VisualOffer(0, blobSha, (uint)fakeBlob.Length).Encode(), 2350);
            VisualOffer relayedOffer = VisualOffer.Decode(Assert.Single(transport.OfType(20, MessageType.VisualOffer)));
            Assert.Equal(id1, relayedOffer.PlayerId);
            Assert.Equal(blobSha, relayedOffer.VisualSha256);

            // Amigo pede o visual → Host pede uma única vez para o dono (peer 10).
            engine.OnPacket(20, new VisualRequest(blobSha).Encode(), 2400);
            Assert.Single(transport.OfType(10, MessageType.VisualRequest));

            // Peer 10 envia os blocos ao Host.
            for (uint off = 0; off < fakeBlob.Length; off += VisualChunk.MaxChunkBytes)
            {
                int len = (int)Math.Min(VisualChunk.MaxChunkBytes, fakeBlob.Length - off);
                var slice = new byte[len];
                Buffer.BlockCopy(fakeBlob, (int)off, slice, 0, len);
                engine.OnPacket(10, new VisualChunk(blobSha, off, (uint)fakeBlob.Length, slice).Encode(), 2450);
            }
            Assert.Equal(1, engine.CachedVisualCount);

            // Host bombeia os blocos de 8 KB para o peer 20 respeitando CanSendReliable (2 blocos por tick).
            transport.CanSend = _ => false;
            engine.Tick(2500);
            Assert.Empty(transport.OfType(20, MessageType.VisualChunk));

            transport.CanSend = _ => true;
            for (int t = 0; t < 5; t++) engine.Tick(2550 + t * 50);
            List<byte[]> receivedChunks = transport.OfType(20, MessageType.VisualChunk);
            Assert.Equal(5, receivedChunks.Count);
            byte[] reassembled = receivedChunks.SelectMany(c => VisualChunk.Decode(c).Data).ToArray();
            Assert.Equal(fakeBlob, reassembled);

            // Reanúncio idêntico de veículo (1 seção após spawn) não envia VehicleChanged redundante nem limpa o visual.
            transport.ClearSent();
            engine.OnPacket(10, new ChangeVehicle(new VehicleChoice("meu_bus.ini", "skin_a.txt", 1)).Encode(), 2590);
            Assert.Empty(transport.OfType(20, MessageType.VehicleChanged));
            Assert.Equal(1, engine.CachedVisualCount);

            // 6. Novo amigo (peer 30) já recebe a oferta no Join e baixa direto do cache do Host sem tocar no peer 10.
            transport.ClearSent();
            JoinPeer(engine, transport, peerId: 30, "Maria", "123", new VehicleChoice("terceiro.ini", "default.txt", 1), 2600);
            Assert.Single(transport.OfType(30, MessageType.VisualOffer));
            engine.OnPacket(30, new VisualRequest(blobSha).Encode(), 2650);
            for (int t = 0; t < 5; t++) engine.Tick(2700 + t * 50);
            Assert.Empty(transport.OfType(10, MessageType.VisualRequest));
            Assert.Equal(5, transport.OfType(30, MessageType.VisualChunk).Count);

            // 7. Trocar de veículo limpa o visual antigo do cache do Host.
            engine.OnPacket(10, new ChangeVehicle(new VehicleChoice("novo_bus.ini", "s.txt", 2)).Encode(), 2800);
            Assert.Equal(0, engine.CachedVisualCount);

            // 8. Host expulsa peer 20 e depois encerra a sala.
            Assert.True(engine.Kick(id2));
            Assert.Equal(RejectReason.Kicked, Rejected.Decode(transport.Disconnected[20]!).Reason);
            Assert.Equal(2, engine.JoinedCount);

            engine.Shutdown();
            Assert.Equal(0, engine.JoinedCount);
            Assert.Equal(RejectReason.ServerShutdown, Rejected.Decode(transport.Disconnected[30]!).Reason);
        }

        [Fact]
        public void PrivateRoomEngineRelaysSignPackagesThroughTheVisualTransferPath()
        {
            var transport = new FakeHostTransport();
            using ServerIdentity identity = ServerIdentity.Create();
            var engine = new PrivateRoomEngine(transport, identity,
                new PrivateRoomConfig("Sala", "Mapa", MaxPlayers: 4, Password: "", SnapshotRateHz: 20), nowMs: 1000);
            ushort ownerId = JoinPeer(engine, transport, peerId: 10, "Dono", "", new VehicleChoice("a.ini", "s.txt", 1), 1100);
            JoinPeer(engine, transport, peerId: 20, "Amigo", "", new VehicleChoice("b.ini", "s.txt", 1), 1200);

            byte[] package = SignPackage.Pack(new Dictionary<string, byte[]> { ["1.png"] = new byte[VisualChunk.MaxChunkBytes + 100] })!;
            byte[] sha = SHA256.HashData(package);
            transport.ClearSent();

            engine.OnPacket(10, new SignOffer(999, "Linha 1", sha, (uint)package.Length).Encode(), 1300);

            SignOffer relayed = SignOffer.Decode(Assert.Single(transport.OfType(20, MessageType.SignOffer)));
            Assert.Equal(ownerId, relayed.PlayerId);
            Assert.Equal("Linha 1", relayed.Sign);
            Assert.Empty(transport.OfType(10, MessageType.SignOffer));

            engine.OnPacket(20, new VisualRequest(sha).Encode(), 1400);
            Assert.Single(transport.OfType(10, MessageType.VisualRequest));
            for (uint offset = 0; offset < package.Length; offset += VisualChunk.MaxChunkBytes)
            {
                int length = (int)Math.Min(VisualChunk.MaxChunkBytes, package.Length - offset);
                engine.OnPacket(10, new VisualChunk(sha, offset, (uint)package.Length, package.AsSpan((int)offset, length).ToArray()).Encode(), 1450);
            }
            for (int t = 0; t < 4; t++) engine.Tick(1500 + t * 50);
            byte[] received = transport.OfType(20, MessageType.VisualChunk).SelectMany(c => VisualChunk.Decode(c).Data).ToArray();
            Assert.Equal(package, received);
            Assert.Equal(1, engine.CachedVisualCount);

            engine.OnPacket(10, new ChangeVehicle(new VehicleChoice("outro.ini", "s.txt", 2)).Encode(), 1700);
            Assert.Equal(1, engine.CachedVisualCount);

            transport.ClearSent();
            JoinPeer(engine, transport, peerId: 30, "Novo", "", new VehicleChoice("c.ini", "s.txt", 1), 1800);
            Assert.Equal(ownerId, SignOffer.Decode(Assert.Single(transport.OfType(30, MessageType.SignOffer))).PlayerId);
            engine.OnPacket(30, new VisualRequest(sha).Encode(), 1900);
            for (int t = 0; t < 4; t++) engine.Tick(2000 + t * 50);
            Assert.Empty(transport.OfType(10, MessageType.VisualRequest));
            Assert.Equal(package, transport.OfType(30, MessageType.VisualChunk).SelectMany(c => VisualChunk.Decode(c).Data).ToArray());
        }

        [Fact]
        public void ChangingSignWithdrawsTheOldPackageAndHandsTheTransferToAnotherOwner()
        {
            var transport = new FakeHostTransport();
            using ServerIdentity identity = ServerIdentity.Create();
            var engine = new PrivateRoomEngine(transport, identity,
                new PrivateRoomConfig("Sala", "Mapa", MaxPlayers: 5, Password: "", SnapshotRateHz: 20), nowMs: 1000);
            JoinPeer(engine, transport, peerId: 10, "Dono", "", new VehicleChoice("a.ini", "s.txt", 1), 1100);
            JoinPeer(engine, transport, peerId: 20, "Outro dono", "", new VehicleChoice("b.ini", "s.txt", 1), 1150);
            JoinPeer(engine, transport, peerId: 30, "Amigo", "", new VehicleChoice("c.ini", "s.txt", 1), 1200);

            byte[] package = SignPackage.Pack(new Dictionary<string, byte[]> { ["1.png"] = new byte[VisualChunk.MaxChunkBytes + 100] })!;
            byte[] sha = SHA256.HashData(package);
            engine.OnPacket(10, new SignOffer(0, "Linha 1", sha, (uint)package.Length).Encode(), 1300);
            engine.OnPacket(20, new SignOffer(0, "Linha 1", sha, (uint)package.Length).Encode(), 1310);
            engine.OnPacket(30, new VisualRequest(sha).Encode(), 1400);
            Assert.Single(transport.OfType(10, MessageType.VisualRequest));
            engine.OnPacket(10, new VisualChunk(sha, 0, (uint)package.Length, package.AsSpan(0, VisualChunk.MaxChunkBytes).ToArray()).Encode(), 1450);
            transport.ClearSent();

            engine.OnPacket(10, new SetSign("linha 1").Encode(), 1480);
            Assert.Empty(transport.OfType(20, MessageType.VisualRequest));

            engine.OnPacket(10, new SetSign("Linha 2").Encode(), 1500);
            Assert.Single(transport.OfType(20, MessageType.VisualRequest));
            for (uint offset = 0; offset < package.Length; offset += VisualChunk.MaxChunkBytes)
            {
                int length = (int)Math.Min(VisualChunk.MaxChunkBytes, package.Length - offset);
                engine.OnPacket(20, new VisualChunk(sha, offset, (uint)package.Length, package.AsSpan((int)offset, length).ToArray()).Encode(), 1550);
            }
            for (int t = 0; t < 4; t++) engine.Tick(1600 + t * 50);
            Assert.Equal(package, transport.OfType(30, MessageType.VisualChunk).SelectMany(c => VisualChunk.Decode(c).Data).ToArray());

            engine.OnPacket(20, new SetSign("Linha 3").Encode(), 1800);
            Assert.Equal(0, engine.CachedVisualCount);
            transport.ClearSent();
            JoinPeer(engine, transport, peerId: 40, "Novo", "", new VehicleChoice("d.ini", "s.txt", 1), 1900);
            Assert.Empty(transport.OfType(40, MessageType.SignOffer));
        }

        [Fact]
        public void WithdrawnPackageWithoutAnotherOwnerStopsTheTransfer()
        {
            var transport = new FakeHostTransport();
            using ServerIdentity identity = ServerIdentity.Create();
            var engine = new PrivateRoomEngine(transport, identity,
                new PrivateRoomConfig("Sala", "Mapa", MaxPlayers: 4, Password: "", SnapshotRateHz: 20), nowMs: 1000);
            JoinPeer(engine, transport, peerId: 10, "Dono", "", new VehicleChoice("a.ini", "s.txt", 1), 1100);
            JoinPeer(engine, transport, peerId: 30, "Amigo", "", new VehicleChoice("c.ini", "s.txt", 1), 1200);

            byte[] package = SignPackage.Pack(new Dictionary<string, byte[]> { ["1.png"] = new byte[VisualChunk.MaxChunkBytes + 100] })!;
            byte[] sha = SHA256.HashData(package);
            engine.OnPacket(10, new SignOffer(0, "Linha 1", sha, (uint)package.Length).Encode(), 1300);
            engine.OnPacket(30, new VisualRequest(sha).Encode(), 1400);
            engine.OnPacket(10, new SetSign("").Encode(), 1500);
            transport.ClearSent();

            engine.OnPacket(10, new VisualChunk(sha, 0, (uint)package.Length, package.AsSpan(0, VisualChunk.MaxChunkBytes).ToArray()).Encode(), 1550);
            for (int t = 0; t < 4; t++) engine.Tick(1600 + t * 50);
            Assert.Empty(transport.OfType(30, MessageType.VisualChunk));

            engine.OnPacket(30, new VisualRequest(sha).Encode(), 1800);
            Assert.Empty(transport.OfType(10, MessageType.VisualRequest));
        }

        [Fact]
        public void WalkerStateRoundTripsAndRelaysAcrossPrivateRoomAndDedicatedSession()
        {
            // 1. Wire round-trip (ativo e inativo)
            var active = new PlayerWalkerState(5, WalkerFlags.Active | WalkerFlags.Crouching | WalkerFlags.Running,
                new Vector3(123.5f, 4.25f, -987.25f), 275.4f, 3.8f);
            byte[] activeWire = active.Encode();
            Assert.Equal(19, activeWire.Length);
            PlayerWalkerState decoded = PlayerWalkerState.Decode(activeWire);
            Assert.Equal((ushort)5, decoded.PlayerId);
            Assert.True(decoded.IsActive);
            Assert.True(decoded.IsCrouching);
            Assert.True(decoded.IsRunning);
            Assert.Equal(123.5f, decoded.Position.X, 2);
            Assert.Equal(275.4f, decoded.YawDegrees, 1);
            Assert.Equal(3.8f, decoded.SpeedMs, 1);

            byte[] inactiveWire = new PlayerWalkerState(5, WalkerFlags.None, Vector3.Zero, 0f, 0f).Encode();
            Assert.Equal(4, inactiveWire.Length);
            Assert.False(PlayerWalkerState.Decode(inactiveWire).IsActive);

            // 2. Relé no PrivateRoomEngine (inclui reenvio para recém-chegado e limpeza ao sair a pé)
            var transport = new FakeHostTransport();
            using ServerIdentity identity = ServerIdentity.Create();
            var engine = new PrivateRoomEngine(transport, identity, new PrivateRoomConfig("Sala", "Mapa"), nowMs: 100);
            ushort id1 = JoinPeer(engine, transport, 10, "Host", "", new VehicleChoice("a.ini", "s.txt", 1), 110);
            JoinPeer(engine, transport, 20, "Amigo", "", new VehicleChoice("b.ini", "s.txt", 1), 120);

            transport.ClearSent();
            engine.OnPacket(10, new PlayerWalkerState(0, WalkerFlags.Active, new Vector3(10, 1, 20), 90f, 1.5f).Encode(), 200);
            PlayerWalkerState relayed = PlayerWalkerState.Decode(Assert.Single(transport.OfType(20, MessageType.WalkerState)));
            Assert.Equal(id1, relayed.PlayerId);
            Assert.True(relayed.IsActive);

            // Terceiro jogador entra depois e já recebe o pedestre ativo.
            transport.ClearSent();
            JoinPeer(engine, transport, 30, "Terceiro", "", new VehicleChoice("c.ini", "s.txt", 1), 250);
            Assert.Single(transport.OfType(30, MessageType.WalkerState));

            // 3. Relé no GameSession (mp-servidor dedicado)
            var harness = new Server.SessionHarness();
            int p1 = harness.Join("Um", vehicle: new VehicleChoice("a.ini", "s.txt", 1));
            int p2 = harness.Join("Dois", vehicle: new VehicleChoice("b.ini", "s.txt", 1));
            harness.Session.OnPacket(p1, new PlayerWalkerState(0, WalkerFlags.Active, new Vector3(5, 0, 8), 180f, 2.0f).Encode(), harness.Now);
            Assert.NotEmpty(harness.Transport.To(p2, MessageType.WalkerState));
            int p3 = harness.Join("Tres", vehicle: new VehicleChoice("c.ini", "s.txt", 1));
            Assert.NotEmpty(harness.Transport.To(p3, MessageType.WalkerState));
        }

        internal static ushort JoinPeer(PrivateRoomEngine engine, FakeHostTransport transport, int peerId, string name, string password, VehicleChoice vehicle, long nowMs)
        {
            Assert.Null(engine.AcceptConnection(peerId, new Hello(ProtocolLimits.Version, name).Encode(), nowMs));
            engine.OnPeerConnected(peerId);
            Challenge challenge = Challenge.Decode(transport.OfType(peerId, MessageType.Challenge).Last());
            var handshake = new JoinHandshake(name, CatalogDigest.CreatePrivateRoomDigest(), password, vehicle, nowMs, engine.PublicKey);
            byte[]? joinPacket = handshake.Receive(challenge.Encode());
            Assert.NotNull(joinPacket);
            engine.OnPacket(peerId, joinPacket!, nowMs + 10);
            Welcome welcome = Welcome.Decode(transport.OfType(peerId, MessageType.Welcome).Last());
            handshake.Receive(welcome.Encode());
            Assert.Equal(JoinState.Joined, handshake.State);
            return welcome.PlayerId;
        }

        static float[] IdentityMatrix() => new[]
        {
            1f, 0f, 0f, 0f,
            0f, 1f, 0f, 0f,
            0f, 0f, 1f, 0f,
            0f, 0f, 0f, 1f,
        };
    }
}
