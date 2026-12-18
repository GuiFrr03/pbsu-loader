using System;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PBSLoaderCommonUtils.Discord;
using Xunit;

namespace PBSLoaderCommonUtils.Tests.Discord
{
    public class DiscordIpcClientTests : IDisposable
    {
        static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);
        readonly string _prefix = "pbsu-test-" + Guid.NewGuid().ToString("N") + "-";
        readonly DiscordIpcClient _client;

        public DiscordIpcClientTests()
        {
            _client = new DiscordIpcClient("42", _ => { }, _prefix, TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(50));
        }

        // Discord de mentira: aceita uma conexão em discord-ipc-0, faz o handshake e entrega os comandos recebidos.
        sealed class FakeDiscord : IDisposable
        {
            readonly NamedPipeServerStream _pipe;
            internal Stream Pipe => _pipe;
            internal FakeDiscord(string prefix) =>
                _pipe = new NamedPipeServerStream(prefix + "0", PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

            internal async Task<string> AcceptAndHandshakeAsync()
            {
                await _pipe.WaitForConnectionAsync(new CancellationTokenSource(Wait).Token);
                var (_, opcode, hello) = await IpcFrame.ReadAsync(_pipe, new CancellationTokenSource(Wait).Token);
                Assert.Equal(IpcOpcode.Handshake, opcode);
                await SendAsync(IpcOpcode.Frame, "{\"cmd\":\"DISPATCH\",\"evt\":\"READY\",\"data\":{}}");
                return hello;
            }

            internal Task SendAsync(IpcOpcode opcode, string json)
            {
                byte[] frame = IpcFrame.Encode(opcode, json);
                return _pipe.WriteAsync(frame, 0, frame.Length);
            }

            internal async Task<JsonElement> ReadCommandAsync()
            {
                var (ok, _, json) = await IpcFrame.ReadAsync(_pipe, new CancellationTokenSource(Wait).Token);
                Assert.True(ok);
                return JsonDocument.Parse(json).RootElement;
            }

            public void Dispose() => _pipe.Dispose();
        }

        [Fact]
        public async Task HandshakeSubscribesToJoinAndSendsTheActivity()
        {
            using var discord = new FakeDiscord(_prefix);
            Task<string> hello = discord.AcceptAndHandshakeAsync();
            _client.Start();
            _client.SetActivity("{\"details\":\"Mapa: X\"}");

            Assert.Contains("\"client_id\":\"42\"", await hello);
            JsonElement subscribe = await discord.ReadCommandAsync();
            Assert.Equal("SUBSCRIBE", subscribe.GetProperty("cmd").GetString());
            Assert.Equal("ACTIVITY_JOIN", subscribe.GetProperty("evt").GetString());
            JsonElement set = await discord.ReadCommandAsync();
            Assert.Equal("SET_ACTIVITY", set.GetProperty("cmd").GetString());
            Assert.Equal("Mapa: X", set.GetProperty("args").GetProperty("activity").GetProperty("details").GetString());
            Assert.Equal(Environment.ProcessId, set.GetProperty("args").GetProperty("pid").GetInt32());
        }

        [Fact]
        public async Task OnlyTheLatestActivitySurvivesAFastBurst()
        {
            using var discord = new FakeDiscord(_prefix);
            Task<string> hello = discord.AcceptAndHandshakeAsync();
            _client.Start();
            await hello;
            await discord.ReadCommandAsync(); // SUBSCRIBE
            _client.SetActivity("{\"details\":\"um\"}");
            string last = null;
            for (int i = 0; i < 5; i++)
            {
                last = "{\"details\":\"v" + i + "\"}";
                _client.SetActivity(last);
            }

            JsonElement seen;
            do seen = (await discord.ReadCommandAsync()).GetProperty("args").GetProperty("activity");
            while (seen.GetProperty("details").GetString() != "v4");
            Assert.Equal("v4", seen.GetProperty("details").GetString());
        }

        [Fact]
        public async Task ClearingSendsANullActivity()
        {
            using var discord = new FakeDiscord(_prefix);
            Task<string> hello = discord.AcceptAndHandshakeAsync();
            _client.Start();
            await hello;
            await discord.ReadCommandAsync();
            _client.SetActivity("{\"details\":\"x1\"}");
            await discord.ReadCommandAsync();

            _client.SetActivity(null);

            JsonElement clear = await discord.ReadCommandAsync();
            Assert.Equal(JsonValueKind.Null, clear.GetProperty("args").GetProperty("activity").ValueKind);
        }

        [Fact]
        public async Task JoinEventRaisesTheSecret()
        {
            using var discord = new FakeDiscord(_prefix);
            var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            _client.JoinRequested += s => received.TrySetResult(s);
            Task<string> hello = discord.AcceptAndHandshakeAsync();
            _client.Start();
            await hello;
            await discord.ReadCommandAsync();

            await discord.SendAsync(IpcOpcode.Frame, "{\"cmd\":\"DISPATCH\",\"evt\":\"ACTIVITY_JOIN\",\"data\":{\"secret\":\"10.0.0.5:7777\"}}");

            Assert.Equal("10.0.0.5:7777", await received.Task.WaitAsync(Wait));
        }

        [Fact]
        public async Task PingIsAnsweredWithAPongCarryingTheSamePayload()
        {
            using var discord = new FakeDiscord(_prefix);
            Task<string> hello = discord.AcceptAndHandshakeAsync();
            _client.Start();
            await hello;
            await discord.ReadCommandAsync();

            await discord.SendAsync(IpcOpcode.Ping, "{\"n\":7}");

            var (ok, opcode, json) = await IpcFrame.ReadAsync(PipeOf(discord), new CancellationTokenSource(Wait).Token);
            Assert.True(ok);
            Assert.Equal(IpcOpcode.Pong, opcode);
            Assert.Equal("{\"n\":7}", json);
        }

        [Fact]
        public async Task ReconnectsAndResendsTheActivityWhenDiscordRestarts()
        {
            _client.SetActivity("{\"details\":\"persistente\"}");
            using (var first = new FakeDiscord(_prefix))
            {
                Task<string> hello = first.AcceptAndHandshakeAsync();
                _client.Start();
                await hello;
                await first.ReadCommandAsync();
                await first.ReadCommandAsync();
            }

            using var second = new FakeDiscord(_prefix);
            await second.AcceptAndHandshakeAsync();
            await second.ReadCommandAsync();
            JsonElement resent = await second.ReadCommandAsync();

            Assert.Equal("persistente", resent.GetProperty("args").GetProperty("activity").GetProperty("details").GetString());
        }

        [Fact]
        public async Task DiscordClosedNeverBlocksOrThrows()
        {
            _client.SetActivity("{\"details\":\"sem discord\"}");
            _client.Start();

            await Task.Delay(300);

            Assert.False(_client.Connected);
        }

        static Stream PipeOf(FakeDiscord d) => d.Pipe;

        public void Dispose() => _client.Dispose();
    }
}
