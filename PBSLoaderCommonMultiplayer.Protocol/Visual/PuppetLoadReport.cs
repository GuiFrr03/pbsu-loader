using System;
using System.Collections.Generic;
using System.Globalization;

namespace PBSLoaderCommonMultiplayer.Protocol.Visual
{
    /// <summary>O que um fantoche está pondo na tela neste quadro.</summary>
    public readonly record struct PuppetLoad(DisplayLod Display, int Renderers, int ShadowCasters);

    /// <summary>
    /// Junta os quadros de um intervalo e, no fim dele, resume a carga dos ônibus remotos numa linha de log: quantos em
    /// cada nível, quantas peças e sombras, FPS médio, pior quadro e o tempo do próprio multiplayer.
    /// </summary>
    public sealed class PuppetLoadReport
    {
        readonly double _intervalSeconds;
        double _startSeconds = double.NaN;
        int _frames;
        double _frameSecondsSum;
        double _worstFrameSeconds;
        double _scriptMsSum;
        double _worstScriptMs;

        public PuppetLoadReport(double intervalSeconds = 10)
        {
            if (!(intervalSeconds > 0)) throw new ArgumentOutOfRangeException(nameof(intervalSeconds));
            _intervalSeconds = intervalSeconds;
        }

        public void AddFrame(double nowSeconds, double frameSeconds, double scriptMs)
        {
            if (double.IsNaN(_startSeconds)) _startSeconds = nowSeconds;
            if (!double.IsFinite(frameSeconds) || frameSeconds < 0) frameSeconds = 0;
            if (!double.IsFinite(scriptMs) || scriptMs < 0) scriptMs = 0;
            _frames++;
            _frameSecondsSum += frameSeconds;
            _worstFrameSeconds = Math.Max(_worstFrameSeconds, frameSeconds);
            _scriptMsSum += scriptMs;
            _worstScriptMs = Math.Max(_worstScriptMs, scriptMs);
        }

        public bool IsDue(double nowSeconds) => _frames > 0 && nowSeconds - _startSeconds >= _intervalSeconds;

        /// <summary>Devolve a linha do intervalo e recomeça a contagem, ou null se o intervalo ainda não fechou.</summary>
        public string? TakeReport(double nowSeconds, IEnumerable<PuppetLoad> puppets)
        {
            if (!IsDue(nowSeconds)) return null;
            int total = 0, lod0 = 0, lod1 = 0, lod2 = 0, placeholder = 0, hidden = 0, renderers = 0, shadows = 0;
            foreach (PuppetLoad p in puppets)
            {
                total++;
                renderers += Math.Max(0, p.Renderers);
                shadows += Math.Max(0, p.ShadowCasters);
                switch (p.Display)
                {
                    case DisplayLod.Lod0: lod0++; break;
                    case DisplayLod.Lod1: lod1++; break;
                    case DisplayLod.Lod2: lod2++; break;
                    case DisplayLod.Placeholder: placeholder++; break;
                    default: hidden++; break;
                }
            }
            double fps = _frameSecondsSum > 0 ? _frames / _frameSecondsSum : 0;
            string line = string.Format(CultureInfo.InvariantCulture,
                "{0} ônibus: LOD0 {1}, LOD1 {2}, LOD2 {3}, holograma {4}, oculto {5} | {6} peças, {7} com sombra | {8:0} FPS, pior quadro {9:0} ms | multiplayer {10:0.0} ms/quadro, pior {11:0.0}",
                total, lod0, lod1, lod2, placeholder, hidden, renderers, shadows,
                fps, _worstFrameSeconds * 1000, _scriptMsSum / _frames, _worstScriptMs);
            Reset(nowSeconds);
            return line;
        }

        void Reset(double nowSeconds)
        {
            _startSeconds = nowSeconds;
            _frames = 0;
            _frameSecondsSum = 0;
            _worstFrameSeconds = 0;
            _scriptMsSum = 0;
            _worstScriptMs = 0;
        }
    }
}
