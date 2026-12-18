using System;
using System.IO;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using StbImageSharp;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>RGBA32 com a cadeia inteira de mips, linha 0 embaixo, no formato que o <c>LoadRawTextureData</c> do Unity espera.</summary>
    public sealed class DecodedTexture
    {
        public DecodedTexture(int width, int height, byte[] chain)
        {
            Width = width;
            Height = height;
            Chain = chain;
        }

        public int Width { get; }
        public int Height { get; }
        public byte[] Chain { get; }
    }

    /// <summary>
    /// Decodifica PNG/JPG fora da thread principal. O <c>ImageConversion.LoadImage</c> do Unity faz decodificação, mips e
    /// envio num passo só na thread principal, e uma pintura grande trava o quadro por dezenas de ms.
    /// </summary>
    public static class TextureDecoder
    {
        const int BytesPerPixel = 4;

        /// <summary>
        /// Teto de pixels decodificados (64 MB em RGBA32). Um PNG de cor lisa pequeno no disco pode declarar 16384²,
        /// que pediria 1 GB só para os pixels.
        /// </summary>
        public const long MaxDecodedPixels = 4096L * 4096;

        /// <summary>Lança <see cref="ContentRejectedException"/> se o cabeçalho declarar mais que <see cref="MaxDecodedPixels"/>.</summary>
        public static DecodedTexture Decode(byte[] encoded, int maxSide)
        {
            ArgumentNullException.ThrowIfNull(encoded);
            RejectHugeHeader(encoded);
            ImageResult image = ImageResult.FromMemory(encoded, ColorComponents.RedGreenBlueAlpha);
            return FromRgba(image.Data, image.Width, image.Height, maxSide);
        }

        /// <summary>
        /// Como <see cref="Decode"/>, mas comprimido em DXT1 (sem transparência) ou DXT5. Mais lento aqui, na thread de
        /// trabalho, e de 4 a 8 vezes menor para enviar à placa de vídeo na thread principal.
        /// </summary>
        public static EncodedTexture DecodeCompressed(byte[] encoded, int maxSide)
        {
            ArgumentNullException.ThrowIfNull(encoded);
            RejectHugeHeader(encoded);
            return DxtEncoder.EncodeImageBytes(encoded, maxSide: maxSide);
        }

        static void RejectHugeHeader(byte[] encoded)
        {
            using var header = new MemoryStream(encoded, writable: false);
            ImageInfo? info = ImageInfo.FromStream(header);
            if (info is { } known && (long)known.Width * known.Height > MaxDecodedPixels)
                throw new ContentRejectedException("image too large to decode");
        }

        /// <summary>
        /// <paramref name="topDownRgba"/> vem com a linha 0 no topo, como sai de um decodificador de imagem. O nível 0 é
        /// reduzido à metade até nenhum lado passar de <paramref name="maxSide"/>.
        /// </summary>
        public static DecodedTexture FromRgba(byte[] topDownRgba, int width, int height, int maxSide)
        {
            ArgumentNullException.ThrowIfNull(topDownRgba);
            if (width < 1 || height < 1) throw new ArgumentOutOfRangeException(nameof(width), "empty image");
            if (maxSide < 1) throw new ArgumentOutOfRangeException(nameof(maxSide));
            if (topDownRgba.Length != (long)width * height * BytesPerPixel) throw new ArgumentException("pixel count mismatch", nameof(topDownRgba));

            byte[] level = topDownRgba;
            while (width > maxSide || height > maxSide) level = Halve(level, ref width, ref height);
            level = FlipRows(level, width, height);

            int baseWidth = width, baseHeight = height;
            int mips = TextureMips.MaxMips(width, height);
            var chain = new byte[ChainBytes(width, height, mips)];
            int offset = 0;
            for (int mip = 0; mip < mips; mip++)
            {
                if (mip > 0) level = Halve(level, ref width, ref height);
                Buffer.BlockCopy(level, 0, chain, offset, level.Length);
                offset += level.Length;
            }
            return new DecodedTexture(baseWidth, baseHeight, chain);
        }

        static long ChainBytes(int width, int height, int mips)
        {
            long total = 0;
            for (int mip = 0; mip < mips; mip++)
                total += (long)Math.Max(1, width >> mip) * Math.Max(1, height >> mip) * BytesPerPixel;
            return total;
        }

        static byte[] FlipRows(byte[] source, int width, int height)
        {
            int stride = width * BytesPerPixel;
            var flipped = new byte[source.Length];
            for (int y = 0; y < height; y++)
                Buffer.BlockCopy(source, y * stride, flipped, (height - 1 - y) * stride, stride);
            return flipped;
        }

        // Média 2x2 com as mesmas dimensões que o Unity dá aos mips (metade arredondada para baixo, mínimo 1); em lado
        // ímpar a última coluna ou linha repete o vizinho.
        static byte[] Halve(byte[] source, ref int width, ref int height)
        {
            int sourceWidth = width, sourceHeight = height;
            int targetWidth = Math.Max(1, sourceWidth / 2), targetHeight = Math.Max(1, sourceHeight / 2);
            var target = new byte[targetWidth * targetHeight * BytesPerPixel];
            for (int y = 0; y < targetHeight; y++)
            {
                int row0 = Math.Min(2 * y, sourceHeight - 1) * sourceWidth;
                int row1 = Math.Min(2 * y + 1, sourceHeight - 1) * sourceWidth;
                for (int x = 0; x < targetWidth; x++)
                {
                    int col0 = Math.Min(2 * x, sourceWidth - 1);
                    int col1 = Math.Min(2 * x + 1, sourceWidth - 1);
                    int a = (row0 + col0) * BytesPerPixel, b = (row0 + col1) * BytesPerPixel;
                    int c = (row1 + col0) * BytesPerPixel, d = (row1 + col1) * BytesPerPixel;
                    int o = (y * targetWidth + x) * BytesPerPixel;
                    for (int channel = 0; channel < BytesPerPixel; channel++)
                        target[o + channel] = (byte)((source[a + channel] + source[b + channel] + source[c + channel] + source[d + channel] + 2) >> 2);
                }
            }
            width = targetWidth;
            height = targetHeight;
            return target;
        }
    }
}
