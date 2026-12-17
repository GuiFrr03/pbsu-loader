using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Messages
{
    [Flags]
    public enum SessionFeatureFlags : byte
    {
        None = 0,
        /// <summary>O servidor ou o host aceita <see cref="RideRequest"/> e as demais mensagens de carona (ADR-MP10).</summary>
        Rides = 1 << 0,
        /// <summary>O servidor ou o host repassa <see cref="VehicleLayout"/> (bancos e colisores reais do ônibus).</summary>
        VehicleLayouts = 1 << 1,
    }

    /// <summary>
    /// Servidor ou host, logo depois do <see cref="Welcome"/>: o que a sessão aceita além do protocolo base. O servidor
    /// antigo trata tipo desconhecido como falta, então o cliente só manda mensagens de carona com <see cref="SessionFeatureFlags.Rides"/>.
    /// </summary>
    public sealed record SessionFeatures(SessionFeatureFlags Flags)
    {
        public bool HasRides => (Flags & SessionFeatureFlags.Rides) != 0;
        public bool HasVehicleLayouts => (Flags & SessionFeatureFlags.VehicleLayouts) != 0;

        public byte[] Encode() => MessageCodec.Begin(MessageType.SessionFeatures).WriteByte((byte)Flags).ToArray();

        public static SessionFeatures Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.SessionFeatures);
            var features = new SessionFeatures((SessionFeatureFlags)r.ReadByte());
            r.EnsureEnd();
            return features;
        }
    }

    /// <summary>Um banco do ônibus, em coordenadas da seção <see cref="Section"/> (0 é a cabine).</summary>
    public readonly record struct SeatPlace(byte Section, Vector3 Local, float YawDegrees);

    /// <summary>Caixa de colisão do ônibus, alinhada aos eixos da seção <see cref="Section"/>.</summary>
    public readonly record struct ColliderBox(byte Section, Vector3 Center, Vector3 Size);

    /// <summary>
    /// Bancos e colisores reais do ônibus do jogador <see cref="PlayerId"/>, lidos do ônibus em jogo dele. Os bancos estão
    /// na ordem dos índices que o <see cref="RideRequest"/> usa; os colisores substituem a caixa que o fantoche calcula pelas
    /// malhas. O cliente manda com <see cref="PlayerId"/> 0 depois de cada troca de ônibus; o servidor preenche e repassa.
    /// </summary>
    public sealed record VehicleLayout(ushort PlayerId, IReadOnlyList<SeatPlace> Seats, IReadOnlyList<ColliderBox> Colliders)
    {
        public const int MaxSeats = 96;
        public const int MaxColliders = 16;

        /// <summary>Distância máxima (m) de um banco ou colisor à origem da sua seção em cada eixo, e maior lado de um colisor.</summary>
        public const float MaxOffset = 40f;

        /// <summary>
        /// Lista pronta para enviar: descarta banco ou colisor que o <see cref="Decode"/> recusaria (caixa com lado negativo,
        /// valor não finito, longe demais da seção), põe numa ordem que não depende da ordem de leitura e corta no máximo
        /// de cada um. Os índices dos bancos são os desta lista: bancos da frente para trás, colisores do maior ao menor.
        /// </summary>
        public static VehicleLayout Create(IEnumerable<SeatPlace> seats, IEnumerable<ColliderBox> colliders) => new(
            0,
            seats.Where(IsValid)
                .OrderBy(s => s.Section).ThenByDescending(s => Centimetres(s.Local.Z)).ThenBy(s => Centimetres(s.Local.X)).ThenBy(s => Centimetres(s.Local.Y))
                .Take(MaxSeats).ToArray(),
            colliders.Where(IsValid)
                .OrderByDescending(c => MathF.Round(c.Size.X * c.Size.Y * c.Size.Z, 1)).ThenBy(c => c.Section)
                .ThenByDescending(c => Centimetres(c.Center.Z)).ThenBy(c => Centimetres(c.Center.X)).ThenBy(c => Centimetres(c.Center.Y))
                .Take(MaxColliders).ToArray());

        /// <summary>A carroceria balança milímetros entre leituras: a ordem usa centímetros para não trocar à toa.</summary>
        static int Centimetres(float metres) => (int)MathF.Round(metres * 100f);

        public static bool IsValid(SeatPlace seat) => seat.Section < ProtocolLimits.MaxSections && IsOffset(seat.Local);

        /// <summary>Lado zero vale: piso e parede do ônibus costumam ser caixas achatadas.</summary>
        public static bool IsValid(ColliderBox box) =>
            box.Section < ProtocolLimits.MaxSections && IsOffset(box.Center) && IsSize(box.Size);

        static bool IsOffset(Vector3 v) =>
            float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z)
            && MathF.Abs(v.X) <= MaxOffset && MathF.Abs(v.Y) <= MaxOffset && MathF.Abs(v.Z) <= MaxOffset;

        static bool IsSize(Vector3 v) => IsOffset(v) && v.X >= 0f && v.Y >= 0f && v.Z >= 0f;

        /// <summary>
        /// Mesmos bancos e colisores, com diferença de no máximo <paramref name="toleranceMetres"/> em cada coordenada e
        /// 1 grau por banco. A carroceria balança na suspensão, então duas leituras seguidas quase nunca são idênticas.
        /// </summary>
        public bool IsCloseTo(VehicleLayout other, float toleranceMetres)
        {
            if (Seats.Count != other.Seats.Count || Colliders.Count != other.Colliders.Count) return false;
            for (int i = 0; i < Seats.Count; i++)
            {
                SeatPlace a = Seats[i], b = other.Seats[i];
                float turn = MathF.Abs(((a.YawDegrees - b.YawDegrees) % 360f + 540f) % 360f - 180f);
                if (a.Section != b.Section || !Near(a.Local, b.Local, toleranceMetres) || turn > 1f) return false;
            }
            for (int i = 0; i < Colliders.Count; i++)
            {
                ColliderBox a = Colliders[i], b = other.Colliders[i];
                if (a.Section != b.Section || !Near(a.Center, b.Center, toleranceMetres) || !Near(a.Size, b.Size, toleranceMetres)) return false;
            }
            return true;
        }

        static bool Near(Vector3 a, Vector3 b, float tolerance)
        {
            Vector3 d = Vector3.Abs(a - b);
            return d.X <= tolerance && d.Y <= tolerance && d.Z <= tolerance;
        }

        public bool FitsSections(int sectionCount)
        {
            foreach (SeatPlace seat in Seats)
                if (seat.Section >= sectionCount) return false;
            foreach (ColliderBox box in Colliders)
                if (box.Section >= sectionCount) return false;
            return true;
        }

        public byte[] Encode()
        {
            if (Seats.Count > MaxSeats) throw new ArgumentException("too many seats", nameof(Seats));
            if (Colliders.Count > MaxColliders) throw new ArgumentException("too many colliders", nameof(Colliders));
            if (!Seats.All(IsValid) || !Colliders.All(IsValid)) throw new ArgumentException("invalid seat or collider; use Create");
            PacketWriter w = MessageCodec.Begin(MessageType.VehicleLayout).WriteUInt16(PlayerId).WriteByte((byte)Seats.Count);
            foreach (SeatPlace seat in Seats)
                WriteVector(w.WriteByte(seat.Section), seat.Local).WriteUInt16(AngleCodec.Pack(seat.YawDegrees));
            w.WriteByte((byte)Colliders.Count);
            foreach (ColliderBox box in Colliders)
                WriteVector(WriteVector(w.WriteByte(box.Section), box.Center), box.Size);
            return w.ToArray();
        }

        public static VehicleLayout Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.VehicleLayout);
            ushort playerId = r.ReadUInt16();
            var seats = new SeatPlace[ReadCount(ref r, MaxSeats)];
            for (int i = 0; i < seats.Length; i++)
            {
                seats[i] = new SeatPlace(r.ReadByte(), ReadVector(ref r), AngleCodec.Unpack(r.ReadUInt16()));
                if (!IsValid(seats[i])) throw new MalformedPacketException("layout seat");
            }
            var colliders = new ColliderBox[ReadCount(ref r, MaxColliders)];
            for (int i = 0; i < colliders.Length; i++)
            {
                colliders[i] = new ColliderBox(r.ReadByte(), ReadVector(ref r), ReadVector(ref r));
                if (!IsValid(colliders[i])) throw new MalformedPacketException("layout collider");
            }
            r.EnsureEnd();
            return new VehicleLayout(playerId, seats, colliders);
        }

        static PacketWriter WriteVector(PacketWriter w, Vector3 v) => w.WriteSingle(v.X).WriteSingle(v.Y).WriteSingle(v.Z);

        static int ReadCount(ref PacketReader r, int max)
        {
            int count = r.ReadByte();
            if (count > max) throw new MalformedPacketException("layout count");
            return count;
        }

        static Vector3 ReadVector(ref PacketReader r) => new(r.ReadFiniteSingle(), r.ReadFiniteSingle(), r.ReadFiniteSingle());
    }

    /// <summary>Passageiro a pé pede o banco <see cref="SeatIndex"/> do ônibus de <see cref="DriverId"/>.</summary>
    public sealed record RideRequest(ushort DriverId, byte SeatIndex)
    {
        public byte[] Encode() => MessageCodec.Begin(MessageType.RideRequest).WriteUInt16(DriverId).WriteByte(SeatIndex).ToArray();

        public static RideRequest Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.RideRequest);
            var request = new RideRequest(r.ReadUInt16(), r.ReadByte());
            r.EnsureEnd();
            if (request.DriverId == 0) throw new MalformedPacketException("ride driver");
            return request;
        }
    }

    public enum RideChange : byte
    {
        Boarded = 1,
        Left = 2,
        /// <summary>O motorista tirou o passageiro (<see cref="RideEject"/>).</summary>
        Ejected = 3,
        /// <summary>O motorista saiu da sessão ou trocou de ônibus.</summary>
        DriverGone = 4,
        /// <summary>O passageiro saiu da sessão ou trocou de ônibus.</summary>
        PassengerGone = 5,
        /// <summary>A nova lista de bancos do motorista não tem mais esse banco.</summary>
        SeatRemoved = 6,
    }

    /// <summary>
    /// Servidor para todos: <see cref="PassengerId"/> está no banco <see cref="SeatIndex"/> do ônibus de <see cref="DriverId"/>,
    /// ou não está mais de carona quando <see cref="DriverId"/> é 0.
    /// </summary>
    public sealed record RideState(ushort PassengerId, ushort DriverId, byte SeatIndex, RideChange Change)
    {
        public bool IsRiding => DriverId != 0;

        public byte[] Encode() => MessageCodec.Begin(MessageType.RideState)
            .WriteUInt16(PassengerId).WriteUInt16(DriverId).WriteByte(SeatIndex).WriteByte((byte)Change).ToArray();

        public static RideState Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.RideState);
            var state = new RideState(r.ReadUInt16(), r.ReadUInt16(), r.ReadByte(), (RideChange)r.ReadByte());
            r.EnsureEnd();
            if (!Enum.IsDefined(state.Change)) throw new MalformedPacketException("ride change");
            if (state.IsRiding != (state.Change == RideChange.Boarded)) throw new MalformedPacketException("ride state");
            return state;
        }
    }

    public enum RideRefusal : byte
    {
        /// <summary>O servidor está com a carona desligada.</summary>
        Unavailable = 1,
        DriverNotFound = 2,
        /// <summary>O motorista desligou "Aceitar caronas".</summary>
        NotAccepting = 3,
        SeatInvalid = 4,
        SeatTaken = 5,
        DoorsClosed = 6,
        TooFar = 7,
        /// <summary>Só sobe quem está a pé.</summary>
        NotWalking = 8,
        OwnBus = 9,
        /// <summary>O motorista está de carona em outro ônibus.</summary>
        DriverIsRiding = 10,
        /// <summary>Quem tem passageiros no próprio ônibus não sai de carona.</summary>
        HasPassengers = 11,
        /// <summary>Já está de carona noutro ônibus: precisa descer antes.</summary>
        AlreadyRiding = 12,
        /// <summary>O motorista tirou esse passageiro do ônibus atual dele.</summary>
        Ejected = 13,
    }

    /// <summary>Servidor só para quem pediu: o <see cref="RideRequest"/> não foi aceito.</summary>
    public sealed record RideRefused(ushort DriverId, byte SeatIndex, RideRefusal Reason)
    {
        public byte[] Encode() => MessageCodec.Begin(MessageType.RideRefused)
            .WriteUInt16(DriverId).WriteByte(SeatIndex).WriteByte((byte)Reason).ToArray();

        public static RideRefused Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.RideRefused);
            var refused = new RideRefused(r.ReadUInt16(), r.ReadByte(), (RideRefusal)r.ReadByte());
            r.EnsureEnd();
            if (!Enum.IsDefined(refused.Reason)) throw new MalformedPacketException("ride refusal");
            return refused;
        }
    }

    /// <summary>Passageiro desce do ônibus em que está de carona.</summary>
    public sealed record RideLeave
    {
        public byte[] Encode() => MessageCodec.Begin(MessageType.RideLeave).ToArray();

        public static RideLeave Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.RideLeave);
            r.EnsureEnd();
            return new RideLeave();
        }
    }

    /// <summary>
    /// Opção "Aceitar caronas" do motorista <see cref="PlayerId"/>. Desligar não tira quem já está sentado. O cliente manda
    /// com <see cref="PlayerId"/> 0; o servidor preenche e repassa.
    /// </summary>
    public sealed record RideOptions(ushort PlayerId, bool AcceptsRides)
    {
        public byte[] Encode() => MessageCodec.Begin(MessageType.RideOptions)
            .WriteUInt16(PlayerId).WriteByte(AcceptsRides ? (byte)1 : (byte)0).ToArray();

        public static RideOptions Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.RideOptions);
            ushort playerId = r.ReadUInt16();
            byte accepts = r.ReadByte();
            r.EnsureEnd();
            if (accepts > 1) throw new MalformedPacketException("ride options");
            return new RideOptions(playerId, accepts == 1);
        }
    }

    /// <summary>Motorista tira o passageiro <see cref="PassengerId"/> do seu ônibus.</summary>
    public sealed record RideEject(ushort PassengerId)
    {
        public byte[] Encode() => MessageCodec.Begin(MessageType.RideEject).WriteUInt16(PassengerId).ToArray();

        public static RideEject Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.RideEject);
            var eject = new RideEject(r.ReadUInt16());
            r.EnsureEnd();
            return eject;
        }
    }

    /// <summary>Ângulo em centésimos de grau, de 0 a 35999, como no <see cref="PlayerWalkerState"/>.</summary>
    internal static class AngleCodec
    {
        internal static ushort Pack(float degrees)
        {
            float normalized = ((degrees % 360f) + 360f) % 360f;
            if (!float.IsFinite(normalized)) return 0;
            return (ushort)Math.Clamp((int)MathF.Round(normalized * 100f), 0, 35999);
        }

        internal static float Unpack(ushort packed)
        {
            if (packed >= 36000) throw new MalformedPacketException("angle out of range");
            return packed / 100f;
        }
    }
}
