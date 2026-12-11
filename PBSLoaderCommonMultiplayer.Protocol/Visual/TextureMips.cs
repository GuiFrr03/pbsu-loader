using System;
using PBSLoaderCommonMultiplayer.Protocol.Content;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>Compressão de GPU das texturas do pacote. O Unity as carrega direto, sem decodificar.</summary>
    public enum TextureCodec
    {
        Dxt1 = 1,
        Dxt5 = 2,
    }

    /// <summary>
    /// O <c>.pbstex</c> é só a cadeia de mips em blocos de 4×4 pixels, do maior para o menor, como o
    /// <c>Texture2D.GetRawTextureData</c> devolve. Largura, altura e mips ficam no <c>pacote.json</c>.
    /// </summary>
    public static class TextureMips
    {
        public const string Extension = ".pbstex";
        public const int MaxSize = 2048;
        public const int MinSize = 4;

        public static int BlockBytes(TextureCodec codec) => codec == TextureCodec.Dxt1 ? 8 : 16;

        public static long MipBytes(int width, int height, TextureCodec codec) =>
            (long)Math.Max(1, (width + 3) / 4) * Math.Max(1, (height + 3) / 4) * BlockBytes(codec);

        public static int MaxMips(int width, int height)
        {
            int mips = 1;
            for (int size = Math.Max(width, height); size > 1; size /= 2) mips++;
            return mips;
        }

        public static long ChainBytes(int width, int height, TextureCodec codec, int mips)
        {
            long total = 0;
            for (int level = 0; level < mips; level++)
                total += MipBytes(Math.Max(1, width >> level), Math.Max(1, height >> level), codec);
            return total;
        }

        /// <summary>Confere dimensões e mips; lança <see cref="ContentRejectedException"/>.</summary>
        public static void Validate(int width, int height, TextureCodec codec, int mips)
        {
            if (codec != TextureCodec.Dxt1 && codec != TextureCodec.Dxt5) throw new ContentRejectedException("unknown texture codec");
            if (width < MinSize || height < MinSize || width > MaxSize || height > MaxSize || width % 4 != 0 || height % 4 != 0)
                throw new ContentRejectedException("bad texture size");
            if (mips < 1 || mips > MaxMips(width, height)) throw new ContentRejectedException("bad mip count");
        }

        /// <summary>
        /// Recorta a cadeia a partir do mip <paramref name="firstMip"/>, para um LOD com textura menor sem recomprimir. Só
        /// desce enquanto o mip seguinte continua válido (múltiplo de 4, ao menos <see cref="MinSize"/>), então pode parar antes.
        /// </summary>
        public static (byte[] Data, int Width, int Height, int Mips) Slice(byte[] chain, int width, int height, TextureCodec codec, int mips,
            int firstMip)
        {
            Validate(width, height, codec, mips);
            if (chain.LongLength != ChainBytes(width, height, codec, mips)) throw new ContentRejectedException("texture size does not match its mips");
            int skip = 0;
            while (skip < firstMip && skip + 1 < mips && IsValidSize(width >> (skip + 1)) && IsValidSize(height >> (skip + 1))) skip++;
            long offset = ChainBytes(width, height, codec, skip);
            var data = new byte[chain.LongLength - offset];
            Array.Copy(chain, offset, data, 0, data.LongLength);
            return (data, width >> skip, height >> skip, mips - skip);
        }

        static bool IsValidSize(int size) => size >= MinSize && size % 4 == 0;
    }
}
