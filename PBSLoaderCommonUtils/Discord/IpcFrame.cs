using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PBSLoaderCommonUtils.Discord
{
    internal enum IpcOpcode { Handshake = 0, Frame = 1, Close = 2, Ping = 3, Pong = 4 }

    /// <summary>Quadro do pipe do Discord: opcode e tamanho em int32 little-endian, depois o JSON em UTF-8.</summary>
    internal static class IpcFrame
    {
        internal const int HeaderSize = 8;
        // O Discord manda quadros pequenos; um tamanho absurdo só pode ser lixo no pipe.
        internal const int MaxPayload = 64 * 1024;

        internal static byte[] Encode(IpcOpcode opcode, string json)
        {
            byte[] payload = Encoding.UTF8.GetBytes(json);
            if (payload.Length > MaxPayload) throw new InvalidDataException("Quadro grande demais para o Discord.");
            byte[] frame = new byte[HeaderSize + payload.Length];
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(0, 4), (int)opcode);
            BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4, 4), payload.Length);
            payload.CopyTo(frame, HeaderSize);
            return frame;
        }

        /// <summary>Lê um quadro inteiro. Devolve false quando o pipe fechou antes do começo de um quadro.</summary>
        internal static async Task<(bool Ok, IpcOpcode Opcode, string Json)> ReadAsync(Stream stream, CancellationToken token)
        {
            byte[] header = new byte[HeaderSize];
            if (!await FillAsync(stream, header, token).ConfigureAwait(false)) return (false, default, "");
            int opcode = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(0, 4));
            int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4, 4));
            if (opcode < 0 || opcode > (int)IpcOpcode.Pong || length < 0 || length > MaxPayload)
                throw new InvalidDataException("Quadro inválido no pipe do Discord.");
            byte[] payload = new byte[length];
            if (!await FillAsync(stream, payload, token).ConfigureAwait(false)) throw new EndOfStreamException("Pipe do Discord fechou no meio de um quadro.");
            return (true, (IpcOpcode)opcode, Encoding.UTF8.GetString(payload));
        }

        // Falso só quando o fim do fluxo vem antes do primeiro byte.
        static async Task<bool> FillAsync(Stream stream, byte[] buffer, CancellationToken token)
        {
            int read = 0;
            while (read < buffer.Length)
            {
                int n = await stream.ReadAsync(buffer, read, buffer.Length - read, token).ConfigureAwait(false);
                if (n == 0)
                {
                    if (read == 0) return false;
                    throw new EndOfStreamException("Pipe do Discord fechou no meio de um quadro.");
                }
                read += n;
            }
            return true;
        }
    }
}
