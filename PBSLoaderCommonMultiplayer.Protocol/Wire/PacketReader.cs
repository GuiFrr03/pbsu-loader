using System;
using System.Buffers.Binary;
using System.Text;

namespace PBSLoaderCommonMultiplayer.Protocol.Wire
{
    /// <summary>Lançada quando o pacote vem cortado, grande demais ou com valor inválido.</summary>
    public sealed class MalformedPacketException : Exception
    {
        /// <summary>Cria a exceção com um motivo curto, de uso interno (nunca vai para o par).</summary>
        public MalformedPacketException(string reason) : base(reason) { }
    }

    /// <summary>Leitor little-endian com conferência de limites sobre um pacote recebido.</summary>
    public ref struct PacketReader
    {
        readonly ReadOnlySpan<byte> _data;
        int _position;

        public PacketReader(ReadOnlySpan<byte> data)
        {
            _data = data;
            _position = 0;
        }

        public int Remaining => _data.Length - _position;

        ReadOnlySpan<byte> Take(int count)
        {
            if (count < 0 || count > Remaining) throw new MalformedPacketException("truncated");
            ReadOnlySpan<byte> slice = _data.Slice(_position, count);
            _position += count;
            return slice;
        }

        public byte ReadByte() => Take(1)[0];

        public sbyte ReadSByte() => unchecked((sbyte)Take(1)[0]);

        public ushort ReadUInt16() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));

        public uint ReadUInt32() => BinaryPrimitives.ReadUInt32LittleEndian(Take(4));

        /// <summary>Lê um float de 32 bits; NaN e infinito são recusados.</summary>
        public float ReadFiniteSingle()
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(Take(4));
            if (!float.IsFinite(value)) throw new MalformedPacketException("non-finite float");
            return value;
        }

        public byte[] ReadBytes(int count) => Take(count).ToArray();

        /// <summary>Lê um texto UTF-8 com prefixo de tamanho de 1 byte, limitado a <paramref name="maxBytes"/>.</summary>
        public string ReadString(int maxBytes)
        {
            int length = ReadByte();
            if (length > maxBytes) throw new MalformedPacketException("string too long");
            ReadOnlySpan<byte> bytes = Take(length);
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                throw new MalformedPacketException("invalid utf-8");
            }
        }

        /// <summary>Falha se sobrar byte, para nenhum pacote carregar dados escondidos no fim.</summary>
        public void EnsureEnd()
        {
            if (Remaining != 0) throw new MalformedPacketException("trailing bytes");
        }
    }
}
