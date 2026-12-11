using System;
using System.Collections.Generic;
using System.Numerics;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Validation;

namespace PBSLoaderCommonMultiplayer.Protocol.Sync
{
    /// <summary>Estado de um ônibus remoto no instante de render: poses por seção e o estado discreto do último snapshot atingido.</summary>
    public sealed record InterpolatedState(
        IReadOnlyList<SectionPose> Sections,
        LightFlags Lights,
        byte DoorsOpenMask,
        VehicleExtras Extras,
        byte Passengers,
        sbyte Steering,
        bool Extrapolated);

    /// <summary>
    /// Buffer de snapshots de um jogador remoto, desenhado com atraso para sempre haver dois snapshots em volta do instante
    /// de render. Os tempos são do relógio local em ms; o relógio do remetente é estimado pelos <c>ClientTimeMs</c>.
    /// </summary>
    public sealed class SnapshotInterpolator
    {
        public const int MinDelayMs = 100;
        public const int MaxDelayMs = 1500;
        public const int JitterMarginMs = 50;
        public const int MaxExtrapolationMs = 250;
        public const int Capacity = 32;

        // A menor diferença entre chegada e relógio do remetente é a de menor atraso de rede. Ela só cai na hora; para subir
        // (deriva entre os relógios ou rota mais lenta), sobe 1% da diferença por snapshot.
        const double OffsetRiseRate = 0.01;
        const double IntervalSmoothing = 0.1;
        // O atraso anda até 20% do tempo passado: o desenho corre entre 80% e 120% da velocidade real, sem pulo nem volta.
        const double DelayChangeRate = 0.2;
        const float TeleportSpeedFactor = 1.5f;

        // Tempo do remetente desdobrado em long: o ClientTimeMs volta a zero a cada 2^32 ms.
        readonly record struct Entry(VehicleSnapshot Snapshot, long Time);

        readonly List<Entry> _buffer = new(Capacity);
        readonly int _sections;
        double _offsetMs;
        double _intervalMs;
        bool _hasOffset;
        uint _lastSequence;
        uint _lastClientTime;
        long _lastTime;
        double _renderDelayMs = double.NaN;
        long _lastSampleMs;
        double _lastRenderTime = double.NegativeInfinity;

        public SnapshotInterpolator(int sections)
        {
            if (sections < 1 || sections > ProtocolLimits.MaxSections) throw new ArgumentOutOfRangeException(nameof(sections));
            _sections = sections;
        }

        public int Count => _buffer.Count;

        /// <summary>Atraso de render que o intervalo atual pede, em ms; o usado chega a ele aos poucos.</summary>
        public int DelayMs => _intervalMs <= 0 ? MinDelayMs : (int)Math.Clamp(1.5 * _intervalMs + JitterMarginMs, MinDelayMs, MaxDelayMs);

        /// <summary>Guarda um snapshot; false quando é repetido, velho, implausível ou de outro número de seções.</summary>
        public bool Add(VehicleSnapshot snapshot, long arrivalMs)
        {
            if (_buffer.Count > 0 && !SnapshotRules.IsNewer(snapshot.Sequence, _lastSequence)) return false;
            VehicleSnapshot? clean = SnapshotRules.Sanitize(snapshot, _sections);
            if (clean == null) return false;
            if (_buffer.Count > 0 && !SnapshotRules.IsNewer(clean.ClientTimeMs, _lastClientTime)) return false;

            long time = clean.ClientTimeMs;
            if (_buffer.Count > 0)
            {
                long gap = unchecked((int)(clean.ClientTimeMs - _lastClientTime));
                time = _lastTime + gap;
                // Intervalo maior vale na hora (o servidor passou o remetente para uma faixa mais lenta); menor, aos poucos.
                _intervalMs = gap > _intervalMs ? gap : _intervalMs + (gap - _intervalMs) * IntervalSmoothing;
            }
            double offset = arrivalMs - (double)time;
            if (!_hasOffset || offset < _offsetMs) _offsetMs = offset;
            else _offsetMs += (offset - _offsetMs) * OffsetRiseRate;
            _hasOffset = true;

            _lastSequence = clean.Sequence;
            _lastClientTime = clean.ClientTimeMs;
            _lastTime = time;
            _buffer.Add(new Entry(clean, time));
            if (_buffer.Count > Capacity) _buffer.RemoveAt(0);
            return true;
        }

