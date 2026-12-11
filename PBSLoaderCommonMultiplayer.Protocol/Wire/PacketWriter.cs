using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace PBSLoaderCommonMultiplayer.Protocol.Wire
{
    /// <summary>Escritor little-endian que monta um pacote.</summary>
    public sealed class PacketWriter
    {
        readonly MemoryStream _stream = new();
        readonly byte[] _scratch = new byte[4];

        public int Length => (int)_stream.Length;

        public PacketWriter WriteByte(byte value)
        {
            _stream.WriteByte(value);
            return this;
        }

        public PacketWriter WriteSByte(sbyte value) => WriteByte(unchecked((byte)value));

        public PacketWriter WriteUInt16(ushort value)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(_scratch, value);
            _stream.Write(_scratch, 0, 2);
            return this;
        }

        public PacketWriter WriteUInt32(uint value)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(_scratch, value);
            _stream.Write(_scratch, 0, 4);
            return this;
        }

        public PacketWriter WriteSingle(float value)
        {
            BinaryPrimitives.WriteSingleLittleEndian(_scratch, value);
            _stream.Write(_scratch, 0, 4);
            return this;
        }

        /// <summary>Escreve bytes crus, sem prefixo de tamanho.</summary>
        public PacketWriter WriteBytes(ReadOnlySpan<byte> bytes)
        {
            _stream.Write(bytes);
            return this;
        }

        /// <summary>Escreve um texto UTF-8 com prefixo de tamanho de 1 byte; texto maior é erro de programação.</summary>
        public PacketWriter WriteString(string value, int maxBytes)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(value);
            if (bytes.Length > maxBytes || bytes.Length > byte.MaxValue)
                throw new ArgumentException($"string longer than {maxBytes} bytes", nameof(value));
            _stream.WriteByte((byte)bytes.Length);
            _stream.Write(bytes, 0, bytes.Length);
            return this;
        }

        /// <summary>Devolve uma cópia do pacote.</summary>
        public byte[] ToArray() => _stream.ToArray();
    }
}
