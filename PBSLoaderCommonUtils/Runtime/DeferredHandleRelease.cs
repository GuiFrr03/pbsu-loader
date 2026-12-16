using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace PBSLoaderCommonUtils.Runtime
{
    // Fila de GC handles do Il2Cpp que a thread de finalização do .NET entrega para a thread principal liberar.
    // Ler e liberar handle disputam a mesma trava global do libil2cpp; liberar no finalizador, em paralelo com as
    // milhares de leituras por quadro da thread principal, travava o quadro logo depois de cada GC do .NET.
    internal sealed class DeferredHandleRelease
    {
        readonly ConcurrentQueue<IntPtr> _pending = new();
        readonly Action<IntPtr> _releaseHandle;
        readonly int _maxReleasesPerFrame;
        long _deferredTotal;
        long _releasedTotal;
        int _peakPending;
        double _slowestDrainMilliseconds;

        internal DeferredHandleRelease(Action<IntPtr> releaseHandle, int maxReleasesPerFrame)
        {
            if (maxReleasesPerFrame <= 0) throw new ArgumentOutOfRangeException(nameof(maxReleasesPerFrame));
            _releaseHandle = releaseHandle ?? throw new ArgumentNullException(nameof(releaseHandle));
            _maxReleasesPerFrame = maxReleasesPerFrame;
        }

        internal long DeferredTotal => Interlocked.Read(ref _deferredTotal);
        internal long ReleasedTotal => _releasedTotal;
        internal int PendingCount => _pending.Count;
        internal int PeakPending => _peakPending;
        internal double SlowestDrainMilliseconds => _slowestDrainMilliseconds;

        // Chamado na thread de finalização.
        internal void Defer(IntPtr handle)
        {
            if (handle == IntPtr.Zero) return;
            _pending.Enqueue(handle);
            Interlocked.Increment(ref _deferredTotal);
        }

        // Chamado só na thread principal.
        internal int ReleasePending()
        {
            int pending = _pending.Count;
            if (pending == 0) return 0;
            if (pending > _peakPending) _peakPending = pending;
            long started = Stopwatch.GetTimestamp();
            int released = 0;
            while (released < _maxReleasesPerFrame && _pending.TryDequeue(out var handle))
            {
                _releaseHandle(handle);
                released++;
            }
            _releasedTotal += released;
            double elapsed = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
            if (elapsed > _slowestDrainMilliseconds) _slowestDrainMilliseconds = elapsed;
            return released;
        }

        internal string Summary() =>
            $"handles adiados {DeferredTotal}, liberados {ReleasedTotal}, na fila {PendingCount}, " +
            $"pico da fila {PeakPending}, esvaziamento mais lento {SlowestDrainMilliseconds:0.00} ms";

        // Troca a única chamada que casa com isTarget. Se houver zero ou mais de uma, não mexe em nada: o
        // Il2CppInterop mudou e o patch não deve adivinhar qual chamada é a certa.
        internal static bool TryRetargetSingleCall<T>(IList<T> instructions, Func<T, bool> isTarget, Func<T, T> retarget)
        {
            int found = -1;
            for (int i = 0; i < instructions.Count; i++)
            {
                if (!isTarget(instructions[i])) continue;
                if (found >= 0) return false;
                found = i;
            }
            if (found < 0) return false;
            instructions[found] = retarget(instructions[found]);
            return true;
        }
    }
}
