using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Host
{
    /// <summary>Transporte mínimo exigido pelo <see cref="PrivateRoomEngine"/> (LiteNetLib no jogo ou falso nos testes).</summary>
    public interface IPrivateHostTransport
    {
        void Send(int peerId, byte[] packet, bool reliable);
        void Disconnect(int peerId, byte[]? reasonPacket);
        bool CanSendReliable(int peerId);
    }

    /// <summary>Configuração de uma sala privada P2P criada dentro do próprio jogo.</summary>
    public sealed record PrivateRoomConfig(
        string RoomName,
        string MapName,
        byte MaxPlayers = 8,
        string? Password = null,
        byte SnapshotRateHz = 20);

    /// <summary>
    /// Núcleo autoritativo e leve de uma sala privada P2P (2–16 jogadores) sem catálogo HTTP nem lista estática de mods.
    /// Fica em <c>Protocol</c> para ser compartilhado entre o mod e os testes sem referenciar <c>Server</c> (D11).
    /// Cuida do handshake v3, relé de snapshots a 20 Hz, relógio de semáforos e retransmissão sob demanda dos pacotes
    /// visuais LOD0 capturados em tempo real pelos jogadores.
    /// </summary>
    public sealed partial class PrivateRoomEngine
    {
        const long AuthTimeoutMs = 10_000;
        const long ClockIntervalMs = 1_000;
        const int SendChunkBytes = 8 * 1024;
        const int MaxChunksPerPeerPerTick = 2;

        sealed class Slot
        {
            public int PeerId;
            public ushort PlayerId;
            public string Name = "";
            public byte[] Nonce = Array.Empty<byte>();
            public long ConnectedAtMs;
            public bool Joined;
            public VehicleChoice Vehicle = new("default.ini", "default.txt", 1);
            public string Sign = "";
            public VehicleSnapshot? LatestSnapshot;
            public PlayerWalkerState? LatestWalker;
            public string? VisualShaHex;
            public byte[]? VisualShaBytes;
            public uint VisualTotalBytes;
            public SignOffer? SignPackage;
            public string? SignShaHex;
            public long LastChatRefillMs;
            public double ChatTokens = 5.0;
            public long LastRideRefillMs;
            public double RideTokens = RideTokenCapacity;
        }

        sealed class IncomingVisual
        {
            public int SourcePeerId;
            public byte[] ShaBytes = Array.Empty<byte>();
            public byte[] Buffer = Array.Empty<byte>();
            public uint NextOffset;
            public long LastActivityMs;
        }

        sealed class OutgoingStream
        {
            public int PeerId;
            public byte[] ShaBytes = Array.Empty<byte>();
            public byte[] Blob = Array.Empty<byte>();
            public uint Offset;
        }

        readonly IPrivateHostTransport _transport;
        readonly ServerIdentity _identity;
        readonly PrivateRoomConfig _config;
        readonly byte[]? _passwordKey;
        readonly long _snapshotIntervalMs;
        readonly Dictionary<int, Slot> _slots = new();
        readonly RideBook _rides = new();
        readonly Dictionary<string, byte[]> _visualBlobs = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, IncomingVisual> _incomingVisuals = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, HashSet<int>> _waitingForVisual = new(StringComparer.OrdinalIgnoreCase);
        readonly List<OutgoingStream> _outgoingStreams = new();
        readonly long _startedMs;
        ushort _nextPlayerId = 1;
        long _lastSnapshotBroadcastMs;
        long _lastClockBroadcastMs;

        public PrivateRoomEngine(IPrivateHostTransport transport, ServerIdentity identity, PrivateRoomConfig config, long nowMs)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _identity = identity ?? throw new ArgumentNullException(nameof(identity));
            _config = config ?? throw new ArgumentNullException(nameof(config));
            if (string.IsNullOrWhiteSpace(config.RoomName)) throw new ArgumentException("room name required", nameof(config));
            if (string.IsNullOrWhiteSpace(config.MapName)) throw new ArgumentException("map name required", nameof(config));

            byte maxPlayers = (byte)Math.Clamp((int)config.MaxPlayers, 2, 16);
            byte rateHz = (byte)Math.Clamp((int)config.SnapshotRateHz, 5, 30);
            _config = config with { MaxPlayers = maxPlayers, SnapshotRateHz = rateHz };
            _passwordKey = string.IsNullOrEmpty(config.Password) ? null : PasswordProof.DeriveKey(config.Password);
            _snapshotIntervalMs = Math.Max(20, 1000 / rateHz);
            _startedMs = nowMs;
            _lastSnapshotBroadcastMs = nowMs;
            _lastClockBroadcastMs = nowMs;
        }

        public PrivateRoomConfig Config => _config;
        public byte[] PublicKey => _identity.PublicKey.ToArray();
        public int JoinedCount => _slots.Values.Count(s => s.Joined);
        public int CachedVisualCount => _visualBlobs.Count;

        /// <summary>Responde a uma consulta sem conexão (<see cref="InfoRequest"/>) com o sentinela de sala privada P2P.</summary>
        public byte[]? HandleUnconnectedInfo(ReadOnlySpan<byte> packet)
        {
            if (MessageCodec.PeekType(packet) != MessageType.InfoRequest) return null;
            InfoRequest request;
            try
            {
                request = InfoRequest.Decode(packet);
            }
            catch (MalformedPacketException)
            {
                return null;
            }

            byte[] digest = CatalogDigest.CreatePrivateRoomDigest();
            byte[] signature = _identity.SignInfo(request.Token, ProtocolLimits.Version, digest);
            return new InfoResponse(
                request.Token,
                ProtocolLimits.Version,
                TruncateUtf8(_config.RoomName, ProtocolLimits.MaxServerTextBytes),
                TruncateUtf8(_config.MapName, ProtocolLimits.MaxServerTextBytes),
                (byte)Math.Min(255, JoinedCount),
                _config.MaxPlayers,
                _passwordKey != null,
                digest,
                _identity.PublicKey.ToArray(),
                signature).Encode();
        }

        /// <summary>
        /// Valida o <see cref="Hello"/> de uma nova conexão; devolve null se aceito (enviando o <see cref="Challenge"/>),
        /// ou o pacote <see cref="Rejected"/> caso deva recusar a conexão imediatamente.
        /// </summary>
        public byte[]? AcceptConnection(int peerId, ReadOnlySpan<byte> helloData, long nowMs)
        {
            Hello hello;
            try
            {
                hello = Hello.Decode(helloData);
            }
            catch (MalformedPacketException)
            {
                return new Rejected(RejectReason.MalformedHello).Encode();
            }

            if (hello.ProtocolVersion != ProtocolLimits.Version)
                return new Rejected(RejectReason.ProtocolMismatch).Encode();
            string? normalized = TextRules.NormalizePlayerName(hello.PlayerName);
            if (normalized == null)
                return new Rejected(RejectReason.InvalidName).Encode();
            if (_slots.Count >= _config.MaxPlayers)
                return new Rejected(RejectReason.ServerFull).Encode();

            byte[] nonce = RandomNumberGenerator.GetBytes(ProtocolLimits.NonceBytes);
            var slot = new Slot
            {
                PeerId = peerId,
                Name = normalized,
                Nonce = nonce,
                ConnectedAtMs = nowMs,
            };
            _slots[peerId] = slot;
            return null;
        }

        /// <summary>Envia o <see cref="Challenge"/> assinado assim que o peer é aceito no transporte.</summary>
        public void OnPeerConnected(int peerId)
        {
            if (!_slots.TryGetValue(peerId, out Slot? slot)) return;
            byte[] digest = CatalogDigest.CreatePrivateRoomDigest();
            byte[] signature = _identity.SignChallenge(ProtocolLimits.Version, slot.Nonce, digest);
            var challenge = new Challenge(slot.Nonce, _passwordKey != null, digest, _identity.PublicKey.ToArray(), signature);
            _transport.Send(peerId, challenge.Encode(), reliable: true);
        }

        public void OnPeerDisconnected(int peerId)
        {
            if (!_slots.Remove(peerId, out Slot? slot)) return;
            RemoveStreamsForPeer(peerId);
            if (slot.Joined)
            {
                AnnounceRideEnds(_rides.RemovePlayer(slot.PlayerId));
                BroadcastExcept(peerId, new PlayerLeft(slot.PlayerId).Encode(), reliable: true);
            }
            PruneUnusedVisuals();
        }

        public void OnPacket(int peerId, ReadOnlySpan<byte> packet, long nowMs)
        {
            if (!_slots.TryGetValue(peerId, out Slot? slot)) return;
            MessageType? type = MessageCodec.PeekType(packet);
            if (type == null) return;

            try
            {
                if (!slot.Joined)
                {
                    if (type == MessageType.Join) HandleJoin(slot, Join.Decode(packet), nowMs);
                    return;
                }

                switch (type.Value)
                {
                    case MessageType.Snapshot:
                        HandleSnapshot(slot, VehicleSnapshot.Decode(packet));
                        break;
                    case MessageType.ChangeVehicle:
                        HandleChangeVehicle(slot, ChangeVehicle.Decode(packet));
                        break;
                    case MessageType.SetSign:
                        HandleSetSign(slot, SetSign.Decode(packet), nowMs);
                        break;
                    case MessageType.VisualOffer:
                        HandleVisualOffer(slot, VisualOffer.Decode(packet));
                        break;
                    case MessageType.SignOffer:
                        HandleSignOffer(slot, SignOffer.Decode(packet));
                        break;
                    case MessageType.VisualRequest:
                        HandleVisualRequest(slot, VisualRequest.Decode(packet), nowMs);
                        break;
                    case MessageType.VisualChunk:
                        HandleVisualChunk(slot, VisualChunk.Decode(packet), nowMs);
                        break;
                    case MessageType.WalkerState:
                        HandleWalkerState(slot, PlayerWalkerState.Decode(packet));
                        break;
                    case MessageType.ChatSend:
                        HandleChat(slot, ChatSend.Decode(packet), nowMs);
                        break;
                    case MessageType.VehicleLayout:
                    case MessageType.RideRequest:
                    case MessageType.RideLeave:
                    case MessageType.RideOptions:
                    case MessageType.RideEject:
                        if (TakeToken(ref slot.RideTokens, ref slot.LastRideRefillMs, nowMs, RideTokenCapacity, RideTokensPerSecond))
                            DispatchRide(slot, type.Value, packet);
                        break;
                }
            }
            catch (MalformedPacketException)
            {
            }
        }

        /// <summary>Expulsa um jogador conectado pelo <see cref="PlayerDescriptor.PlayerId"/>.</summary>
        public bool Kick(ushort playerId)
        {
            Slot? target = _slots.Values.FirstOrDefault(s => s.Joined && s.PlayerId == playerId);
            if (target == null) return false;
            string kickedName = target.Name;
            _transport.Disconnect(target.PeerId, new Rejected(RejectReason.Kicked).Encode());
            OnPeerDisconnected(target.PeerId);
            BroadcastAll(new ChatMessage(0, ChatKind.System, "", $"{kickedName} foi expulso da sala.").Encode(), reliable: true);
            return true;
        }

        /// <summary>Avança o relógio da sala: expira autenticações, envia snapshots a 20 Hz, relógio e blocos visuais.</summary>
        public void Tick(long nowMs)
        {
            // 1. Expira handshakes pendentes
            var timedOut = new List<int>();
            foreach (Slot s in _slots.Values)
            {
                if (!s.Joined && nowMs - s.ConnectedAtMs >= AuthTimeoutMs)
                    timedOut.Add(s.PeerId);
            }
            foreach (int peerId in timedOut)
            {
                _transport.Disconnect(peerId, new Rejected(RejectReason.AuthTimeout).Encode());
                _slots.Remove(peerId);
            }

            // 2. Relógio de semáforos a 1 Hz
            if (nowMs - _lastClockBroadcastMs >= ClockIntervalMs)
            {
                _lastClockBroadcastMs = nowMs;
                byte[] clockPacket = new ServerClock((uint)Math.Max(0, nowMs - _startedMs)).Encode();
                foreach (Slot s in _slots.Values)
                    if (s.Joined) _transport.Send(s.PeerId, clockPacket, reliable: false);
            }

            // 3. Snapshots a 20 Hz
            if (nowMs - _lastSnapshotBroadcastMs >= _snapshotIntervalMs)
            {
                _lastSnapshotBroadcastMs = nowMs;
                BroadcastSnapshots();
            }

            // 4. Bomba de blocos visuais P2P com controle de fila por peer
            PumpOutgoingVisuals();
        }

        /// <summary>Encerra a sala avisando todos os amigos conectados e libera visuais em memória.</summary>
        public void Shutdown()
        {
            byte[] shutdown = new Rejected(RejectReason.ServerShutdown).Encode();
            foreach (int peerId in _slots.Keys.ToList())
                _transport.Disconnect(peerId, shutdown);
            _slots.Clear();
            _visualBlobs.Clear();
            _incomingVisuals.Clear();
            _waitingForVisual.Clear();
            _outgoingStreams.Clear();
        }

        void HandleJoin(Slot slot, Join join, long nowMs)
        {
            if (_passwordKey != null)
            {
                if (join.Proof.Length != ProtocolLimits.ProofBytes || !PasswordProof.Verify(_passwordKey, slot.Nonce, join.Proof))
                {
                    RejectAndRemove(slot.PeerId, RejectReason.WrongPassword);
                    return;
                }
            }

            if (!IsValidVehicle(join.Vehicle))
            {
                RejectAndRemove(slot.PeerId, RejectReason.InvalidVehicle);
                return;
            }

            slot.PlayerId = _nextPlayerId++;
            if (_nextPlayerId == 0) _nextPlayerId = 1;
            slot.Vehicle = join.Vehicle;
            slot.Joined = true;

            var existing = _slots.Values
                .Where(s => s.Joined && s.PeerId != slot.PeerId)
                .Select(s => new PlayerDescriptor(s.PlayerId, s.Name, s.Vehicle, s.Sign))
                .ToList();

            _transport.Send(slot.PeerId, new Welcome(slot.PlayerId, _config.SnapshotRateHz, existing).Encode(), reliable: true);
            _transport.Send(slot.PeerId, new ServerClock((uint)Math.Max(0, nowMs - _startedMs)).Encode(), reliable: false);

            var joined = new PlayerJoined(new PlayerDescriptor(slot.PlayerId, slot.Name, slot.Vehicle, slot.Sign)).Encode();
            BroadcastExcept(slot.PeerId, joined, reliable: true);

            // Reenvia ofertas visuais já conhecidas e jogadores a pé ativos para o recém-chegado.
            foreach (Slot other in _slots.Values)
            {
                if (!other.Joined || other.PeerId == slot.PeerId) continue;
                if (other.VisualShaBytes != null)
                    _transport.Send(slot.PeerId, new VisualOffer(other.PlayerId, other.VisualShaBytes, other.VisualTotalBytes).Encode(), reliable: true);
                if (other.SignPackage != null)
                    _transport.Send(slot.PeerId, other.SignPackage.Encode(), reliable: true);
                if (other.LatestWalker is { IsActive: true } walker)
                    _transport.Send(slot.PeerId, walker.Encode(), reliable: true);
            }
            SendRidesTo(slot);
        }

        void HandleSnapshot(Slot slot, VehicleSnapshot snapshot)
        {
            VehicleSnapshot? sanitized = SnapshotRules.Sanitize(snapshot, slot.Vehicle.SectionCount);
            if (sanitized == null) return;
            if (slot.LatestSnapshot != null && !SnapshotRules.IsNewer(sanitized.Sequence, slot.LatestSnapshot.Sequence)) return;
            slot.LatestSnapshot = sanitized;
        }

        void HandleChangeVehicle(Slot slot, ChangeVehicle change)
        {
            if (!IsValidVehicle(change.Vehicle)) return;
            // Ônibus de 1 seção anunciam exatamente o mesmo VehicleChoice logo após o spawn; ignorar evita destruir o fantoche e descartar o visual P2P.
            if (slot.Vehicle == change.Vehicle) return;
            bool vehicleChanged = !string.Equals(slot.Vehicle.VehicleId, change.Vehicle.VehicleId, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(slot.Vehicle.Skin, change.Vehicle.Skin, StringComparison.OrdinalIgnoreCase);
            slot.Vehicle = change.Vehicle;
            slot.LatestSnapshot = null;
            AnnounceRideEnds(_rides.VehicleChanged(slot.PlayerId));
            if (vehicleChanged)
            {
                slot.VisualShaHex = null;
                slot.VisualShaBytes = null;
                slot.VisualTotalBytes = 0;
                if (slot.LatestWalker is { IsActive: true })
                {
                    slot.LatestWalker = null;
                    BroadcastExcept(slot.PeerId, new PlayerWalkerState(slot.PlayerId, WalkerFlags.None, System.Numerics.Vector3.Zero, 0f, 0f).Encode(), reliable: true);
                }
                PruneUnusedVisuals();
            }
            BroadcastExcept(slot.PeerId, new VehicleChanged(slot.PlayerId, slot.Vehicle).Encode(), reliable: true);
        }

        void HandleSetSign(Slot slot, SetSign sign, long nowMs)
        {
            if (!TextRules.IsValidSign(sign.Text)) return;
            slot.Sign = sign.Text;
            if (slot.SignPackage != null && !string.Equals(slot.SignPackage.Sign, slot.Sign, StringComparison.OrdinalIgnoreCase))
                WithdrawSignPackage(slot, nowMs);
            BroadcastExcept(slot.PeerId, new SignChanged(slot.PlayerId, slot.Sign).Encode(), reliable: true);
        }

        void HandleWalkerState(Slot slot, PlayerWalkerState walker)
        {
            if (walker.IsActive && !walker.IsValidPosition()) return;
            PlayerWalkerState stamped = walker with { PlayerId = slot.PlayerId };
            slot.LatestWalker = stamped.IsActive ? stamped : null;
            BroadcastExcept(slot.PeerId, stamped.Encode(), reliable: !stamped.IsActive);
        }

        void HandleChat(Slot slot, ChatSend send, long nowMs)
        {
            if (!TakeToken(ref slot.ChatTokens, ref slot.LastChatRefillMs, nowMs, capacity: 5.0, perSecond: 1.0)) return;

            string? text = TextRules.NormalizeChatMessage(send.Text);
            if (text == null) return;
            BroadcastAll(new ChatMessage(slot.PlayerId, ChatKind.Player, slot.Name, text).Encode(), reliable: true);
        }

        static bool TakeToken(ref double tokens, ref long lastRefillMs, long nowMs, double capacity, double perSecond)
        {
            if (lastRefillMs > 0 && nowMs > lastRefillMs)
                tokens = Math.Min(capacity, tokens + (nowMs - lastRefillMs) / 1000.0 * perSecond);
            lastRefillMs = nowMs;
            if (tokens < 1.0) return false;
            tokens -= 1.0;
            return true;
        }

        void BroadcastAll(byte[] packet, bool reliable)
        {
            foreach (Slot s in _slots.Values)
                if (s.Joined) _transport.Send(s.PeerId, packet, reliable);
        }

        void HandleVisualOffer(Slot slot, VisualOffer offer)
        {
            if (offer.TotalBytes == 0 || offer.TotalBytes > VisualChunk.MaxTotalBytes) return;
            string hex = Convert.ToHexString(offer.VisualSha256).ToLowerInvariant();
            slot.VisualShaHex = hex;
            slot.VisualShaBytes = (byte[])offer.VisualSha256.Clone();
            slot.VisualTotalBytes = offer.TotalBytes;
            PruneUnusedVisuals();

            byte[] announced = new VisualOffer(slot.PlayerId, slot.VisualShaBytes, offer.TotalBytes).Encode();
            BroadcastExcept(slot.PeerId, announced, reliable: true);
        }

        void HandleSignOffer(Slot slot, SignOffer offer)
        {
            slot.SignPackage = offer with { PlayerId = slot.PlayerId, PackageSha256 = (byte[])offer.PackageSha256.Clone() };
            slot.SignShaHex = Convert.ToHexString(offer.PackageSha256).ToLowerInvariant();
            PruneUnusedVisuals();
            BroadcastExcept(slot.PeerId, slot.SignPackage.Encode(), reliable: true);
        }

        // O cliente para de servir o pacote antigo ao trocar de letreiro; quem já esperava por ele passa para outro
        // jogador que ofereça o mesmo pacote.
        void WithdrawSignPackage(Slot slot, long nowMs)
        {
            string hex = slot.SignShaHex!;
            slot.SignPackage = null;
            slot.SignShaHex = null;
            if (_incomingVisuals.TryGetValue(hex, out IncomingVisual? incoming) && incoming.SourcePeerId == slot.PeerId)
            {
                _incomingVisuals.Remove(hex);
                if (_waitingForVisual.ContainsKey(hex) && FindVisualOwner(hex, exceptPeerId: slot.PeerId) is { } other)
                    StartIncomingVisual(hex, incoming.ShaBytes, other, nowMs);
            }
            PruneUnusedVisuals();
        }

        Slot? FindVisualOwner(string hex, int exceptPeerId) =>
            _slots.Values.FirstOrDefault(s => s.Joined && s.PeerId != exceptPeerId && OfferedBytes(s, hex) > 0);

        void StartIncomingVisual(string hex, byte[] shaBytes, Slot owner, long nowMs)
        {
            _incomingVisuals[hex] = new IncomingVisual
            {
                SourcePeerId = owner.PeerId,
                ShaBytes = (byte[])shaBytes.Clone(),
                Buffer = new byte[OfferedBytes(owner, hex)],
                NextOffset = 0,
                LastActivityMs = nowMs,
            };
            _transport.Send(owner.PeerId, new VisualRequest(shaBytes).Encode(), reliable: true);
        }

        static uint OfferedBytes(Slot slot, string hex)
        {
            if (string.Equals(slot.VisualShaHex, hex, StringComparison.OrdinalIgnoreCase)) return slot.VisualTotalBytes;
            if (string.Equals(slot.SignShaHex, hex, StringComparison.OrdinalIgnoreCase)) return slot.SignPackage!.TotalBytes;
            return 0;
        }

        void HandleVisualRequest(Slot requester, VisualRequest request, long nowMs)
        {
            string hex = Convert.ToHexString(request.VisualSha256).ToLowerInvariant();
            if (_visualBlobs.TryGetValue(hex, out byte[]? blob))
            {
                EnqueueStream(requester.PeerId, request.VisualSha256, blob);
                return;
            }

            // Encontra um jogador que anunciou este visual e pede a ele uma única vez.
            Slot? owner = FindVisualOwner(hex, exceptPeerId: requester.PeerId);
            if (owner == null) return;

            if (!_waitingForVisual.TryGetValue(hex, out HashSet<int>? waiters))
            {
                waiters = new HashSet<int>();
                _waitingForVisual[hex] = waiters;
            }
            waiters.Add(requester.PeerId);

            if (!_incomingVisuals.ContainsKey(hex)) StartIncomingVisual(hex, request.VisualSha256, owner, nowMs);
        }

        void HandleVisualChunk(Slot sender, VisualChunk chunk, long nowMs)
        {
            string hex = Convert.ToHexString(chunk.VisualSha256).ToLowerInvariant();
            if (!_incomingVisuals.TryGetValue(hex, out IncomingVisual? incoming)) return;
            if (incoming.SourcePeerId != sender.PeerId) return;
            if (chunk.TotalBytes != incoming.Buffer.Length || chunk.Offset != incoming.NextOffset)
            {
                _incomingVisuals.Remove(hex);
                return;
            }

            Buffer.BlockCopy(chunk.Data, 0, incoming.Buffer, (int)chunk.Offset, chunk.Data.Length);
            incoming.NextOffset += (uint)chunk.Data.Length;
            incoming.LastActivityMs = nowMs;

            if (incoming.NextOffset < incoming.Buffer.Length) return;

            _incomingVisuals.Remove(hex);
            byte[] actualSha = SHA256.HashData(incoming.Buffer);
            if (!CryptographicOperations.FixedTimeEquals(actualSha, incoming.ShaBytes)) return;

            _visualBlobs[hex] = incoming.Buffer;
            if (_waitingForVisual.Remove(hex, out HashSet<int>? waiters))
            {
                foreach (int peerId in waiters)
                {
                    if (_slots.ContainsKey(peerId))
                        EnqueueStream(peerId, incoming.ShaBytes, incoming.Buffer);
                }
            }
        }

        void EnqueueStream(int peerId, byte[] shaBytes, byte[] blob)
        {
            if (_outgoingStreams.Any(s => s.PeerId == peerId && s.ShaBytes.AsSpan().SequenceEqual(shaBytes))) return;
            _outgoingStreams.Add(new OutgoingStream
            {
                PeerId = peerId,
                ShaBytes = (byte[])shaBytes.Clone(),
                Blob = blob,
                Offset = 0,
            });
        }

        void PumpOutgoingVisuals()
        {
            for (int i = _outgoingStreams.Count - 1; i >= 0; i--)
            {
                OutgoingStream stream = _outgoingStreams[i];
                if (!_slots.ContainsKey(stream.PeerId))
                {
                    _outgoingStreams.RemoveAt(i);
                    continue;
                }

                int sent = 0;
                while (sent < MaxChunksPerPeerPerTick && stream.Offset < stream.Blob.Length && _transport.CanSendReliable(stream.PeerId))
                {
                    int len = (int)Math.Min(SendChunkBytes, stream.Blob.Length - stream.Offset);
                    var slice = new byte[len];
                    Buffer.BlockCopy(stream.Blob, (int)stream.Offset, slice, 0, len);
                    _transport.Send(stream.PeerId, new VisualChunk(stream.ShaBytes, stream.Offset, (uint)stream.Blob.Length, slice).Encode(), reliable: true);
                    stream.Offset += (uint)len;
                    sent++;
                }

                if (stream.Offset >= stream.Blob.Length)
                    _outgoingStreams.RemoveAt(i);
            }
        }

        void BroadcastSnapshots()
        {
            var joined = _slots.Values.Where(s => s.Joined).ToList();
            if (joined.Count < 2) return;

            foreach (Slot receiver in joined)
            {
                var batch = new List<RelayedSnapshot>();
                int bytes = SnapshotBatch.HeaderBytes;
                foreach (Slot other in joined)
                {
                    if (other.PeerId == receiver.PeerId || other.LatestSnapshot == null) continue;
                    var item = new RelayedSnapshot(other.PlayerId, other.LatestSnapshot);
                    if (batch.Count > 0 && bytes + item.WireBytes > ProtocolLimits.MaxBatchBytes)
                    {
                        _transport.Send(receiver.PeerId, SnapshotBatch.Encode(batch), reliable: false);
                        batch.Clear();
                        bytes = SnapshotBatch.HeaderBytes;
                    }
                    batch.Add(item);
                    bytes += item.WireBytes;
                }
                if (batch.Count > 0)
                    _transport.Send(receiver.PeerId, SnapshotBatch.Encode(batch), reliable: false);
            }
        }

        void PruneUnusedVisuals()
        {
            var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Slot s in _slots.Values)
            {
                if (!s.Joined) continue;
                if (s.VisualShaHex != null) active.Add(s.VisualShaHex);
                if (s.SignShaHex != null) active.Add(s.SignShaHex);
            }
            foreach (string key in _visualBlobs.Keys.Where(k => !active.Contains(k)).ToList())
                _visualBlobs.Remove(key);
            foreach (string key in _incomingVisuals.Keys.Where(k => !active.Contains(k)).ToList())
                _incomingVisuals.Remove(key);
            foreach (string key in _waitingForVisual.Keys.Where(k => !active.Contains(k)).ToList())
                _waitingForVisual.Remove(key);
        }

        void RemoveStreamsForPeer(int peerId)
        {
            _outgoingStreams.RemoveAll(s => s.PeerId == peerId);
            foreach (HashSet<int> waiters in _waitingForVisual.Values) waiters.Remove(peerId);
            foreach (string key in _incomingVisuals.Where(kv => kv.Value.SourcePeerId == peerId).Select(kv => kv.Key).ToList())
                _incomingVisuals.Remove(key);
        }

        void RejectAndRemove(int peerId, RejectReason reason)
        {
            _transport.Disconnect(peerId, new Rejected(reason).Encode());
            _slots.Remove(peerId);
        }

        void BroadcastExcept(int excludePeerId, byte[] packet, bool reliable)
        {
            foreach (Slot s in _slots.Values)
            {
                if (s.Joined && s.PeerId != excludePeerId)
                    _transport.Send(s.PeerId, packet, reliable);
            }
        }

        static bool IsValidVehicle(VehicleChoice v) =>
            TextRules.IsValidIdentifier(v.VehicleId)
            && TextRules.IsValidIdentifier(v.Skin)
            && v.SectionCount >= 1
            && v.SectionCount <= ProtocolLimits.MaxSections;

        static string TruncateUtf8(string text, int maxBytes)
        {
            string trimmed = text.Trim();
            while (trimmed.Length > 0 && System.Text.Encoding.UTF8.GetByteCount(trimmed) > maxBytes)
                trimmed = trimmed.Substring(0, trimmed.Length - 1);
            return trimmed;
        }
    }
}
