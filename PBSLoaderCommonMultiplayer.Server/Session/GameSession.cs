using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Security;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using PBSLoaderCommonMultiplayer.Protocol.Wire;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Logging;
using PBSLoaderCommonMultiplayer.Server.Traffic;

namespace PBSLoaderCommonMultiplayer.Server.Session
{
    internal readonly record struct ConnectionDecision(bool Accepted, string Name, RejectReason Reason)
    {
        public static ConnectionDecision Accept(string name) => new(true, name, 0);

        public static ConnectionDecision Reject(RejectReason reason) => new(false, "", reason);
    }

    /// <summary>
    /// Toda a lógica do relé numa thread só: quem está dentro, o que cada um pode mandar e o que cada um recebe.
    /// </summary>
    internal sealed partial class GameSession
    {
        internal const int SnapshotRateHz = 20;
        internal const int JoinDeadlineMs = 5000;
        const int PruneEveryMs = 60_000;
        const int AddressTableLimit = 10_000;
        const long TrafficStepIntervalMs = 50;
        const long TrafficBroadcastIntervalMs = 250;
        const long ClockBroadcastIntervalMs = 5_000;

        readonly ServerConfig _config;
        readonly ISessionTransport _transport;
        readonly ISessionLog _log;
        readonly Func<DateTime> _utcNow;
        readonly byte[] _passwordKey;
        readonly ServerIdentity _identity;
        readonly bool _ownsIdentity;

        readonly Dictionary<int, PlayerSlot> _slots = new();
        readonly RideBook _rides = new();
        readonly Dictionary<IPAddress, TokenBucket> _connectAttempts = new();
        readonly Dictionary<IPAddress, TokenBucket> _infoRequests = new();
        readonly TokenBucket _infoGlobal;
        readonly TokenBucket _rejectionLog;
        ushort _nextPlayerId = 1;
        long _nextPruneMs;
        long _lastTrafficStepMs;
        long _nextTrafficBroadcastMs;
        long _nextClockBroadcastMs;
        bool _shutdown;

        public GameSession(ServerConfig config, ISessionTransport transport, ISessionLog log, Func<DateTime> utcNow, long nowMs,
            ServerIdentity? identity = null)
        {
            _config = config;
            _transport = transport;
            _log = log;
            _utcNow = utcNow;
            _passwordKey = config.PasswordRequired ? PasswordProof.DeriveKey(config.Password) : Array.Empty<byte>();
            _ownsIdentity = identity == null;
            _identity = identity ?? ServerIdentity.Create();
            _infoGlobal = new TokenBucket(200, 200, nowMs);
            _rejectionLog = new TokenBucket(10, 10, nowMs);
            _nextPruneMs = nowMs + PruneEveryMs;
        }

        public ServerIdentity Identity => _identity;

        public SessionStats Stats { get; } = new();

        /// <summary>Hash do catálogo servido agora, anunciado na consulta e no desafio; null sem conteúdo.</summary>
        public Func<byte[]?> CatalogDigest { get; set; } = () => null;

        /// <summary>Simulador opcional de tráfego AI em trilhos 1D; quando presente, envia lotes a 4 Hz por raio.</summary>
        public TrafficSimulator? Traffic { get; set; }

        public int JoinedCount => _slots.Values.Count(s => s.State == SlotState.Joined);

        public int SlotCount => _slots.Count;

        public ConnectionDecision EvaluateConnection(IPAddress address, ReadOnlySpan<byte> data, long nowMs)
        {
            ConnectionDecision decision = Decide(AddressGrouping.KeyOf(address), data, nowMs);
            if (!decision.Accepted)
            {
                Stats.ConnectionsRejected++;
                if (_rejectionLog.TryTake(nowMs))
                    Log("rejected", address: address, reason: decision.Reason.ToString());
            }
            return decision;
        }

