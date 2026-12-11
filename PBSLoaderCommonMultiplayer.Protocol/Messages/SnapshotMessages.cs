using System;
using System.Collections.Generic;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Messages
{
    /// <summary>Pose no mundo e velocidade de uma seção rígida (cabine, T1, T2...).</summary>
    public readonly record struct SectionPose(Vector3 Position, Quaternion Rotation, Vector3 Velocity)
    {
        internal const int WireBytes = 12 + 4 + 6;

        internal void Write(PacketWriter w)
        {
            w.WriteSingle(Position.X).WriteSingle(Position.Y).WriteSingle(Position.Z);
            w.WriteUInt32(CompactEncoding.PackRotation(Rotation));
            w.WriteUInt16(CompactEncoding.ToHalfBits(Velocity.X))
                .WriteUInt16(CompactEncoding.ToHalfBits(Velocity.Y))
                .WriteUInt16(CompactEncoding.ToHalfBits(Velocity.Z));
        }

        internal static SectionPose Read(ref PacketReader r)
        {
            var position = new Vector3(r.ReadFiniteSingle(), r.ReadFiniteSingle(), r.ReadFiniteSingle());
            Quaternion rotation = CompactEncoding.UnpackRotation(r.ReadUInt32());
            var velocity = new Vector3(ReadFiniteHalf(ref r), ReadFiniteHalf(ref r), ReadFiniteHalf(ref r));
            return new SectionPose(position, rotation, velocity);
        }

        static float ReadFiniteHalf(ref PacketReader r)
        {
            float value = CompactEncoding.FromHalfBits(r.ReadUInt16());
            if (!float.IsFinite(value)) throw new MalformedPacketException("non-finite half");
            return value;
        }
    }

    public sealed record VehicleSnapshot(
        uint Sequence,
        uint ClientTimeMs,
        LightFlags Lights,
        byte DoorsOpenMask,
        VehicleExtras Extras,
        byte Passengers,
        sbyte Steering,
        IReadOnlyList<SectionPose> Sections)
    {
        internal const int HeaderBytes = 4 + 4 + 4 + 1 + 1 + 1 + 1 + 1;

        /// <summary>Tamanho do corpo na rede (sem o byte de tipo e sem o id do jogador).</summary>
        public int BodyBytes => HeaderBytes + Sections.Count * SectionPose.WireBytes;

        internal void WriteBody(PacketWriter w)
        {
            if (Sections.Count < 1 || Sections.Count > ProtocolLimits.MaxSections)
                throw new ArgumentException("section count", nameof(Sections));
            w.WriteUInt32(Sequence).WriteUInt32(ClientTimeMs).WriteUInt32((uint)Lights)
                .WriteByte(DoorsOpenMask).WriteByte((byte)Extras).WriteByte(Passengers).WriteSByte(Steering)
                .WriteByte((byte)Sections.Count);
            foreach (SectionPose section in Sections) section.Write(w);
        }

        internal static VehicleSnapshot ReadBody(ref PacketReader r)
        {
            uint sequence = r.ReadUInt32();
            uint time = r.ReadUInt32();
            var lights = (LightFlags)r.ReadUInt32();
            byte doors = r.ReadByte();
            var extras = (VehicleExtras)r.ReadByte();
            byte passengers = r.ReadByte();
            sbyte steering = r.ReadSByte();
            int count = r.ReadByte();
            if (count < 1 || count > ProtocolLimits.MaxSections) throw new MalformedPacketException("section count");
            var sections = new SectionPose[count];
            for (int i = 0; i < count; i++) sections[i] = SectionPose.Read(ref r);
            return new VehicleSnapshot(sequence, time, lights, doors, extras, passengers, steering, sections);
        }

        public byte[] Encode()
        {
            PacketWriter w = MessageCodec.Begin(MessageType.Snapshot);
            WriteBody(w);
            return w.ToArray();
        }

        public static VehicleSnapshot Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.Snapshot);
            VehicleSnapshot snapshot = ReadBody(ref r);
            r.EnsureEnd();
            return snapshot;
        }
    }

    public readonly record struct RelayedSnapshot(ushort PlayerId, VehicleSnapshot Snapshot)
    {
        public int WireBytes => 2 + Snapshot.BodyBytes;
    }

    /// <summary>Snapshots de vários jogadores num só datagrama, do servidor para um cliente.</summary>
    public static class SnapshotBatch
    {
        public const int HeaderBytes = 2;

        /// <summary>Serializa um lote; quem chama o mantém abaixo de <see cref="ProtocolLimits.MaxBatchBytes"/>.</summary>
        public static byte[] Encode(IReadOnlyList<RelayedSnapshot> items)
        {
            if (items.Count > byte.MaxValue) throw new ArgumentException("too many items", nameof(items));
            PacketWriter w = MessageCodec.Begin(MessageType.SnapshotBatch).WriteByte((byte)items.Count);
            foreach (RelayedSnapshot item in items)
            {
                w.WriteUInt16(item.PlayerId);
                item.Snapshot.WriteBody(w);
            }
            return w.ToArray();
        }

        public static IReadOnlyList<RelayedSnapshot> Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.SnapshotBatch);
            int count = r.ReadByte();
            var items = new List<RelayedSnapshot>(count);
            for (int i = 0; i < count; i++)
            {
                ushort id = r.ReadUInt16();
                items.Add(new RelayedSnapshot(id, VehicleSnapshot.ReadBody(ref r)));
            }
            r.EnsureEnd();
            return items;
        }
    }
}
