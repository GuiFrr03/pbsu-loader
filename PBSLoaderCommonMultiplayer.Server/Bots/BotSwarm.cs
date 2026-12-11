using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Numerics;
using System.Threading;

namespace PBSLoaderCommonMultiplayer.Server.Bots
{
    internal sealed record SwarmReport(int Bots, int Joined, double Seconds, double AvgReceiveKBps, double MaxReceiveKBps, double AvgSendKBps, double AvgSnapshotsPerSecond, int MinPlayersSeen)
    {
        public override string ToString() => FormattableString.Invariant(
            $"{Joined}/{Bots} robôs dentro por {Seconds:0.0} s | recebido por robô: média {AvgReceiveKBps:0.0} KB/s, máx {MaxReceiveKBps:0.0} KB/s, {AvgSnapshotsPerSecond:0} snapshots/s | enviado por robô {AvgSendKBps:0.0} KB/s | menor número de jogadores vistos {MinPlayersSeen}");
    }

    internal static class BotSwarm
    {
        // spreadMetres = 0 põe todos no mesmo lugar (pior caso de banda); maior espalha em linha.
        public static SwarmReport Run(IPEndPoint server, int count, TimeSpan duration, float spreadMetres, string password, Action? onEachLoop = null)
        {
            var bots = Enumerable.Range(0, count)
                .Select(i => new BotClient(i, password, new Vector3(i * spreadMetres, 0, 0), radius: 20f))
                .ToList();
            try
            {
                foreach (BotClient bot in bots) bot.Connect(server);
                var clock = Stopwatch.StartNew();
                Loop(bots, clock, () => bots.All(b => b.PlayerId != null || b.Disconnected), TimeSpan.FromSeconds(10), onEachLoop);

                var baseline = bots.ToDictionary(b => b, b => (rx: b.BytesReceived, tx: b.BytesSent, snaps: b.SnapshotsReceived));
                var measured = Stopwatch.StartNew();
                Loop(bots, clock, () => measured.Elapsed >= duration, duration + TimeSpan.FromSeconds(1), onEachLoop);
                double seconds = measured.Elapsed.TotalSeconds;

                var joined = bots.Where(b => b.PlayerId != null && !b.Disconnected).ToList();
                if (joined.Count == 0) return new SwarmReport(count, 0, seconds, 0, 0, 0, 0, 0);
                List<double> rx = joined.Select(b => (b.BytesReceived - baseline[b].rx) / 1024.0 / seconds).ToList();
                return new SwarmReport(count, joined.Count, seconds,
                    rx.Average(), rx.Max(),
                    joined.Average(b => (b.BytesSent - baseline[b].tx) / 1024.0 / seconds),
                    joined.Average(b => (b.SnapshotsReceived - baseline[b].snaps) / seconds),
                    joined.Min(b => b.SeenPlayers.Count));
            }
            finally
            {
                foreach (BotClient bot in bots) bot.Dispose();
            }
        }

        static void Loop(List<BotClient> bots, Stopwatch clock, Func<bool> done, TimeSpan limit, Action? onEachLoop)
        {
            var started = Stopwatch.StartNew();
            while (!done() && started.Elapsed < limit)
            {
                foreach (BotClient bot in bots) bot.Update(clock.ElapsedMilliseconds);
                onEachLoop?.Invoke();
                Thread.Sleep(5);
            }
        }
    }
}
