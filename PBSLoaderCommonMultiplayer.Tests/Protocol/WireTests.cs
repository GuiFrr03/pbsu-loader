using System;
using System.Numerics;
using System.Text;
using PBSLoaderCommonMultiplayer.Protocol.Wire;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Protocol
{
    public class WireTests
    {
        [Fact]
        public void WriterAndReaderRoundTripEveryType()
        {
            byte[] packet = new PacketWriter()
                .WriteByte(7).WriteSByte(-3).WriteUInt16(65000).WriteUInt32(4_000_000_000)
                .WriteSingle(1.5f).WriteBytes(new byte[] { 9, 8 }).WriteString("ônibus", 20).ToArray();

            var r = new PacketReader(packet);
            Assert.Equal(7, r.ReadByte());
            Assert.Equal(-3, r.ReadSByte());
            Assert.Equal(65000, r.ReadUInt16());
            Assert.Equal(4_000_000_000u, r.ReadUInt32());
            Assert.Equal(1.5f, r.ReadFiniteSingle());
            Assert.Equal(new byte[] { 9, 8 }, r.ReadBytes(2));
            Assert.Equal("ônibus", r.ReadString(20));
            r.EnsureEnd();
        }

        [Fact]
        public void TruncatedPacketIsMalformed()
        {
            Assert.Throws<MalformedPacketException>(() => new PacketReader(new byte[] { 1 }).ReadUInt32());
        }

        [Fact]
        public void NegativeByteCountIsMalformed()
        {
            Assert.Throws<MalformedPacketException>(() => new PacketReader(new byte[] { 1 }).ReadBytes(-1));
        }

        [Fact]
        public void StringLongerThanLimitIsMalformed()
        {
            byte[] packet = new PacketWriter().WriteString("abcdef", 10).ToArray();
            Assert.Throws<MalformedPacketException>(() => new PacketReader(packet).ReadString(5));
        }

        [Fact]
        public void InvalidUtf8IsMalformed()
        {
            Assert.Throws<MalformedPacketException>(() => new PacketReader(new byte[] { 2, 0xC3, 0x28 }).ReadString(10));
        }

        [Theory]
        [InlineData(float.NaN)]
        [InlineData(float.PositiveInfinity)]
        public void NonFiniteFloatIsMalformed(float value)
        {
            byte[] packet = new PacketWriter().WriteSingle(value).ToArray();
            Assert.Throws<MalformedPacketException>(() => new PacketReader(packet).ReadFiniteSingle());
        }

        [Fact]
        public void TrailingBytesAreMalformed()
        {
            var reader = new PacketReader(new byte[] { 1, 2 });
            reader.ReadByte();
            Assert.Equal(1, reader.Remaining);
            try
            {
                reader.EnsureEnd();
                Assert.Fail("expected MalformedPacketException");
            }
            catch (MalformedPacketException)
            {
            }
        }

        [Fact]
        public void WriterRefusesTextOverItsLimit()
        {
            Assert.Throws<ArgumentException>(() => new PacketWriter().WriteString(new string('a', 11), 10));
            Assert.Throws<ArgumentException>(() => new PacketWriter().WriteString(new string('a', 300), 1000));
        }

        [Fact]
        public void WriterLengthCountsBytes()
        {
            Assert.Equal(Encoding.UTF8.GetByteCount("é") + 1, new PacketWriter().WriteString("é", 10).Length);
        }

        [Fact]
        public void RotationSurvivesPackingWithinAQuarterOfADegree()
        {
            var random = new Random(42);
            for (int i = 0; i < 2000; i++)
            {
                var q = Quaternion.Normalize(new Quaternion(
                    (float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 2 - 1,
                    (float)random.NextDouble() * 2 - 1, (float)random.NextDouble() * 2 - 1));
                Quaternion back = CompactEncoding.UnpackRotation(CompactEncoding.PackRotation(q));
                float dot = Math.Abs(Quaternion.Dot(q, back));
                float angleDegrees = 2f * MathF.Acos(Math.Min(1f, dot)) * 180f / MathF.PI;
                Assert.True(angleDegrees < 0.25f, $"{q} -> {back}: {angleDegrees}°");
            }
        }

        [Fact]
        public void DegenerateRotationPacksAsIdentity()
        {
            Assert.Equal(Quaternion.Identity, CompactEncoding.UnpackRotation(CompactEncoding.PackRotation(new Quaternion(float.NaN, 0, 0, 0))));
            Assert.Equal(Quaternion.Identity, CompactEncoding.UnpackRotation(CompactEncoding.PackRotation(default)));
        }

        [Fact]
        public void HalfPrecisionKeepsVelocity()
        {
            Assert.Equal(12.5f, CompactEncoding.FromHalfBits(CompactEncoding.ToHalfBits(12.5f)));
            Assert.InRange(CompactEncoding.FromHalfBits(CompactEncoding.ToHalfBits(27.77f)), 27.7f, 27.8f);
        }
    }
}
