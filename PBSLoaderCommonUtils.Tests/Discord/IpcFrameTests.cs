using System.IO;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonUtils.Discord;
using Xunit;

namespace PBSLoaderCommonUtils.Tests.Discord
{
    public class IpcFrameTests
    {
        [Fact]
        public async Task EncodedFrameReadsBack()
        {
            byte[] frame = IpcFrame.Encode(IpcOpcode.Frame, "{\"a\":\"ônibus\"}");

            var (ok, opcode, json) = await IpcFrame.ReadAsync(new MemoryStream(frame), CancellationToken.None);

            Assert.True(ok);
            Assert.Equal(IpcOpcode.Frame, opcode);
            Assert.Equal("{\"a\":\"ônibus\"}", json);
        }

        [Fact]
        public void HeaderIsLittleEndianOpcodeThenLength()
        {
            byte[] frame = IpcFrame.Encode(IpcOpcode.Handshake, "{}");

            Assert.Equal(new byte[] { 0, 0, 0, 0, 2, 0, 0, 0 }, frame[..8]);
        }

        [Fact]
        public async Task EmptyStreamMeansTheDiscordClosedThePipe()
        {
            var (ok, _, _) = await IpcFrame.ReadAsync(new MemoryStream(), CancellationToken.None);

            Assert.False(ok);
        }

        [Fact]
        public async Task FrameCutInTheMiddleIsAnError()
        {
            byte[] frame = IpcFrame.Encode(IpcOpcode.Frame, "{\"abc\":1}");

            await Assert.ThrowsAsync<EndOfStreamException>(() => IpcFrame.ReadAsync(new MemoryStream(frame[..^2]), CancellationToken.None));
        }

        [Fact]
        public async Task AbsurdLengthIsRejectedBeforeAllocating()
        {
            byte[] header = { 1, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0x7F };

            await Assert.ThrowsAsync<InvalidDataException>(() => IpcFrame.ReadAsync(new MemoryStream(header), CancellationToken.None));
        }

        [Fact]
        public async Task UnknownOpcodeIsRejected()
        {
            byte[] header = { 9, 0, 0, 0, 0, 0, 0, 0 };

            await Assert.ThrowsAsync<InvalidDataException>(() => IpcFrame.ReadAsync(new MemoryStream(header), CancellationToken.None));
        }

        [Fact]
        public void PayloadOverTheLimitCannotBeEncoded()
        {
            Assert.Throws<InvalidDataException>(() => IpcFrame.Encode(IpcOpcode.Frame, new string('x', IpcFrame.MaxPayload + 1)));
        }
    }
}
