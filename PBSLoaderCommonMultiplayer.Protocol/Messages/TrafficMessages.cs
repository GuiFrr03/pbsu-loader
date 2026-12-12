using System;
using System.Collections.Generic;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Messages
{
    [Flags]
    public enum TrafficFlags : byte
    {
        None = 0,
        IsBus = 1 << 0,
        Braking = 1 << 1,
        LeftBlinker = 1 << 2,
        RightBlinker = 1 << 3,
        Headlights = 1 << 4,
    }

    /// <summary>
    /// Estado compacto de um veículo de tráfego AI simulado pelo servidor: 17 bytes na rede (posição em centímetros,
    /// guinada em décimos de grau e velocidade em km/h).
    /// </summary>
    public readonly record struct TrafficVehicleState(
        ushort Id,
        byte Model,
        TrafficFlags Flags,
        Vector3 Position,
        float YawDegrees,
        float SpeedKmh)
    {
        public const int WireBytes = 2 + 1 + 1 + 4 + 4 + 4 + 2 + 1;

        internal void Write(PacketWriter w)
        {
            int xCm = ClampCm(Position.X);
            int yCm = ClampCm(Position.Y);
            int zCm = ClampCm(Position.Z);
            float wrappedYaw = YawDegrees % 360f;
            if (wrappedYaw < 0f) wrappedYaw += 360f;
            ushort yawDeci = (ushort)Math.Clamp((int)MathF.Round(wrappedYaw * 10f), 0, 3599);
            byte speed = (byte)Math.Clamp((int)MathF.Round(Math.Max(0f, SpeedKmh)), 0, 255);

            w.WriteUInt16(Id)
                .WriteByte(Model)
                .WriteByte((byte)Flags)
                .WriteUInt32(unchecked((uint)xCm))
                .WriteUInt32(unchecked((uint)yCm))
                .WriteUInt32(unchecked((uint)zCm))
                .WriteUInt16(yawDeci)
                .WriteByte(speed);
        }

        internal static TrafficVehicleState Read(ref PacketReader r)
        {
            ushort id = r.ReadUInt16();
            byte model = r.ReadByte();
            var flags = (TrafficFlags)r.ReadByte();
            float x = unchecked((int)r.ReadUInt32()) / 100f;
            float y = unchecked((int)r.ReadUInt32()) / 100f;
            float z = unchecked((int)r.ReadUInt32()) / 100f;
            float yaw = r.ReadUInt16() / 10f;
            float speed = r.ReadByte();
            return new TrafficVehicleState(id, model, flags, new Vector3(x, y, z), yaw, speed);
        }

        static int ClampCm(float metres)
        {
            if (!float.IsFinite(metres)) return 0;
            double cm = Math.Round(metres * 100.0);
            return (int)Math.Clamp(cm, -ProtocolLimits.MaxCoordinate * 100.0, ProtocolLimits.MaxCoordinate * 100.0);
        }
    }

    /// <summary>Lote de veículos de tráfego próximos ao jogador, enviado pelo servidor a ~4 Hz.</summary>
    public sealed record TrafficBatch(uint ServerTimeMs, IReadOnlyList<TrafficVehicleState> Vehicles)
    {
        public const int MaxVehiclesPerPacket = 48;

        public byte[] Encode()
        {
            if (Vehicles.Count > MaxVehiclesPerPacket)
                throw new ArgumentException("too many traffic vehicles in batch", nameof(Vehicles));
            PacketWriter w = MessageCodec.Begin(MessageType.TrafficBatch);
            w.WriteUInt32(ServerTimeMs).WriteByte((byte)Vehicles.Count);
            foreach (TrafficVehicleState vehicle in Vehicles) vehicle.Write(w);
            return w.ToArray();
        }

        public static TrafficBatch Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.TrafficBatch);
            uint serverTimeMs = r.ReadUInt32();
            int count = r.ReadByte();
            if (count > MaxVehiclesPerPacket) throw new MalformedPacketException("too many traffic vehicles");
            var list = new TrafficVehicleState[count];
            for (int i = 0; i < count; i++) list[i] = TrafficVehicleState.Read(ref r);
            r.EnsureEnd();
            return new TrafficBatch(serverTimeMs, list);
        }
    }

    /// <summary>Pulso leve (5 bytes) com o relógio monotônico do servidor em milissegundos para sincronizar semáforos.</summary>
    public readonly record struct ServerClock(uint ServerTimeMs)
    {
        public byte[] Encode()
        {
            PacketWriter w = MessageCodec.Begin(MessageType.ServerClock);
            w.WriteUInt32(ServerTimeMs);
            return w.ToArray();
        }

        public static ServerClock Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.ServerClock);
            uint ms = r.ReadUInt32();
            r.EnsureEnd();
            return new ServerClock(ms);
        }
    }
}
