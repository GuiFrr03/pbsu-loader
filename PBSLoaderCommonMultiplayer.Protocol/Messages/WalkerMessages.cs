using System;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Wire;

namespace PBSLoaderCommonMultiplayer.Protocol.Messages
{
    [Flags]
    public enum WalkerFlags : byte
    {
        None = 0,
        Active = 1 << 0,
        Crouching = 1 << 1,
        Running = 1 << 2,
    }

    /// <summary>
    /// Estado de um jogador andando a pé pelo mapa (integração opcional com o mod FreeWalk).
    /// Quando <see cref="IsActive"/> é falso, ocupa apenas 4 bytes e avisa os demais clientes para remover o boneco.
    /// </summary>
    public sealed record PlayerWalkerState(
        ushort PlayerId,
        WalkerFlags Flags,
        Vector3 Position,
        float YawDegrees,
        float SpeedMs)
    {
        public bool IsActive => (Flags & WalkerFlags.Active) != 0;
        public bool IsCrouching => (Flags & WalkerFlags.Crouching) != 0;
        public bool IsRunning => (Flags & WalkerFlags.Running) != 0;

        public bool IsValidPosition() =>
            float.IsFinite(Position.X) && float.IsFinite(Position.Y) && float.IsFinite(Position.Z)
            && MathF.Abs(Position.X) <= ProtocolLimits.MaxCoordinate
            && MathF.Abs(Position.Y) <= ProtocolLimits.MaxCoordinate
            && MathF.Abs(Position.Z) <= ProtocolLimits.MaxCoordinate;

        public byte[] Encode()
        {
            PacketWriter w = MessageCodec.Begin(MessageType.WalkerState)
                .WriteUInt16(PlayerId)
                .WriteByte((byte)Flags);
            if (!IsActive) return w.ToArray();

            float normYaw = ((YawDegrees % 360f) + 360f) % 360f;
            ushort packedYaw = (ushort)Math.Clamp((int)MathF.Round(normYaw * 100f), 0, 35999);
            byte packedSpeed = (byte)Math.Clamp((int)MathF.Round(MathF.Max(0f, SpeedMs) * 10f), 0, 255);
            return w
                .WriteSingle(Position.X)
                .WriteSingle(Position.Y)
                .WriteSingle(Position.Z)
                .WriteUInt16(packedYaw)
                .WriteByte(packedSpeed)
                .ToArray();
        }

        public static PlayerWalkerState Decode(ReadOnlySpan<byte> packet)
        {
            PacketReader r = MessageCodec.Open(packet, MessageType.WalkerState);
            ushort id = r.ReadUInt16();
            var flags = (WalkerFlags)r.ReadByte();
            if ((flags & WalkerFlags.Active) == 0)
            {
                r.EnsureEnd();
                return new PlayerWalkerState(id, flags, Vector3.Zero, 0f, 0f);
            }

            var pos = new Vector3(r.ReadFiniteSingle(), r.ReadFiniteSingle(), r.ReadFiniteSingle());
            ushort packedYaw = r.ReadUInt16();
            if (packedYaw >= 36000) throw new MalformedPacketException("walker yaw out of range");
            float speed = r.ReadByte() / 10f;
            r.EnsureEnd();
            return new PlayerWalkerState(id, flags, pos, packedYaw / 100f, speed);
        }
    }
}
