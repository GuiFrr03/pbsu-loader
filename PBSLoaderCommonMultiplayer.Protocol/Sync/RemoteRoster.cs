using System;
using System.Collections.Generic;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Sync
{
    /// <summary>Outro jogador da sessão, como o servidor o descreveu, com o buffer dos snapshots dele.</summary>
    public sealed class RemotePlayer
    {
        internal RemotePlayer(PlayerDescriptor descriptor)
        {
            Id = descriptor.PlayerId;
            Name = descriptor.Name;
            Sign = descriptor.Sign;
            Vehicle = descriptor.Vehicle;
            Motion = new SnapshotInterpolator(descriptor.Vehicle.SectionCount);
        }

        public ushort Id { get; }
        public string Name { get; }
        public string Sign { get; internal set; }
        public VehicleChoice Vehicle { get; private set; }
        public SnapshotInterpolator Motion { get; private set; }

        internal void ChangeVehicle(VehicleChoice vehicle)
        {
            Vehicle = vehicle;
            Motion = new SnapshotInterpolator(vehicle.SectionCount);
        }
    }

    /// <summary>Por que um pacote da sessão não mudou nada.</summary>
    public enum RosterDrop
    {
        Malformed,
        UnexpectedType,
        BeforeWelcome,
        UnknownPlayer,
        OwnPlayer,
        DuplicatePlayer,
        StaleOrInvalidSnapshot,
    }

    /// <summary>
    /// Os outros jogadores da sessão, montados pelas mensagens do servidor. Roda numa thread só (a principal do jogo); os
    /// eventos saem durante <see cref="Apply"/>.
    /// </summary>
    public sealed class RemoteRoster
    {
        readonly Dictionary<ushort, RemotePlayer> _players = new();

        /// <summary>Id deste cliente, conhecido a partir do <see cref="Welcome"/>.</summary>
        public ushort? OwnId { get; private set; }

        public byte SnapshotRateHz { get; private set; }

        public IReadOnlyCollection<RemotePlayer> Players => _players.Values;

        public event Action<RemotePlayer>? PlayerAdded;
        public event Action<RemotePlayer>? PlayerRemoved;
        public event Action<RemotePlayer>? PlayerVehicleChanged;
        public event Action<RemotePlayer>? PlayerSignChanged;

        /// <summary>Contagem de pacotes descartados por motivo.</summary>
        public IReadOnlyDictionary<RosterDrop, int> Drops => _drops;

        public long SnapshotsApplied { get; private set; }

        readonly Dictionary<RosterDrop, int> _drops = new();

        public bool TryGet(ushort id, out RemotePlayer player) => _players.TryGetValue(id, out player!);

        /// <summary>Maior taxa de snapshots aceita no <see cref="Welcome"/>.</summary>
        public const int MaxSnapshotRateHz = 60;

        /// <summary>
        /// Começa a sessão com o <see cref="Welcome"/> que a entrada já leu; false, sem mudar nada, quando a taxa de snapshots
        /// é zero ou acima de <see cref="MaxSnapshotRateHz"/>. Jogador com descrição inválida fica de fora.
        /// </summary>
        public bool Start(Welcome welcome)
        {
            if (welcome.SnapshotRateHz is 0 or > MaxSnapshotRateHz) return Drop(RosterDrop.Malformed);
            Clear();
            OwnId = welcome.PlayerId;
            SnapshotRateHz = welcome.SnapshotRateHz;
            foreach (PlayerDescriptor descriptor in welcome.Players) Add(descriptor);
            return true;
        }

        /// <summary>Aplica um pacote do servidor; false quando ele foi descartado (o motivo vai para <see cref="Drops"/>).</summary>
        public bool Apply(ReadOnlySpan<byte> packet, long nowMs)
        {
            try
            {
                MessageType? type = MessageCodec.PeekType(packet);
                if (type == MessageType.Welcome) return Start(Welcome.Decode(packet));
                if (OwnId == null) return Drop(type == null ? RosterDrop.UnexpectedType : RosterDrop.BeforeWelcome);
                return type switch
                {
                    MessageType.SnapshotBatch => ApplyBatch(SnapshotBatch.Decode(packet), nowMs),
                    MessageType.PlayerJoined => Add(PlayerJoined.Decode(packet).Player),
                    MessageType.PlayerLeft => Remove(PlayerLeft.Decode(packet).PlayerId),
                    MessageType.VehicleChanged => ApplyVehicle(VehicleChanged.Decode(packet)),
                    MessageType.SignChanged => ApplySign(SignChanged.Decode(packet)),
                    _ => Drop(RosterDrop.UnexpectedType),
                };
            }
            catch (MalformedPacketException)
            {
                return Drop(RosterDrop.Malformed);
            }
        }

        public void Clear()
        {
            foreach (RemotePlayer player in new List<RemotePlayer>(_players.Values)) Remove(player.Id);
            OwnId = null;
            SnapshotRateHz = 0;
        }

        bool ApplyBatch(IReadOnlyList<RelayedSnapshot> batch, long nowMs)
        {
            bool any = false;
            foreach (RelayedSnapshot item in batch)
            {
                if (!_players.TryGetValue(item.PlayerId, out RemotePlayer? player))
                {
                    Drop(NotFound(item.PlayerId));
                    continue;
                }
                if (!player.Motion.Add(item.Snapshot, nowMs))
                {
                    Drop(RosterDrop.StaleOrInvalidSnapshot);
                    continue;
                }
                SnapshotsApplied++;
                any = true;
            }
            return any;
        }

        bool Add(PlayerDescriptor descriptor)
        {
            if (descriptor.PlayerId == OwnId) return Drop(RosterDrop.OwnPlayer);
            if (!PlayerRules.IsValidDescriptor(descriptor)) return Drop(RosterDrop.Malformed);
            if (_players.ContainsKey(descriptor.PlayerId)) return Drop(RosterDrop.DuplicatePlayer);
            var player = new RemotePlayer(descriptor);
            _players.Add(player.Id, player);
            PlayerAdded?.Invoke(player);
            return true;
        }

        bool Remove(ushort id)
        {
            if (!_players.Remove(id, out RemotePlayer? player)) return Drop(NotFound(id));
            PlayerRemoved?.Invoke(player);
            return true;
        }

        bool ApplyVehicle(VehicleChanged change)
        {
            if (!_players.TryGetValue(change.PlayerId, out RemotePlayer? player)) return Drop(NotFound(change.PlayerId));
            if (!PlayerRules.IsValidVehicle(change.Vehicle)) return Drop(RosterDrop.Malformed);
            // Reanúncio idêntico (ex.: cliente antigo após abrir tela de opções) não deve reiniciar interpolador nem destruir o fantoche.
            if (player.Vehicle == change.Vehicle) return true;
            player.ChangeVehicle(change.Vehicle);
            PlayerVehicleChanged?.Invoke(player);
            return true;
        }

        bool ApplySign(SignChanged change)
        {
            if (!_players.TryGetValue(change.PlayerId, out RemotePlayer? player)) return Drop(NotFound(change.PlayerId));
            if (!TextRules.IsValidSign(change.Text)) return Drop(RosterDrop.Malformed);
            player.Sign = change.Text;
            PlayerSignChanged?.Invoke(player);
            return true;
        }

        RosterDrop NotFound(ushort id) => id == OwnId ? RosterDrop.OwnPlayer : RosterDrop.UnknownPlayer;

        bool Drop(RosterDrop reason)
        {
            _drops[reason] = _drops.TryGetValue(reason, out int count) ? count + 1 : 1;
            return false;
        }
    }
}