        /// <summary>Estado no instante local <paramref name="nowMs"/>, ou null antes do primeiro snapshot.</summary>
        public InterpolatedState? Sample(long nowMs)
        {
            if (_buffer.Count == 0) return null;
            double renderTime = RenderTime(nowMs);
            DropPassed(renderTime);

            Entry first = _buffer[0];
            if (renderTime <= first.Time) return Hold(first.Snapshot);
            if (_buffer.Count == 1) return Extrapolate(first, renderTime);

            Entry to = _buffer[1];
            VehicleSnapshot from = first.Snapshot;
            double fromTime = first.Time, toTime = to.Time;
            if (renderTime >= toTime) return Extrapolate(to, renderTime);
            float span = (float)((toTime - fromTime) / 1000.0);
            float t = (float)((renderTime - fromTime) / (toTime - fromTime));
            var sections = new SectionPose[_sections];
            for (int i = 0; i < _sections; i++) sections[i] = Blend(from.Sections[i], to.Snapshot.Sections[i], t, span);
            return State(from, sections, false);
        }

        double RenderTime(long nowMs)
        {
            double target = DelayMs;
            if (double.IsNaN(_renderDelayMs)) _renderDelayMs = target;
            else
            {
                double step = Math.Max(0, nowMs - _lastSampleMs) * DelayChangeRate;
                _renderDelayMs += Math.Clamp(target - _renderDelayMs, -step, step);
            }
            _lastSampleMs = nowMs;
            _lastRenderTime = Math.Max(nowMs - _offsetMs - _renderDelayMs, _lastRenderTime);
            return _lastRenderTime;
        }

        // Mantém um snapshot anterior ao instante de render, que é o "de" da interpolação.
        void DropPassed(double renderTime)
        {
            while (_buffer.Count >= 2 && _buffer[1].Time <= renderTime) _buffer.RemoveAt(0);
        }

        InterpolatedState Extrapolate(Entry entry, double renderTime)
        {
            VehicleSnapshot last = entry.Snapshot;
            double ahead = Math.Min(renderTime - entry.Time, MaxExtrapolationMs);
            if (ahead <= 0) return Hold(last);
            float seconds = (float)(ahead / 1000.0);
            var sections = new SectionPose[_sections];
            for (int i = 0; i < _sections; i++)
            {
                SectionPose pose = last.Sections[i];
                sections[i] = pose with { Position = pose.Position + pose.Velocity * seconds };
            }
            return State(last, sections, true);
        }

        static InterpolatedState Hold(VehicleSnapshot s) => State(s, s.Sections, false);

        static InterpolatedState State(VehicleSnapshot s, IReadOnlyList<SectionPose> sections, bool extrapolated) =>
            new(sections, s.Lights, s.DoorsOpenMask, s.Extras, s.Passengers, s.Steering, extrapolated);

        /// <summary>Hermite cúbico com as velocidades como tangentes; salto impossível para um ônibus troca sem interpolar.</summary>
        internal static SectionPose Blend(SectionPose a, SectionPose b, float t, float spanSeconds)
        {
            if (spanSeconds <= 0 || Vector3.Distance(a.Position, b.Position) / spanSeconds > ProtocolLimits.MaxSpeed * TeleportSpeedFactor)
                return t < 1f ? a : b;
            float t2 = t * t, t3 = t2 * t;
            float h00 = 2 * t3 - 3 * t2 + 1, h10 = t3 - 2 * t2 + t, h01 = -2 * t3 + 3 * t2, h11 = t3 - t2;
            Vector3 position = h00 * a.Position + h10 * spanSeconds * a.Velocity + h01 * b.Position + h11 * spanSeconds * b.Velocity;
            return new SectionPose(position, Quaternion.Slerp(a.Rotation, b.Rotation, t), Vector3.Lerp(a.Velocity, b.Velocity, t));
        }
    }
}
