using System;
using System.Diagnostics;
using System.IO;
using LiteNetLib;
using System.Net;
using System.Numerics;
using System.Threading;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Server.Bots;
using PBSLoaderCommonMultiplayer.Server.Config;
using PBSLoaderCommonMultiplayer.Server.Transport;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Server
{
    public class RelayIntegrationTests
    {
        static ServerConfig Config(string password = "") => new("Integração", 0, 8, 8, password, "GraficosLab",
            Path.Combine(Path.GetTempPath(), "mp-integracao-" + Guid.NewGuid()));

        [Fact]
        public void BotsJoinAndSeeEachOther()
        {
            using var host = new RelayHost(Config(), new MemoryLog());
            host.Start();
            SwarmReport report = BotSwarm.Run(new IPEndPoint(IPAddress.Loopback, host.Port), 3, TimeSpan.FromSeconds(1.5), 0, "", host.RunOnce);

            Assert.Equal(3, report.Joined);
            Assert.Equal(2, report.MinPlayersSeen);
            Assert.True(report.AvgSnapshotsPerSecond > 10, report.ToString());
            Assert.Contains("robôs dentro", report.ToString());
        }

        [Fact]
        public void WrongPasswordIsReportedToTheClient()
        {
            using var host = new RelayHost(Config("certa"), new MemoryLog());
            host.Start();
            using var bot = new BotClient(0, "errada", Vector3.Zero, 10);
            bot.Connect(new IPEndPoint(IPAddress.Loopback, host.Port));
            Pump(host, bot, () => bot.Disconnected);

            Assert.Equal(RejectReason.WrongPassword, bot.RejectedWith);
        }

        [Fact]
        public void InfoRequestIsAnsweredOverUdp()
        {
            using var host = new RelayHost(Config(), new MemoryLog());
            host.Start();
            var listener = new EventBasedNetListener();
            var client = new NetManager(listener) { UnconnectedMessagesEnabled = true };
            InfoResponse? response = null;
            listener.NetworkReceiveUnconnectedEvent += (from, reader, type) => response = InfoResponse.Decode(reader.GetRemainingBytesSpan());
            client.Start();
            try
            {
                client.SendUnconnectedMessage(new InfoRequest(42).Encode(), new IPEndPoint(IPAddress.Loopback, host.Port));
                var clock = Stopwatch.StartNew();
                while (response == null && clock.Elapsed < TimeSpan.FromSeconds(3))
                {
                    host.RunOnce();
                    client.PollEvents();
                    Thread.Sleep(5);
                }
            }
            finally
            {
                client.Stop();
            }

            Assert.NotNull(response);
            Assert.Equal(42u, response!.Token);
            Assert.Equal("Integração", response.ServerName);
        }

        [Fact]
        public void InfoRequestSentByBroadcastIsAnswered()
        {
            using var host = new RelayHost(Config(), new MemoryLog());
            host.Start();
            var listener = new EventBasedNetListener();
            var client = new NetManager(listener) { UnconnectedMessagesEnabled = true, BroadcastReceiveEnabled = true };
            InfoResponse? response = null;
            listener.NetworkReceiveUnconnectedEvent += (from, reader, type) => response = InfoResponse.Decode(reader.GetRemainingBytesSpan());
            client.Start();
            try
            {
                client.SendBroadcast(new InfoRequest(7).Encode(), host.Port);
                var clock = Stopwatch.StartNew();
                while (response == null && clock.Elapsed < TimeSpan.FromSeconds(3))
                {
                    host.RunOnce();
                    client.PollEvents();
                    Thread.Sleep(5);
                }
            }
            finally
            {
                client.Stop();
            }

            Assert.NotNull(response);
            Assert.Equal(7u, response!.Token);
        }

        [Fact]
        public void BusyPortFailsToStart()
        {
            using var first = new RelayHost(Config(), new MemoryLog());
            first.Start();
            ServerConfig taken = Config() with { Port = first.Port };
            using var second = new RelayHost(taken, new MemoryLog());
            Assert.Throws<InvalidOperationException>(second.Start);
        }

        static void Pump(RelayHost host, BotClient bot, Func<bool> done)
        {
            var clock = Stopwatch.StartNew();
            while (!done() && clock.Elapsed < TimeSpan.FromSeconds(5))
            {
                host.RunOnce();
                bot.Update(clock.ElapsedMilliseconds);
                Thread.Sleep(5);
            }
        }
    }
}