        ConnectionDecision Decide(IPAddress addressKey, ReadOnlySpan<byte> data, long nowMs)
        {
            if (!Bucket(_connectAttempts, addressKey, Math.Max(5, _config.MaxPerAddress), 0.5, nowMs).TryTake(nowMs))
                return ConnectionDecision.Reject(RejectReason.TooManyFromAddress);

            Hello hello;
            try
            {
                hello = Hello.Decode(data);
            }
            catch (MalformedPacketException)
            {
                return ConnectionDecision.Reject(RejectReason.MalformedHello);
            }

            if (hello.ProtocolVersion != ProtocolLimits.Version) return ConnectionDecision.Reject(RejectReason.ProtocolMismatch);
            string? name = TextRules.NormalizePlayerName(hello.PlayerName);
            if (name == null) return ConnectionDecision.Reject(RejectReason.InvalidName);
            if (_slots.Values.Count(s => s.AddressKey.Equals(addressKey)) >= _config.MaxPerAddress)
                return ConnectionDecision.Reject(RejectReason.TooManyFromAddress);
            if (_slots.Count >= _config.MaxPlayers) return ConnectionDecision.Reject(RejectReason.ServerFull);
            return ConnectionDecision.Accept(name);
        }

        public void OnConnected(int peerId, IPAddress address, string name, long nowMs)
        {
            var slot = new PlayerSlot(peerId, address, UniqueName(name), PasswordProof.CreateNonce(), nowMs);
            _slots[peerId] = slot;
            byte[]? digest = CatalogDigest();
            byte[] signature = _identity.SignChallenge(ProtocolLimits.Version, slot.Nonce, digest);
            _transport.Send(peerId, new Challenge(slot.Nonce, _config.PasswordRequired, digest, _identity.PublicKey, signature).Encode(),
                Delivery.ReliableOrdered);
        }

        public void OnDisconnected(int peerId)
        {
            if (!_slots.TryGetValue(peerId, out PlayerSlot? slot)) return;
            Remove(slot);
            if (slot.State == SlotState.Joined) Log("left", slot);
        }

        /// <summary>Tira o jogador com um código de motivo; o evento de desconexão que vem depois não acha mais o slot.</summary>
        public bool Kick(int peerId, RejectReason reason)
        {
            if (!_slots.TryGetValue(peerId, out PlayerSlot? slot)) return false;
            Stats.Kicked++;
            Log("kicked", slot, reason: reason.ToString());
            _transport.Disconnect(peerId, new Rejected(reason).Encode());
            Remove(slot);
            return true;
        }

        public void Shutdown()
        {
            _shutdown = true;
            foreach (PlayerSlot slot in _slots.Values.ToList())
            {
                _transport.Disconnect(slot.PeerId, new Rejected(RejectReason.ServerShutdown).Encode());
                if (slot.State == SlotState.Joined) Log("left", slot, reason: RejectReason.ServerShutdown.ToString());
            }
            _slots.Clear();
            if (_ownsIdentity) _identity.Dispose();
        }

        void Remove(PlayerSlot slot)
        {
            _slots.Remove(slot.PeerId);
            if (slot.State != SlotState.Joined) return;
            foreach (PlayerSlot other in _slots.Values) other.Relays.Remove(slot.PlayerId);
            AnnounceRideEnds(_rides.RemovePlayer(slot.PlayerId), actor: slot);
            Broadcast(new PlayerLeft(slot.PlayerId).Encode(), except: slot);
        }

        /// <summary>Dois jogadores com o mesmo nome confundem quem vê; o segundo vira "Nome (2)".</summary>
        string UniqueName(string name)
        {
            bool Taken(string candidate) => _slots.Values.Any(s => string.Equals(s.Name, candidate, StringComparison.OrdinalIgnoreCase));
            if (!Taken(name)) return name;
            for (int n = 2; ; n++)
            {
                string suffix = $" ({n})";
                int cut = Math.Min(name.Length, ProtocolLimits.MaxNameChars - suffix.Length);
                if (cut > 0 && cut < name.Length && char.IsHighSurrogate(name[cut - 1])) cut--;
                string candidate = name.Substring(0, cut) + suffix;
                if (!Taken(candidate)) return candidate;
            }
        }

        /// <summary>Próximo id a tentar; os testes usam para chegar à volta do contador sem 65 mil entradas.</summary>
        internal ushort NextPlayerId
        {
            set => _nextPlayerId = value == 0 ? (ushort)1 : value;
        }

