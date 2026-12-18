using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public sealed class TextureDecoderTests
    {
        static byte[] Pixel(byte r, byte g, byte b, byte a) => new[] { r, g, b, a };

        static byte[] Solid(int width, int height, byte value) => Enumerable.Repeat(value, width * height * 4).ToArray();

        static byte[] Mip(DecodedTexture texture, int mip)
        {
            int offset = 0;
            for (int i = 0; i < mip; i++)
                offset += Math.Max(1, texture.Width >> i) * Math.Max(1, texture.Height >> i) * 4;
            int length = Math.Max(1, texture.Width >> mip) * Math.Max(1, texture.Height >> mip) * 4;
            return texture.Chain.Skip(offset).Take(length).ToArray();
        }

        [Fact]
        public void RowsComeOutBottomUpAsUnityExpects()
        {
            byte[] topDown = Pixel(255, 0, 0, 255).Concat(Pixel(0, 0, 255, 255)).ToArray();

            DecodedTexture texture = TextureDecoder.FromRgba(topDown, 1, 2, 2048);

            Assert.Equal(Pixel(0, 0, 255, 255), Mip(texture, 0).Take(4).ToArray());
            Assert.Equal(Pixel(255, 0, 0, 255), Mip(texture, 0).Skip(4).ToArray());
        }

        [Fact]
        public void ChainHoldsEveryMipDownToOnePixel()
        {
            DecodedTexture texture = TextureDecoder.FromRgba(Solid(6, 3, 10), 6, 3, 2048);

            Assert.Equal(6, texture.Width);
            Assert.Equal(3, texture.Height);
            // 6x3, 3x1, 1x1: as mesmas dimensões que o Unity aloca com mipChain = true.
            Assert.Equal((18 + 3 + 1) * 4, texture.Chain.Length);
            Assert.Equal(3, TextureMips.MaxMips(6, 3));
            Assert.All(texture.Chain, b => Assert.Equal(10, b));
        }

        [Fact]
        public void MipsAverageFourNeighbours()
        {
            byte[] topDown = Pixel(0, 0, 0, 0).Concat(Pixel(100, 100, 100, 100))
                .Concat(Pixel(200, 200, 200, 200)).Concat(Pixel(255, 255, 255, 255)).ToArray();

            DecodedTexture texture = TextureDecoder.FromRgba(topDown, 2, 2, 2048);

            Assert.Equal(Pixel(139, 139, 139, 139), Mip(texture, 1));
        }

        [Fact]
        public void OddEdgeRepeatsTheLastColumn()
        {
            byte[] topDown = Pixel(0, 0, 0, 0).Concat(Pixel(40, 40, 40, 40)).Concat(Pixel(200, 200, 200, 200)).ToArray();

            DecodedTexture texture = TextureDecoder.FromRgba(topDown, 3, 1, 2048);

            Assert.Equal(Pixel(20, 20, 20, 20), Mip(texture, 1));
        }

        [Fact]
        public void BaseLevelIsHalvedUntilItFitsTheLimit()
        {
            DecodedTexture texture = TextureDecoder.FromRgba(Solid(140, 80, 77), 140, 80, 64);

            Assert.Equal(35, texture.Width);
            Assert.Equal(20, texture.Height);
            Assert.Equal(77, texture.Chain[0]);
        }

        [Theory]
        [InlineData(0, 1, 2048)]
        [InlineData(1, 0, 2048)]
        [InlineData(1, 1, 0)]
        public void RejectsEmptyImagesAndLimits(int width, int height, int maxSide)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => TextureDecoder.FromRgba(new byte[4], width, height, maxSide));
        }

        [Fact]
        public void RejectsPixelBufferOfTheWrongSize()
        {
            Assert.Throws<ArgumentException>(() => TextureDecoder.FromRgba(new byte[5], 1, 1, 2048));
            Assert.Throws<ArgumentNullException>(() => TextureDecoder.FromRgba(null!, 1, 1, 2048));
            Assert.Throws<ArgumentNullException>(() => TextureDecoder.Decode(null!, 2048));
        }

        [Fact]
        public void DecodesARealPng()
        {
            byte[] png = Png(2, 1, Pixel(255, 0, 0, 255).Concat(Pixel(0, 255, 0, 128)).ToArray());

            DecodedTexture texture = TextureDecoder.Decode(png, 2048);

            Assert.Equal(2, texture.Width);
            Assert.Equal(1, texture.Height);
            Assert.Equal(Pixel(255, 0, 0, 255).Concat(Pixel(0, 255, 0, 128)), Mip(texture, 0));
        }

        [Fact]
        public void BrokenFileThrowsSoTheCallerCanFallBack()
        {
            Assert.ThrowsAny<Exception>(() => TextureDecoder.Decode(Encoding.ASCII.GetBytes("não é imagem"), 2048));
        }

        [Fact]
        public void HeaderAboveThePixelBudgetIsRefusedBeforeDecoding()
        {
            byte[] png = Png(5000, 4000, Array.Empty<byte>(), rows: 0);

            Assert.Throws<PBSLoaderCommonMultiplayer.Protocol.Content.ContentRejectedException>(() => TextureDecoder.Decode(png, 2048));
        }

        // PNG RGBA de 8 bits sem filtro, montado à mão para não depender de um codificador nos testes.
        [Fact]
        public void CompressedPaintIsDxt1WithTheFullMipChainWhenOpaque()
        {
            byte[] rgba = Solid(64, 32, 200);
            for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;

            EncodedTexture texture = TextureDecoder.DecodeCompressed(Png(64, 32, rgba), 2048);

            Assert.Equal(TextureCodec.Dxt1, texture.Codec);
            Assert.Equal((64, 32), (texture.Width, texture.Height));
            Assert.Equal(TextureMips.MaxMips(64, 32), texture.Mips);
            Assert.Equal(TextureMips.ChainBytes(64, 32, TextureCodec.Dxt1, texture.Mips), texture.Chain.Length);
            // Um oitavo do RGBA no nível 0: é o que deixa o envio à placa de vídeo barato.
            Assert.Equal(64 * 32 / 2, (int)TextureMips.MipBytes(64, 32, TextureCodec.Dxt1));
        }

        [Fact]
        public void CompressedPaintWithTransparencyIsDxt5AndRespectsTheSideLimit()
        {
            byte[] rgba = Solid(256, 128, 120);
            for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 60;

            EncodedTexture texture = TextureDecoder.DecodeCompressed(Png(256, 128, rgba), 64);

            Assert.Equal(TextureCodec.Dxt5, texture.Codec);
            Assert.Equal((64, 32), (texture.Width, texture.Height));
        }

        [Fact]
        public void CompressedDecodeRefusesHugeHeadersToo()
        {
            byte[] png = Png(8192, 4096, Array.Empty<byte>(), rows: 0);

            Assert.Throws<PBSLoaderCommonMultiplayer.Protocol.Content.ContentRejectedException>(() => TextureDecoder.DecodeCompressed(png, 2048));
        }

        static byte[] Png(int width, int height, byte[] rgba, int? rows = null)
        {
            using var output = new MemoryStream();
            output.Write(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A });
            var header = new byte[13];
            WriteBigEndian(header, 0, (uint)width);
            WriteBigEndian(header, 4, (uint)height);
            header[8] = 8;
            header[9] = 6;
            Chunk(output, "IHDR", header);
            using var raw = new MemoryStream();
            for (int y = 0; y < (rows ?? height); y++)
            {
                raw.WriteByte(0);
                raw.Write(rgba, y * width * 4, width * 4);
            }
            using var compressed = new MemoryStream();
            using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
                zlib.Write(raw.ToArray());
            Chunk(output, "IDAT", compressed.ToArray());
            Chunk(output, "IEND", Array.Empty<byte>());
            return output.ToArray();
        }

        static void Chunk(Stream output, string type, byte[] data)
        {
            var length = new byte[4];
            WriteBigEndian(length, 0, (uint)data.Length);
            output.Write(length);
            byte[] typeAndData = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
            output.Write(typeAndData);
            var crc = new byte[4];
            WriteBigEndian(crc, 0, Crc32(typeAndData));
            output.Write(crc);
        }

        static void WriteBigEndian(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }

        static uint Crc32(byte[] data)
        {
            uint crc = 0xFFFFFFFF;
            foreach (byte b in data)
            {
                crc ^= b;
                for (int k = 0; k < 8; k++) crc = (crc & 1) != 0 ? 0xEDB88320 ^ (crc >> 1) : crc >> 1;
            }
            return ~crc;
        }
    }
}
