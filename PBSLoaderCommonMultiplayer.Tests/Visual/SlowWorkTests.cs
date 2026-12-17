using System;
using System.Collections.Generic;
using PBSLoaderCommonMultiplayer.Protocol.Visual;
using Xunit;

namespace PBSLoaderCommonMultiplayer.Tests.Visual
{
    public sealed class SlowWorkTests
    {
        sealed class FakeClock
        {
            public long Now;
            public long Read() => Now;
        }

        [Fact]
        public void QueueNamesTheStepThatPassedTheLimit()
        {
            var clock = new FakeClock();
            var queue = new FrameBudgetQueue(clock.Read, 1000, (_, _) => { }) { SlowStepMs = 8 };
            var slow = new List<(string Label, double Ms)>();
            queue.SlowStep += (label, ms) => slow.Add((label, ms));
            queue.Add(() => { clock.Now += 3; return false; }, "rápido");
            queue.Add(() => { clock.Now += 40; return false; }, "pintura");
            queue.Add(() => { clock.Now += 9; return false; });

            queue.Run(100);

            Assert.Equal(new[] { ("pintura", 40.0), ("sem rótulo", 9.0) }, slow);
        }

        [Fact]
        public void QueueWithoutLimitReportsNothing()
        {
            var clock = new FakeClock();
            var queue = new FrameBudgetQueue(clock.Read, 1000, (_, _) => { });
            bool reported = false;
            queue.SlowStep += (_, _) => reported = true;
            queue.Add(() => { clock.Now += 500; return false; }, "pintura");

            queue.Run(1);

            Assert.False(reported);
        }

        [Fact]
        public void FailingStepIsNotReportedAsSlow()
        {
            var clock = new FakeClock();
            var queue = new FrameBudgetQueue(clock.Read, 1000, (_, _) => { }) { SlowStepMs = 1 };
            bool reported = false;
            queue.SlowStep += (_, _) => reported = true;
            queue.Add(() => { clock.Now += 50; throw new InvalidOperationException(); }, "quebra");

            queue.Run(100);

            Assert.False(reported);
            Assert.Equal(0, queue.Count);
        }

        [Fact]
        public void ReportGroupsStepsByLabelAndKeepsTheWorst()
        {
            var report = new SlowWorkReport(intervalSeconds: 2);
            report.AddStep(10, "pintura", 30);
            report.AddStep(10.5, "pintura", 70);
            report.AddStep(11, "criar fantoche", 12);

            Assert.Null(report.TakeReport(11.9));
            Assert.Equal("passos lentos: pintura 2x, pior 70 ms; criar fantoche 1x, pior 12 ms", report.TakeReport(12));
            Assert.True(report.IsEmpty);
            Assert.Null(report.TakeReport(100));
        }

        [Fact]
        public void SlowFramesOnlyCountWhenThePuppetsWereCheap()
        {
            var report = new SlowWorkReport(intervalSeconds: 2, slowFrameMs: 50, modShareMs: 8, outsideIntervalSeconds: 2);
            report.AddFrame(0, 16, 1);
            report.AddFrame(0, 120, 30);
            Assert.True(report.IsEmpty);

            report.AddFrame(1, 90, 2);
            report.AddFrame(1.5, 140, 0);

            Assert.Equal("2 quadro(s) acima de 50 ms em 2 s com os fantoches abaixo de 8 ms, pior 140 ms", report.TakeReport(3));
        }

        [Fact]
        public void OutsideFramesWaitForTheirLongerSummaryWhileStepsKeepTheirPace()
        {
            var report = new SlowWorkReport(intervalSeconds: 2, outsideIntervalSeconds: 30);
            report.AddFrame(0, 90, 0);
            report.AddStep(1, "pintura", 20);

            Assert.Equal("passos lentos: pintura 1x, pior 20 ms", report.TakeReport(3));
            report.AddFrame(10, 200, 0);
            Assert.Null(report.TakeReport(20));
            Assert.Equal("2 quadro(s) acima de 50 ms em 30 s com os fantoches abaixo de 8 ms, pior 200 ms", report.TakeReport(30));
            Assert.True(report.IsEmpty);
        }

        [Fact]
        public void BothKindsShareOneLine()
        {
            var report = new SlowWorkReport(intervalSeconds: 1, outsideIntervalSeconds: 1);
            report.AddStep(0, "letreiro", 9);
            report.AddFrame(0, 60, 0);

            Assert.Equal("passos lentos: letreiro 1x, pior 9 ms | 1 quadro(s) acima de 50 ms em 1 s com os fantoches abaixo de 8 ms, pior 60 ms",
                report.TakeReport(1));
        }

        [Fact]
        public void IntervalMustBePositive()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new SlowWorkReport(intervalSeconds: 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SlowWorkReport(intervalSeconds: double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SlowWorkReport(outsideIntervalSeconds: 0));
        }
    }
}