        /// <summary>
        /// Só quem entra recebe id, então conexões que nunca entram não
        /// gastam ids, e o servidor não esgota os 65 535 numa sessão longa.
        /// </summary>
        ushort AllocatePlayerId()
        {
            while (true)
            {
                ushort candidate = _nextPlayerId;
                _nextPlayerId = _nextPlayerId == ushort.MaxValue ? (ushort)1 : (ushort)(_nextPlayerId + 1);
                if (!_slots.Values.Any(s => s.State == SlotState.Joined && s.PlayerId == candidate)) return candidate;
            }
        }

        public void OnPacket(int peerId, ReadOnlySpan<byte> packet, long nowMs)
        {
            if (!_slots.TryGetValue(peerId, out PlayerSlot? slot)) return;
            try
            {
                Dispatch(slot, packet, nowMs);
            }
            catch (MalformedPacketException)
            {
                Fault(slot, nowMs, invalid: true);
            }
        }

        void Dispatch(PlayerSlot slot, ReadOnlySpan<byte> packet, long nowMs)
        {
            MessageType? type = MessageCodec.PeekType(packet);
            if (slot.State == SlotState.Pending)
            {
                if (type == MessageType.Join) HandleJoin(slot, Join.Decode(packet), nowMs);
                else Fault(slot, nowMs, invalid: true);
                return;
            }

            switch (type)
            {
                case MessageType.Snapshot:
                    if (slot.SnapshotBucket.TryTake(nowMs)) HandleSnapshot(slot, VehicleSnapshot.Decode(packet), nowMs);
                    else Fault(slot, nowMs, invalid: false);
                    break;
                case MessageType.ChangeVehicle:
                    if (slot.ControlBucket.TryTake(nowMs)) HandleChangeVehicle(slot, ChangeVehicle.Decode(packet), nowMs);
                    else Fault(slot, nowMs, invalid: false);
                    break;
                case MessageType.SetSign:
                    if (slot.ControlBucket.TryTake(nowMs)) HandleSetSign(slot, SetSign.Decode(packet), nowMs);
                    else Fault(slot, nowMs, invalid: false);
                    break;
                case MessageType.WalkerState:
                    if (slot.WalkerBucket.TryTake(nowMs)) HandleWalkerState(slot, PlayerWalkerState.Decode(packet), nowMs);
                    else Fault(slot, nowMs, invalid: false);
                    break;
                case MessageType.ChatSend:
                    HandleChat(slot, ChatSend.Decode(packet), nowMs);
                    break;
                case MessageType.VehicleLayout:
                case MessageType.RideRequest:
                case MessageType.RideLeave:
                case MessageType.RideOptions:
                case MessageType.RideEject:
                    if (slot.ControlBucket.TryTake(nowMs)) DispatchRide(slot, type.Value, packet);
                    else Fault(slot, nowMs, invalid: false);
                    break;
                default:
                    Fault(slot, nowMs, invalid: true);
                    break;
            }
        }

        void HandleJoin(PlayerSlot slot, Join join, long nowMs)
        {
            if (_config.PasswordRequired && !PasswordProof.Verify(_passwordKey, slot.Nonce, join.Proof))
            {
                Kick(slot.PeerId, RejectReason.WrongPassword);
                return;
            }
            if (!PlayerRules.IsValidVehicle(join.Vehicle))
            {
                Kick(slot.PeerId, RejectReason.InvalidVehicle);
                return;
            }

            slot.PlayerId = AllocatePlayerId();
            slot.Vehicle = join.Vehicle;
            slot.State = SlotState.Joined;
            List<PlayerDescriptor> others = Joined().Where(s => s != slot).Select(s => s.Describe()).ToList();
            _transport.Send(slot.PeerId, new Welcome(slot.PlayerId, SnapshotRateHz, others).Encode(), Delivery.ReliableOrdered);
            _transport.Send(slot.PeerId, new ServerClock(unchecked((uint)nowMs)).Encode(), Delivery.Unreliable);
            if (_config.SharedMapRandom)
                _transport.Send(slot.PeerId, MapRandomSeedFor(_config).Encode(), Delivery.ReliableOrdered);
            foreach (PlayerSlot other in Joined())
            {
                if (other != slot && other.LastWalker is { IsActive: true } walker)
                    _transport.Send(slot.PeerId, walker.Encode(), Delivery.ReliableOrdered);
            }
            SendRidesTo(slot);
            Broadcast(new PlayerJoined(slot.Describe()).Encode(), except: slot);
            Log("joined", slot);
        }

