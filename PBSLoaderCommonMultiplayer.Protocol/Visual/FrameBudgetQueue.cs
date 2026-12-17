using System;
using System.Collections.Generic;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>
    /// Trabalho da thread principal repartido entre quadros. Cada trabalho é um passo que devolve true enquanto falta algo;
    /// <see cref="Run"/> executa passos, na ordem de chegada, até gastar o orçamento do quadro. Uma thread só.
    /// </summary>
    public sealed class FrameBudgetQueue
    {
        readonly List<(Func<bool> Job, string Label)> _jobs = new();
        readonly Func<long> _clockTicks;
        readonly long _ticksPerMillisecond;
        readonly Action<Func<bool>, Exception> _failed;

        /// <param name="clockTicks">Relógio monotônico.</param>
        /// <param name="ticksPerSecond">Resolução de <paramref name="clockTicks"/>.</param>
        /// <param name="failed">Recebe o trabalho que lançou exceção; ele já saiu da fila.</param>
        public FrameBudgetQueue(Func<long> clockTicks, long ticksPerSecond, Action<Func<bool>, Exception> failed)
        {
            _clockTicks = clockTicks;
            _ticksPerMillisecond = Math.Max(1, ticksPerSecond / 1000);
            _failed = failed;
        }

        public int Count => _jobs.Count;

        /// <summary>Maior tempo gasto num <see cref="Run"/>, em ms.</summary>
        public double WorstRunMs { get; private set; }

        /// <summary>
        /// Um passo sozinho não pode ser cortado pelo orçamento: o que passar deste limite vai para <see cref="SlowStep"/>
        /// com o rótulo do trabalho, para o log apontar qual peça travou o quadro.
        /// </summary>
        public double SlowStepMs { get; set; } = double.PositiveInfinity;

        public event Action<string, double>? SlowStep;

        public void Add(Func<bool> job, string label = "") => _jobs.Add((job, label));

        /// <summary>Tira o trabalho da fila sem rodar o resto; false se ele não estava nela.</summary>
        public bool Remove(Func<bool> job)
        {
            int index = _jobs.FindIndex(j => j.Job == job);
            if (index < 0) return false;
            _jobs.RemoveAt(index);
            return true;
        }

        /// <summary>
        /// Roda ao menos um passo, para a fila sempre andar, e continua enquanto o tempo gasto for menor que
        /// <paramref name="budgetMs"/>. Devolve quantos passos rodaram.
        /// </summary>
        public int Run(double budgetMs)
        {
            long start = _clockTicks();
            long budget = (long)(budgetMs * _ticksPerMillisecond);
            int steps = 0;
            while (_jobs.Count > 0 && (steps == 0 || _clockTicks() - start < budget))
            {
                (Func<bool> job, string label) = _jobs[0];
                steps++;
                long stepStart = _clockTicks();
                bool more;
                try
                {
                    more = job();
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    Remove(job);
                    _failed(job, e);
                    continue;
                }
                ReportIfSlow(label, stepStart);
                if (!more) Remove(job);
            }
            WorstRunMs = Math.Max(WorstRunMs, (_clockTicks() - start) / (double)_ticksPerMillisecond);
            return steps;
        }

        void ReportIfSlow(string label, long stepStart)
        {
            double ms = (_clockTicks() - stepStart) / (double)_ticksPerMillisecond;
            if (ms > SlowStepMs) SlowStep?.Invoke(label.Length > 0 ? label : "sem rótulo", ms);
        }
    }
}
