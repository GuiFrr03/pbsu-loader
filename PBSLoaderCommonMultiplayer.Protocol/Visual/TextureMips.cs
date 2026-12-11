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

        /// <summary>
        /// Recorta a cadeia pulando ao menos <paramref name="firstMip"/> mips e continuando até que o maior lado fique em no
        /// máximo <paramref name="maxDimension"/> pixels. Para texturas fora de potência de dois cujo mip seguinte não é múltiplo
        /// de 4, arredonda as dimensões para o múltiplo de 4 do bloco DXT (mesma quantidade de bytes daquele mip) e mantém a
        /// cadeia completa só quando cada mip restante tem o mesmo número de blocos; caso contrário devolve só o mip escolhido.
        /// </summary>
        public static (byte[] Data, int Width, int Height, int Mips) SliceToMaxSize(byte[] chain, int width, int height, TextureCodec codec, int mips,
            int firstMip, int maxDimension)
        {
            Validate(width, height, codec, mips);
            if (chain.LongLength != ChainBytes(width, height, codec, mips)) throw new ContentRejectedException("texture size does not match its mips");
            int skip = 0;
            while (skip + 1 < mips && (skip < firstMip || Math.Max(width >> skip, height >> skip) > maxDimension))
            {
                int nextW = width >> (skip + 1);
                int nextH = height >> (skip + 1);
                if (nextW < MinSize || nextH < MinSize) break;
                skip++;
            }
            if (skip == 0) return ((byte[])chain.Clone(), width, height, mips);

            int rawW = width >> skip;
            int rawH = height >> skip;
            int paddedW = PadToBlock(rawW);
            int paddedH = PadToBlock(rawH);
            long offset = ChainBytes(width, height, codec, skip);
            int remainingMips = mips - skip;

            if (MipsMatchBlocks(rawW, rawH, paddedW, paddedH, codec, remainingMips))
            {
                var data = new byte[chain.LongLength - offset];
                Array.Copy(chain, offset, data, 0, data.LongLength);
                return (data, paddedW, paddedH, remainingMips);
            }

            long singleBytes = MipBytes(paddedW, paddedH, codec);
            var single = new byte[singleBytes];
            Array.Copy(chain, offset, single, 0, singleBytes);
            return (single, paddedW, paddedH, 1);
        }

        static bool IsValidSize(int size) => size >= MinSize && size % 4 == 0;

        static int PadToBlock(int size) => ((size + 3) / 4) * 4;

        static bool MipsMatchBlocks(int rawW, int rawH, int paddedW, int paddedH, TextureCodec codec, int mips)
        {
            if (mips > MaxMips(paddedW, paddedH)) return false;
            for (int level = 0; level < mips; level++)
            {
                if (MipBytes(Math.Max(1, rawW >> level), Math.Max(1, rawH >> level), codec)
                    != MipBytes(Math.Max(1, paddedW >> level), Math.Max(1, paddedH >> level), codec))
                    return false;
            }
            return true;
        }
    }
}
