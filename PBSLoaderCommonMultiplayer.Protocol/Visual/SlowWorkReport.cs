using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>
    /// Junta os passos do multiplayer que estouraram o quadro e os quadros lentos em que os fantoches quase não gastaram
    /// tempo (GC, shader, o próprio jogo ou outra parte do mod), para o log separar uma causa da outra. Os quadros lentos de
    /// fora saem num resumo mais espaçado: numa sala cheia eles aparecem a cada poucos segundos e enchiam o log.
    /// </summary>
    public sealed class SlowWorkReport
    {
        readonly double _intervalSeconds;
        readonly double _outsideIntervalSeconds;
        readonly double _slowFrameMs;
        readonly double _modShareMs;
        readonly Dictionary<string, (int Count, double WorstMs)> _steps = new(StringComparer.Ordinal);
        double _startSeconds = double.NaN;
        double _outsideStartSeconds = double.NaN;
        int _outsideFrames;
        double _worstOutsideMs;

        /// <summary>
        /// Quadro acima de <paramref name="slowFrameMs"/> conta como lento; se os fantoches gastaram nele menos que
        /// <paramref name="modShareMs"/>, a lentidão é atribuída a outra coisa.
        /// </summary>
        public SlowWorkReport(double intervalSeconds = 2, double slowFrameMs = 50, double modShareMs = 8, double outsideIntervalSeconds = 30)
        {
            if (!(intervalSeconds > 0)) throw new ArgumentOutOfRangeException(nameof(intervalSeconds));
            if (!(outsideIntervalSeconds > 0)) throw new ArgumentOutOfRangeException(nameof(outsideIntervalSeconds));
            _intervalSeconds = intervalSeconds;
            _outsideIntervalSeconds = outsideIntervalSeconds;
            _slowFrameMs = slowFrameMs;
            _modShareMs = modShareMs;
        }

        public bool IsEmpty => _steps.Count == 0 && _outsideFrames == 0;

        public void AddStep(double nowSeconds, string label, double ms)
        {
            Start(nowSeconds);
            _steps[label] = _steps.TryGetValue(label, out (int Count, double WorstMs) seen)
                ? (seen.Count + 1, Math.Max(seen.WorstMs, ms))
                : (1, ms);
        }

        /// <summary><paramref name="frameMs"/> é a duração do quadro anterior e <paramref name="modMsInThatFrame"/>, o tempo dos fantoches nesse mesmo quadro.</summary>
        public void AddFrame(double nowSeconds, double frameMs, double modMsInThatFrame)
        {
            if (!(frameMs > _slowFrameMs) || modMsInThatFrame >= _modShareMs) return;
            if (double.IsNaN(_outsideStartSeconds)) _outsideStartSeconds = nowSeconds;
            _outsideFrames++;
            _worstOutsideMs = Math.Max(_worstOutsideMs, frameMs);
        }

        /// <summary>Linha do intervalo, ou null se ainda não fechou ou se nada passou do limite.</summary>
        public string? TakeReport(double nowSeconds)
        {
            bool stepsDue = _steps.Count > 0 && nowSeconds - _startSeconds >= _intervalSeconds;
            bool outsideDue = _outsideFrames > 0 && nowSeconds - _outsideStartSeconds >= _outsideIntervalSeconds;
            if (!stepsDue && !outsideDue) return null;
            var line = new StringBuilder();
            if (stepsDue)
            {
                line.Append("passos lentos: ");
                line.Append(string.Join("; ", _steps
                    .OrderByDescending(s => s.Value.WorstMs)
                    .Select(s => string.Format(CultureInfo.InvariantCulture, "{0} {1}x, pior {2:0} ms", s.Key, s.Value.Count, s.Value.WorstMs))));
            }
            if (outsideDue)
            {
                if (line.Length > 0) line.Append(" | ");
                line.Append(string.Format(CultureInfo.InvariantCulture,
                    "{0} quadro(s) acima de {1:0} ms em {4:0} s com os fantoches abaixo de {3:0} ms, pior {2:0} ms",
                    _outsideFrames, _slowFrameMs, _worstOutsideMs, _modShareMs, nowSeconds - _outsideStartSeconds));
                _outsideFrames = 0;
                _worstOutsideMs = 0;
                _outsideStartSeconds = double.NaN;
            }
            if (stepsDue)
            {
                _steps.Clear();
                _startSeconds = double.NaN;
            }
            return line.ToString();
        }

        void Start(double nowSeconds)
        {
            if (double.IsNaN(_startSeconds)) _startSeconds = nowSeconds;
        }
    }
}
