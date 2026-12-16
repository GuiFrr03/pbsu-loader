using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using PBSLoaderCommonUtils.Runtime;
using Xunit;

namespace PBSLoaderCommonUtils.Tests
{
    public class DeferredHandleReleaseTests
    {
        readonly List<IntPtr> _released = new();

        DeferredHandleRelease CreateQueue(int maxPerFrame = 100) => new(_released.Add, maxPerFrame);

        [Fact]
        public void ReleasePending_FreesDeferredHandlesInOrder()
        {
            var queue = CreateQueue();
            queue.Defer((IntPtr)1);
            queue.Defer((IntPtr)2);
            queue.Defer((IntPtr)3);

            Assert.Equal(3, queue.ReleasePending());
            Assert.Equal(new[] { (IntPtr)1, (IntPtr)2, (IntPtr)3 }, _released);
            Assert.Equal(3, queue.DeferredTotal);
            Assert.Equal(3, queue.ReleasedTotal);
            Assert.Equal(0, queue.PendingCount);
            Assert.Equal(3, queue.PeakPending);
        }

        [Fact]
        public void ReleasePending_StopsAtFrameLimitAndContinuesNextFrame()
        {
            var queue = CreateQueue(maxPerFrame: 2);
            for (int i = 1; i <= 5; i++) queue.Defer((IntPtr)i);

            Assert.Equal(2, queue.ReleasePending());
            Assert.Equal(3, queue.PendingCount);
            Assert.Equal(2, queue.ReleasePending());
            Assert.Equal(1, queue.ReleasePending());
            Assert.Equal(5, queue.ReleasedTotal);
            Assert.Equal(5, queue.PeakPending);
        }

        [Fact]
        public void ReleasePending_WithEmptyQueue_DoesNothing()
        {
            var queue = CreateQueue();

            Assert.Equal(0, queue.ReleasePending());
            Assert.Empty(_released);
            Assert.Equal(0, queue.PeakPending);
            Assert.Equal(0.0, queue.SlowestDrainMilliseconds);
        }

        [Fact]
        public void Defer_IgnoresZeroHandle()
        {
            var queue = CreateQueue();
            queue.Defer(IntPtr.Zero);

            Assert.Equal(0, queue.DeferredTotal);
            Assert.Equal(0, queue.ReleasePending());
        }

        [Fact]
        public void Defer_FromAnotherThread_IsReleasedOnCaller()
        {
            var queue = CreateQueue(maxPerFrame: 10_000);
            Task.Run(() => { for (int i = 1; i <= 5000; i++) queue.Defer((IntPtr)i); }).Wait();

            Assert.Equal(5000, queue.ReleasePending());
            Assert.Equal(5000, _released.Count);
        }

        [Fact]
        public void PeakPending_KeepsLargestBacklog()
        {
            var queue = CreateQueue();
            for (int i = 1; i <= 4; i++) queue.Defer((IntPtr)i);
            queue.ReleasePending();
            queue.Defer((IntPtr)9);
            queue.ReleasePending();

            Assert.Equal(4, queue.PeakPending);
        }

        [Fact]
        public void Summary_ReportsCounters()
        {
            var queue = CreateQueue();
            queue.Defer((IntPtr)7);
            queue.Defer((IntPtr)8);
            queue.ReleasePending();
            queue.Defer((IntPtr)9);

            var summary = queue.Summary();

            Assert.Contains("handles adiados 3", summary);
            Assert.Contains("liberados 2", summary);
            Assert.Contains("na fila 1", summary);
            Assert.Contains("pico da fila 2", summary);
        }

        [Fact]
        public void Constructor_RejectsInvalidArguments()
        {
            Assert.Throws<ArgumentNullException>(() => new DeferredHandleRelease(null, 1));
            Assert.Throws<ArgumentOutOfRangeException>(() => new DeferredHandleRelease(_ => { }, 0));
        }

        [Fact]
        public void TryRetargetSingleCall_ReplacesTheOnlyMatch()
        {
            var instructions = new List<string> { "ldarg", "call free", "ret" };

            bool changed = DeferredHandleRelease.TryRetargetSingleCall(instructions, i => i == "call free", _ => "call defer");

            Assert.True(changed);
            Assert.Equal(new[] { "ldarg", "call defer", "ret" }, instructions);
        }

        [Fact]
        public void TryRetargetSingleCall_WithoutMatch_LeavesInstructionsUntouched()
        {
            var instructions = new List<string> { "ldarg", "ret" };

            Assert.False(DeferredHandleRelease.TryRetargetSingleCall(instructions, i => i == "call free", _ => "call defer"));
            Assert.Equal(new[] { "ldarg", "ret" }, instructions);
        }

        [Fact]
        public void TryRetargetSingleCall_WithSeveralMatches_LeavesInstructionsUntouched()
        {
            var instructions = new List<string> { "call free", "call free" };

            Assert.False(DeferredHandleRelease.TryRetargetSingleCall(instructions, i => i == "call free", _ => "call defer"));
            Assert.Equal(new[] { "call free", "call free" }, instructions);
        }
    }
}
