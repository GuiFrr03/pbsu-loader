using System;
using System.IO.Compression;

namespace PBSLoaderCommonMultiplayer.Protocol.Content
{
    /// <summary>
    /// Forma guardada de um bloco: 1 byte de codec e o conteúdo. Brotli só quando fica menor; PNG e OGG já vêm
    /// comprimidos e quase sempre vão crus.
    /// </summary>
    public static class ChunkCodec
    {
        public const byte Raw = 0;
        public const byte Brotli = 1;

        // Medido em mods reais (ADR-MP2): a qualidade 9 deixa o pacote só 0,3% menor e o preparar 2,5 a 4 vezes mais lento.
        const int BrotliQuality = 5;
        const int BrotliWindowBits = 22;

        public static byte[] Encode(ReadOnlySpan<byte> raw)
        {
            byte[] compressed = new byte[1 + BrotliEncoder.GetMaxCompressedLength(raw.Length)];
            if (BrotliEncoder.TryCompress(raw, compressed.AsSpan(1), out int written, BrotliQuality, BrotliWindowBits) && written < raw.Length)
            {
                compressed[0] = Brotli;
                return compressed.AsSpan(0, 1 + written).ToArray();
            }
            byte[] stored = new byte[1 + raw.Length];
            stored[0] = Raw;
            raw.CopyTo(stored.AsSpan(1));
            return stored;
        }

        /// <summary>
        /// Comprime e descomprime um bloco pequeno. Lança se o Brotli nativo faltar no runtime (o .NET embutido do
        /// MelonLoader, no cliente) ou se a volta não conferir.
        /// </summary>
        public static void VerifyRuntime()
        {
            byte[] raw = new byte[4096];
            byte[] stored = Encode(raw);
            if (stored[0] != Brotli) throw new ContentIntegrityException("brotli did not compress a zero block");
            Decode(stored, new ManifestChunk(ContentHash.Of(raw), raw.Length, stored.Length));
        }

        /// <summary>
        /// Conteúdo cru do bloco, conferido contra o manifesto. A saída nunca passa de <see cref="ManifestChunk.Size"/>,
        /// o que barra bomba de descompressão. Lança <see cref="ContentIntegrityException"/> se não conferir.
        /// </summary>
        public static byte[] Decode(ReadOnlySpan<byte> stored, ManifestChunk chunk)
        {
            if (stored.Length != chunk.StoredSize) throw new ContentIntegrityException("stored chunk size differs from the manifest");
            byte[] raw = new byte[chunk.Size];
            ReadOnlySpan<byte> payload = stored.Slice(1);
            switch (stored[0])
            {
                case Raw:
                    if (payload.Length != chunk.Size) throw new ContentIntegrityException("raw chunk has the wrong size");
                    payload.CopyTo(raw);
                    break;
                case Brotli:
                    if (!BrotliDecoder.TryDecompress(payload, raw, out int written) || written != chunk.Size)
                        throw new ContentIntegrityException("chunk does not decompress to the expected size");
                    break;
                default:
                    throw new ContentIntegrityException("unknown chunk codec");
            }
            if (ContentHash.Of(raw) != chunk.Sha256) throw new ContentIntegrityException("chunk hash mismatch");
            return raw;
        }
    }
}
