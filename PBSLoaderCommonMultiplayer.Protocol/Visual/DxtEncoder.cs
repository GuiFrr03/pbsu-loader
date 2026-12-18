using System;
using System.IO;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using StbImageSharp;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>Textura pronta para o pacote visual: dimensões, codec DXT1/DXT5, contagem de mips e cadeia binária.</summary>
    public sealed record EncodedTexture(int Width, int Height, TextureCodec Codec, int Mips, byte[] Chain, bool HasAlpha);

    /// <summary>
    /// Decodifica imagens PNG/JPG/BMP/TGA sem depender do Unity e comprime em cadeia completa de mipmaps DXT1 (BC1) ou
    /// DXT5 (BC3), gerando arquivos <c>.pbstex</c> idênticos aos da exportação pela GPU. O mp-servidor usa para os pacotes
    /// visuais e o mod, para as pinturas que chegam de outros jogadores (envio à placa de vídeo bem menor que em RGBA).
    /// </summary>
    public static class DxtEncoder
    {
        public const long MaxImageFileBytes = 48L << 20;

        /// <summary>Lê um arquivo de imagem, ajusta para múltiplo de 4 até <see cref="TextureMips.MaxSize"/> e codifica em DXT.</summary>
        public static EncodedTexture EncodeFile(string path, bool forceAlpha = false)
        {
            var info = new FileInfo(path);
            if (!info.Exists) throw new FileNotFoundException("textura não encontrada", path);
            if (info.Length > MaxImageFileBytes) throw new ContentRejectedException($"textura grande demais: {path}");
            return EncodeImageBytes(File.ReadAllBytes(path), forceAlpha);
        }

        public static EncodedTexture EncodeImageBytes(byte[] bytes, bool forceAlpha = false, int maxSide = TextureMips.MaxSize)
        {
            ImageResult decoded = ImageResult.FromMemory(bytes, ColorComponents.RedGreenBlueAlpha);
            if (decoded.Width <= 0 || decoded.Height <= 0)
                throw new ContentRejectedException("imagem inválida para textura");
            // O Unity usa linha 0 embaixo (V=0); StbImageSharp entrega linha 0 no topo.
            byte[] flipped = FlipVertical(decoded.Data, decoded.Width, decoded.Height);
            return EncodeRgba(flipped, decoded.Width, decoded.Height, forceAlpha, maxSide);
        }

        /// <summary>Codifica pixels RGBA com a linha 0 embaixo, como o Unity espera, reduzidos até <paramref name="maxSide"/>.</summary>
        public static EncodedTexture EncodeRgba(byte[] rgba, int srcWidth, int srcHeight, bool forceAlpha = false, int maxSide = TextureMips.MaxSize)
        {
            if (maxSide < TextureMips.MinSize) throw new ArgumentOutOfRangeException(nameof(maxSide));
            float scale = MathF.Min(1f, (float)Math.Min(maxSide, TextureMips.MaxSize) / Math.Max(srcWidth, srcHeight));
            int width = Math.Max(TextureMips.MinSize, ((int)(srcWidth * scale) / 4) * 4);
            int height = Math.Max(TextureMips.MinSize, ((int)(srcHeight * scale) / 4) * 4);

            byte[] level = width == srcWidth && height == srcHeight
                ? rgba
                : ResizeBilinear(rgba, srcWidth, srcHeight, width, height);

            bool hasAlpha = forceAlpha || HasTransparentPixels(level);
            TextureCodec codec = hasAlpha ? TextureCodec.Dxt5 : TextureCodec.Dxt1;
            int mips = TextureMips.MaxMips(width, height);
            long totalBytes = TextureMips.ChainBytes(width, height, codec, mips);
            var chain = new byte[totalBytes];

            int offset = 0;
            int w = width, h = height;
            for (int mip = 0; mip < mips; mip++)
            {
                int mipLen = (int)TextureMips.MipBytes(w, h, codec);
                if (codec == TextureCodec.Dxt1)
                    EncodeLevelDxt1(level, w, h, chain.AsSpan(offset, mipLen));
                else
                    EncodeLevelDxt5(level, w, h, chain.AsSpan(offset, mipLen));
                offset += mipLen;

                if (mip + 1 < mips)
                {
                    int nw = Math.Max(1, w >> 1);
                    int nh = Math.Max(1, h >> 1);
                    level = DownsampleBox(level, w, h, nw, nh);
                    w = nw;
                    h = nh;
                }
            }

            return new EncodedTexture(width, height, codec, mips, chain, hasAlpha);
        }

        static bool HasTransparentPixels(byte[] rgba)
        {
            for (int i = 3; i < rgba.Length; i += 28) // amostra 1 a cada 7 pixels, como o BusCapture
            {
                if (rgba[i] < 250) return true;
            }
            return false;
        }

        static byte[] FlipVertical(byte[] src, int width, int height)
        {
            int stride = width * 4;
            var dst = new byte[src.Length];
            for (int y = 0; y < height; y++)
            {
                Buffer.BlockCopy(src, (height - 1 - y) * stride, dst, y * stride, stride);
            }
            return dst;
        }

        static byte[] ResizeBilinear(byte[] src, int sw, int sh, int dw, int dh)
        {
            var dst = new byte[dw * dh * 4];
            float sx = sw / (float)dw;
            float sy = sh / (float)dh;
            for (int y = 0; y < dh; y++)
            {
                float fy = (y + 0.5f) * sy - 0.5f;
                int y0 = Math.Clamp((int)MathF.Floor(fy), 0, sh - 1);
                int y1 = Math.Min(sh - 1, y0 + 1);
                float ty = Math.Clamp(fy - y0, 0f, 1f);
                for (int x = 0; x < dw; x++)
                {
                    float fx = (x + 0.5f) * sx - 0.5f;
                    int x0 = Math.Clamp((int)MathF.Floor(fx), 0, sw - 1);
                    int x1 = Math.Min(sw - 1, x0 + 1);
                    float tx = Math.Clamp(fx - x0, 0f, 1f);

                    int i00 = (y0 * sw + x0) * 4;
                    int i10 = (y0 * sw + x1) * 4;
                    int i01 = (y1 * sw + x0) * 4;
                    int i11 = (y1 * sw + x1) * 4;
                    int o = (y * dw + x) * 4;
                    for (int c = 0; c < 4; c++)
                    {
                        float top = src[i00 + c] + (src[i10 + c] - src[i00 + c]) * tx;
                        float bot = src[i01 + c] + (src[i11 + c] - src[i01 + c]) * tx;
                        dst[o + c] = (byte)Math.Clamp((int)MathF.Round(top + (bot - top) * ty), 0, 255);
                    }
                }
            }
            return dst;
        }

        static byte[] DownsampleBox(byte[] src, int sw, int sh, int dw, int dh)
        {
            var dst = new byte[dw * dh * 4];
            for (int y = 0; y < dh; y++)
            {
                int sy0 = Math.Min(sh - 1, y * 2);
                int sy1 = Math.Min(sh - 1, sy0 + 1);
                for (int x = 0; x < dw; x++)
                {
                    int sx0 = Math.Min(sw - 1, x * 2);
                    int sx1 = Math.Min(sw - 1, sx0 + 1);
                    int i00 = (sy0 * sw + sx0) * 4;
                    int i10 = (sy0 * sw + sx1) * 4;
                    int i01 = (sy1 * sw + sx0) * 4;
                    int i11 = (sy1 * sw + sx1) * 4;
                    int o = (y * dw + x) * 4;
                    for (int c = 0; c < 4; c++)
                        dst[o + c] = (byte)((src[i00 + c] + src[i10 + c] + src[i01 + c] + src[i11 + c] + 2) >> 2);
                }
            }
            return dst;
        }

        static void EncodeLevelDxt1(byte[] rgba, int width, int height, Span<byte> dst)
        {
            int bxCount = (width + 3) >> 2;
            int byCount = (height + 3) >> 2;
            Span<byte> block = stackalloc byte[64];
            int outOffset = 0;
            for (int by = 0; by < byCount; by++)
            {
                for (int bx = 0; bx < bxCount; bx++)
                {
                    ExtractBlock(rgba, width, height, bx * 4, by * 4, block);
                    EncodeColorBlock(block, dst.Slice(outOffset, 8));
                    outOffset += 8;
                }
            }
        }

        static void EncodeLevelDxt5(byte[] rgba, int width, int height, Span<byte> dst)
        {
            int bxCount = (width + 3) >> 2;
            int byCount = (height + 3) >> 2;
            Span<byte> block = stackalloc byte[64];
            int outOffset = 0;
            for (int by = 0; by < byCount; by++)
            {
                for (int bx = 0; bx < bxCount; bx++)
                {
                    ExtractBlock(rgba, width, height, bx * 4, by * 4, block);
                    EncodeAlphaBlock(block, dst.Slice(outOffset, 8));
                    EncodeColorBlock(block, dst.Slice(outOffset + 8, 8));
                    outOffset += 16;
                }
            }
        }

        static void ExtractBlock(byte[] rgba, int width, int height, int x0, int y0, Span<byte> block)
        {
            for (int py = 0; py < 4; py++)
            {
                int sy = Math.Min(height - 1, y0 + py);
                for (int px = 0; px < 4; px++)
                {
                    int sx = Math.Min(width - 1, x0 + px);
                    int srcOff = (sy * width + sx) * 4;
                    int dstOff = (py * 4 + px) * 4;
                    block[dstOff] = rgba[srcOff];
                    block[dstOff + 1] = rgba[srcOff + 1];
                    block[dstOff + 2] = rgba[srcOff + 2];
                    block[dstOff + 3] = rgba[srcOff + 3];
                }
            }
        }

        // BC1: caixa delimitadora RGB com leve encolhimento (1/16) para reduzir ruído de extremos, 4 cores opacas.
        static void EncodeColorBlock(ReadOnlySpan<byte> block, Span<byte> dst)
        {
            int minR = 255, minG = 255, minB = 255;
            int maxR = 0, maxG = 0, maxB = 0;
            for (int i = 0; i < 64; i += 4)
            {
                int r = block[i], g = block[i + 1], b = block[i + 2];
                if (r < minR) minR = r; if (r > maxR) maxR = r;
                if (g < minG) minG = g; if (g > maxG) maxG = g;
                if (b < minB) minB = b; if (b > maxB) maxB = b;
            }

            int insetR = (maxR - minR) >> 4;
            int insetG = (maxG - minG) >> 4;
            int insetB = (maxB - minB) >> 4;
            minR = Math.Min(255, minR + insetR); maxR = Math.Max(0, maxR - insetR);
            minG = Math.Min(255, minG + insetG); maxG = Math.Max(0, maxG - insetG);
            minB = Math.Min(255, minB + insetB); maxB = Math.Max(0, maxB - insetB);

            ushort c0 = Pack565(maxR, maxG, maxB);
            ushort c1 = Pack565(minR, minG, minB);
            if (c0 < c1) (c0, c1) = (c1, c0);

            dst[0] = (byte)(c0 & 0xFF);
            dst[1] = (byte)(c0 >> 8);
            dst[2] = (byte)(c1 & 0xFF);
            dst[3] = (byte)(c1 >> 8);

            if (c0 == c1)
            {
                dst[4] = dst[5] = dst[6] = dst[7] = 0;
                return;
            }

            Span<int> palR = stackalloc int[4];
            Span<int> palG = stackalloc int[4];
            Span<int> palB = stackalloc int[4];
            Unpack565(c0, out palR[0], out palG[0], out palB[0]);
            Unpack565(c1, out palR[1], out palG[1], out palB[1]);
            palR[2] = (2 * palR[0] + palR[1] + 1) / 3;
            palG[2] = (2 * palG[0] + palG[1] + 1) / 3;
            palB[2] = (2 * palB[0] + palB[1] + 1) / 3;
            palR[3] = (palR[0] + 2 * palR[1] + 1) / 3;
            palG[3] = (palG[0] + 2 * palG[1] + 1) / 3;
            palB[3] = (palB[0] + 2 * palB[1] + 1) / 3;

            uint indices = 0;
            for (int p = 0; p < 16; p++)
            {
                int r = block[p * 4], g = block[p * 4 + 1], b = block[p * 4 + 2];
                int best = 0;
                int bestErr = int.MaxValue;
                for (int k = 0; k < 4; k++)
                {
                    int dr = r - palR[k], dg = g - palG[k], db = b - palB[k];
                    int err = dr * dr + dg * dg + db * db;
                    if (err < bestErr)
                    {
                        bestErr = err;
                        best = k;
                    }
                }
                indices |= (uint)best << (p * 2);
            }

            dst[4] = (byte)(indices & 0xFF);
            dst[5] = (byte)((indices >> 8) & 0xFF);
            dst[6] = (byte)((indices >> 16) & 0xFF);
            dst[7] = (byte)((indices >> 24) & 0xFF);
        }

        // BC3 alfa: 2 extremos + 6 níveis interpolados (3 bits por pixel = 48 bits).
        static void EncodeAlphaBlock(ReadOnlySpan<byte> block, Span<byte> dst)
        {
            byte minA = 255, maxA = 0;
            for (int i = 3; i < 64; i += 4)
            {
                byte a = block[i];
                if (a < minA) minA = a;
                if (a > maxA) maxA = a;
            }
            dst[0] = maxA;
            dst[1] = minA;
            if (maxA == minA)
            {
                dst[2] = dst[3] = dst[4] = dst[5] = dst[6] = dst[7] = 0;
                return;
            }

            Span<int> pal = stackalloc int[8];
            pal[0] = maxA;
            pal[1] = minA;
            for (int k = 1; k <= 6; k++)
                pal[k + 1] = ((7 - k) * maxA + k * minA + 3) / 7;

            ulong bits = 0;
            for (int p = 0; p < 16; p++)
            {
                int a = block[p * 4 + 3];
                int best = 0;
                int bestErr = int.MaxValue;
                for (int k = 0; k < 8; k++)
                {
                    int err = Math.Abs(a - pal[k]);
                    if (err < bestErr)
                    {
                        bestErr = err;
                        best = k;
                    }
                }
                bits |= (ulong)best << (p * 3);
            }

            for (int i = 0; i < 6; i++)
                dst[2 + i] = (byte)((bits >> (i * 8)) & 0xFF);
        }

        static ushort Pack565(int r, int g, int b) =>
            (ushort)(((r >> 3) << 11) | ((g >> 2) << 5) | (b >> 3));

        static void Unpack565(ushort c, out int r, out int g, out int b)
        {
            int r5 = (c >> 11) & 0x1F;
            int g6 = (c >> 5) & 0x3F;
            int b5 = c & 0x1F;
            r = (r5 << 3) | (r5 >> 2);
            g = (g6 << 2) | (g6 >> 4);
            b = (b5 << 3) | (b5 >> 2);
        }
    }
}