        internal static MapRandomSeed MapRandomSeedFor(ServerConfig config) =>
            new(MapRandomRules.SeedFor(config.MapName.Length > 0 ? config.MapName : config.ServerName));

        void HandleSnapshot(PlayerSlot slot, VehicleSnapshot snapshot, long nowMs)
        {
            Stats.SnapshotsReceived++;
            // A troca de ônibus vai pelo canal confiável e o snapshot não: logo depois de trocar, chegam snapshots
            // com o número de seções antigo ou novo. Descartar sem falta, senão quem troca de ônibus é expulso.
            if (snapshot.Sections.Count != slot.Vehicle!.SectionCount) return;
            VehicleSnapshot? clean = SnapshotRules.Sanitize(snapshot, slot.Vehicle.SectionCount);
            if (clean == null)
            {
                Fault(slot, nowMs, invalid: true);
                return;
            }
            if (slot.LastSnapshot != null && !SnapshotRules.IsNewer(clean.Sequence, slot.LastSnapshot.Sequence)) return;
            slot.LastSnapshot = clean;
        }

        void HandleChangeVehicle(PlayerSlot slot, ChangeVehicle change, long nowMs)
        {
            if (!PlayerRules.IsValidVehicle(change.Vehicle))
            {
                Fault(slot, nowMs, invalid: true);
                return;
            }
            bool sameVehicle = slot.Vehicle == change.Vehicle;
            slot.Vehicle = change.Vehicle;
            slot.LastSnapshot = null;
            if (!sameVehicle) AnnounceRideEnds(_rides.VehicleChanged(slot.PlayerId), actor: slot);
            if (slot.LastWalker is { IsActive: true })
            {
                slot.LastWalker = null;
                Broadcast(new PlayerWalkerState(slot.PlayerId, WalkerFlags.None, System.Numerics.Vector3.Zero, 0f, 0f).Encode(), except: slot);
            }
            Broadcast(new VehicleChanged(slot.PlayerId, change.Vehicle).Encode(), except: slot);
            Log("vehicle_changed", slot);
        }

        void HandleSetSign(PlayerSlot slot, SetSign sign, long nowMs)
        {
            if (!TextRules.IsValidSign(sign.Text))
            {
                Fault(slot, nowMs, invalid: true);
                return;
            }
            slot.Sign = sign.Text;
            Broadcast(new SignChanged(slot.PlayerId, sign.Text).Encode(), except: slot);
        }

        void HandleWalkerState(PlayerSlot slot, PlayerWalkerState walker, long nowMs)
        {
            if (walker.IsActive && !walker.IsValidPosition())
            {
                Fault(slot, nowMs, invalid: true);
                return;
            }
            PlayerWalkerState stamped = walker with { PlayerId = slot.PlayerId };
            slot.LastWalker = stamped.IsActive ? stamped : null;
            byte[] encoded = stamped.Encode();
            Delivery delivery = stamped.IsActive ? Delivery.Unreliable : Delivery.ReliableOrdered;
            foreach (PlayerSlot other in Joined())
                if (other != slot) _transport.Send(other.PeerId, encoded, delivery);
        }

        void HandleChat(PlayerSlot slot, ChatSend send, long nowMs)
        {
            if (!slot.ChatBucket.TryTake(nowMs))
            {
                Stats.RateLimited++;
                return;
            }
            string? text = TextRules.NormalizeChatMessage(send.Text);
            if (text == null) return;
            byte[] encoded = new ChatMessage(slot.PlayerId, ChatKind.Player, slot.Name, text).Encode();
            foreach (PlayerSlot other in Joined())
                _transport.Send(other.PeerId, encoded, Delivery.ReliableOrdered);
            Log("chat", slot, reason: text);
        }

        /// <summary>Difunde uma mensagem de sistema para todos os jogadores conectados.</summary>
        public void BroadcastSystemMessage(string text)
        {
            string? clean = TextRules.NormalizeChatMessage(text);
            if (clean == null) return;
            byte[] encoded = new ChatMessage(0, ChatKind.System, "", clean).Encode();
            foreach (PlayerSlot slot in Joined())
                _transport.Send(slot.PeerId, encoded, Delivery.ReliableOrdered);
        }

