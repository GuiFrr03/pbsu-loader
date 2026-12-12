using System;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using PBSLoaderCommonUtils;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// A partida depois da entrada: aplica os pacotes do servidor no <see cref="RemoteRoster"/>, anuncia o ônibus com o
    /// número real de seções e manda os snapshots dele na cadência do servidor.
    /// </summary>
    internal sealed class SessionClient : IDisposable
    {
        readonly ServerConnection _connection;
        readonly VehicleChoice _vehicle;
        readonly SnapshotPacer _pacer;
        readonly LocalVehicleCapture _capture;
        readonly TrafficLightSync _trafficLights;
        readonly Func<long> _clockMs;
        int _announcedGeneration = -1;
        string _announcedSign = "";
        float _nextSignCheck;

        internal SessionClient(ServerConnection connection, Welcome welcome, VehicleChoice vehicle, Func<long> clockMs, ContentSession content)
        {
            _connection = connection;
            _clockMs = clockMs;
            _vehicle = vehicle;
            if (!Roster.Start(welcome)) throw new InvalidOperationException("server welcome has an invalid snapshot rate");
            _pacer = new SnapshotPacer(Roster.SnapshotRateHz);
            _capture = new LocalVehicleCapture(Anchor);
            _trafficLights = new TrafficLightSync(Anchor);
            Puppets = new PuppetDirector(Roster, Anchor, content);
            Roster.PlayerAdded += LogJoined;
            Roster.PlayerRemoved += LogLeft;
            connection.SessionPacket = Receive;
        }

        internal RemoteRoster Roster { get; } = new();

        internal MapAnchor Anchor { get; } = new();

        internal PuppetDirector Puppets { get; }

        /// <summary>Seções anunciadas ao servidor no último <see cref="ChangeVehicle"/>, ou 0 antes dele.</summary>
        internal int AnnouncedSections { get; private set; }

        internal long SnapshotsSent { get; private set; }

        internal LocalVehicleState? LastSent { get; private set; }

        static void LogJoined(RemotePlayer p) => MelonLogger.Msg($"[Multiplayer] {p.Name} ({p.Id}) entrou com {p.Vehicle.VehicleId}");

        static void LogLeft(RemotePlayer p) => MelonLogger.Msg($"[Multiplayer] {p.Name} ({p.Id}) saiu");

        void Receive(ReadOnlySpan<byte> packet) => Roster.Apply(packet, _clockMs());

        /// <summary>Um quadro: a âncora existe desde a troca de cena e os fantoches andam; com o ônibus na pista, anuncia e manda snapshot.</summary>
        internal void Tick(long nowMs)
        {
            Anchor.Ensure();
            Puppets.Tick(nowMs);
            if (Sdk.Fase != Fase.Dirigindo) return;
            float time = UnityEngine.Time.unscaledTime;
            _trafficLights.Tick(time);
            SyncSign(time);
            int sections = _capture.Sections(nowMs);
            if (sections == 0) return;
            if (_capture.Generation != _announcedGeneration) Announce(sections);
            if (!_pacer.IsDue(nowMs)) return;
            LocalVehicleState? state = _capture.Read(nowMs);
            if (state == null || state.Sections.Count != AnnouncedSections) return;
            _connection.Send(_pacer.Build(state, nowMs).Encode(), reliable: false);
            LastSent = state;
            SnapshotsSent++;
        }

        void SyncSign(float timeSeconds)
        {
            if (timeSeconds < _nextSignCheck) return;
            _nextSignCheck = timeSeconds + 1f;
            string current = LocalSignReader.Read();
            if (string.Equals(current, _announcedSign, StringComparison.Ordinal)) return;
            _announcedSign = current;
            _connection.Send(new SetSign(current).Encode(), reliable: true);
            if (current.Length > 0) MelonLogger.Msg($"[Multiplayer] letreiro anunciado: \"{current}\"");
        }

        // O servidor descarta snapshot com número de seções diferente do anunciado; a entrada vai com 1 porque as seções só
        // são conhecidas depois da carga do ônibus.
        void Announce(int sections)
        {
            _announcedGeneration = _capture.Generation;
            AnnouncedSections = sections;
            _connection.Send(new ChangeVehicle(_vehicle with { SectionCount = (byte)sections }).Encode(), reliable: true);
            MelonLogger.Msg($"[Multiplayer] ônibus anunciado com {sections} seção(ões)");
        }

        public void Dispose()
        {
            _connection.SessionPacket = null;
            Puppets.Dispose();
            Roster.PlayerAdded -= LogJoined;
            Roster.PlayerRemoved -= LogLeft;
            Roster.Clear();
            _trafficLights.Reset();
            Anchor.Release();
        }
    }
}