        void Fault(PlayerSlot slot, long nowMs, bool invalid)
        {
            if (invalid) Stats.InvalidPackets++;
            else Stats.RateLimited++;
            if (!slot.AbuseBucket.TryTake(nowMs)) Kick(slot.PeerId, RejectReason.Flooding);
        }

        /// <summary>Resposta para a lista de servidores, ou null se o pedido for malformado ou passar do limite.</summary>
        public byte[]? AnswerInfoRequest(IPAddress address, ReadOnlySpan<byte> packet, long nowMs)
        {
            if (_shutdown) return null;
            // O limite por endereço vem antes do global: um endereço barulhento não pode gastar as fichas de todos.
            if (!Bucket(_infoRequests, AddressGrouping.KeyOf(address), 5, 1, nowMs).TryTake(nowMs) || !_infoGlobal.TryTake(nowMs)) return null;
            InfoRequest request;
            try
            {
                request = InfoRequest.Decode(packet);
            }
            catch (MalformedPacketException)
            {
                return null;
            }
            Stats.InfoRequestsAnswered++;
            byte[]? digest = CatalogDigest();
            byte[] signature = _identity.SignInfo(request.Token, ProtocolLimits.Version, digest);
            return new InfoResponse(request.Token, ProtocolLimits.Version, _config.ServerName, _config.MapName,
                (byte)JoinedCount, (byte)_config.MaxPlayers, _config.PasswordRequired, digest, _identity.PublicKey, signature).Encode();
        }

        public void Tick(long nowMs)
        {
            ExpirePendingJoins(nowMs);
            List<PlayerSlot> joined = Joined().ToList();
            foreach (PlayerSlot receiver in joined) RelayTo(receiver, nowMs);
            TickClock(joined, nowMs);
            TickTraffic(joined, nowMs);
            if (nowMs >= _nextPruneMs) PruneAddressTables(nowMs);
        }

        void TickClock(List<PlayerSlot> joined, long nowMs)
        {
            if (joined.Count == 0 || nowMs < _nextClockBroadcastMs) return;
            _nextClockBroadcastMs = nowMs + ClockBroadcastIntervalMs;
            byte[] pulse = new ServerClock(unchecked((uint)nowMs)).Encode();
            foreach (PlayerSlot slot in joined) _transport.Send(slot.PeerId, pulse, Delivery.Unreliable);
        }

        void TickTraffic(List<PlayerSlot> joined, long nowMs)
        {
            TrafficSimulator? traffic = Traffic;
            if (traffic == null || !traffic.HasLanes) return;
            if (_lastTrafficStepMs == 0) _lastTrafficStepMs = nowMs;
            long elapsedMs = nowMs - _lastTrafficStepMs;
            if (elapsedMs >= TrafficStepIntervalMs)
            {
                _lastTrafficStepMs = nowMs;
                var foci = new List<PlayerFocus>(joined.Count);
                foreach (PlayerSlot slot in joined)
                {
                    if (slot.LastSnapshot is { Sections.Count: > 0 } snap)
                        foci.Add(new PlayerFocus(snap.Sections[0].Position, System.Numerics.Vector3.UnitZ));
                }
                traffic.Step(elapsedMs / 1000.0, nowMs / 1000.0, foci);
            }

            if (nowMs < _nextTrafficBroadcastMs || joined.Count == 0) return;
            _nextTrafficBroadcastMs = nowMs + TrafficBroadcastIntervalMs;
            uint serverTimeMs = unchecked((uint)nowMs);
            foreach (PlayerSlot slot in joined)
            {
                if (slot.CabPosition is not { } pos) continue;
                TrafficBatch batch = traffic.BatchFor(pos, serverTimeMs);
                _transport.Send(slot.PeerId, batch.Encode(), Delivery.Unreliable);
            }
        }

        void ExpirePendingJoins(long nowMs)
        {
            List<PlayerSlot> late = _slots.Values
                .Where(s => s.State == SlotState.Pending && nowMs - s.ConnectedAtMs > JoinDeadlineMs).ToList();
            foreach (PlayerSlot slot in late) Kick(slot.PeerId, RejectReason.AuthTimeout);
        }

        void RelayTo(PlayerSlot receiver, long nowMs)
        {
            int limit = Math.Min(ProtocolLimits.MaxBatchBytes, _transport.MaxUnreliableBytes(receiver.PeerId));
            int nearCount = CountNearPlayers(receiver);
            var batch = new List<RelayedSnapshot>();
            int batchBytes = SnapshotBatch.HeaderBytes;
            foreach (PlayerSlot sender in Joined())
            {
                if (sender == receiver || sender.LastSnapshot is not VehicleSnapshot snapshot) continue;
                receiver.Relays.TryGetValue(sender.PlayerId, out RelayMark mark);
                if (mark.Sent && mark.Sequence == snapshot.Sequence) continue;
                int interval = InterestPolicy.IntervalMs(receiver.CabPosition, snapshot.Sections[0].Position, nearCount);
                if (mark.Sent && nowMs - mark.SentAtMs < interval) continue;

                var item = new RelayedSnapshot(sender.PlayerId, snapshot);
                if (batchBytes + item.WireBytes > limit) FlushBatch(receiver, batch, ref batchBytes);
                batch.Add(item);
                batchBytes += item.WireBytes;
                receiver.Relays[sender.PlayerId] = new RelayMark { Sequence = snapshot.Sequence, SentAtMs = nowMs, Sent = true };
            }
            FlushBatch(receiver, batch, ref batchBytes);
        }

        int CountNearPlayers(PlayerSlot receiver)
        {
            if (receiver.CabPosition is not System.Numerics.Vector3 position) return 0;
            int count = 0;
            foreach (PlayerSlot sender in Joined())
            {
                if (sender == receiver || sender.LastSnapshot is not VehicleSnapshot snapshot) continue;
                if (System.Numerics.Vector3.Distance(position, snapshot.Sections[0].Position) <= InterestPolicy.NearMetres) count++;
            }
            return count;
        }

        void FlushBatch(PlayerSlot receiver, List<RelayedSnapshot> batch, ref int batchBytes)
        {
            if (batch.Count == 0) return;
            byte[] packet = SnapshotBatch.Encode(batch);
            _transport.Send(receiver.PeerId, packet, Delivery.Unreliable);
            Stats.BatchesSent++;
            Stats.BatchBytesSent += packet.Length;
            Stats.SnapshotsRelayed += batch.Count;
            batch.Clear();
            batchBytes = SnapshotBatch.HeaderBytes;
        }

        void PruneAddressTables(long nowMs)
        {
            _nextPruneMs = nowMs + PruneEveryMs;
            PruneIdle(_connectAttempts, nowMs);
            PruneIdle(_infoRequests, nowMs);
        }

        static void PruneIdle(Dictionary<IPAddress, TokenBucket> table, long nowMs)
        {
            foreach (IPAddress address in table.Where(p => p.Value.IsFull(nowMs)).Select(p => p.Key).ToList())
                table.Remove(address);
        }

        IEnumerable<PlayerSlot> Joined() => _slots.Values.Where(s => s.State == SlotState.Joined);

        void Broadcast(byte[] packet, PlayerSlot except)
        {
            foreach (PlayerSlot slot in Joined())
                if (slot != except) _transport.Send(slot.PeerId, packet, Delivery.ReliableOrdered);
        }

        /// <summary>
        /// Com a tabela cheia de endereços novos (inundação com origem forjada), os novos
        /// dividem um balde só, em vez de a memória crescer sem fim.
        /// </summary>
        static TokenBucket Bucket(Dictionary<IPAddress, TokenBucket> table, IPAddress address, double capacity, double perSecond, long nowMs)
        {
            if (table.TryGetValue(address, out TokenBucket? bucket)) return bucket;
            if (table.Count >= AddressTableLimit)
            {
                if (!table.TryGetValue(IPAddress.None, out TokenBucket? shared))
                    table[IPAddress.None] = shared = new TokenBucket(capacity, perSecond, nowMs);
                return shared;
            }
            return table[address] = new TokenBucket(capacity, perSecond, nowMs);
        }

        void Log(string operation, PlayerSlot? slot = null, IPAddress? address = null, string? reason = null)
        {
            IPAddress? where = slot?.Address ?? address;
            int? playerId = slot != null && slot.State == SlotState.Joined ? slot.PlayerId : null;
            _log.Write(new SessionEvent(
                _utcNow(), operation, playerId, slot?.Name,
                where == null ? null : AddressMasking.Mask(where),
                slot?.Vehicle?.VehicleId, reason));
        }
    }
}
