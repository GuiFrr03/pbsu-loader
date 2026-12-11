using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Autoteste da sincronia (<c>--pbsloadercommonmultiplayer-teste-sincronia=host:porta</c>): faz a entrada do
    /// <see cref="EntrySelfTest"/> e, com o ônibus na pista, põe um <see cref="GhostClient"/> no servidor. Confere o anúncio
    /// das seções, os snapshots nos dois sentidos e a posição de mapa durante um deslocamento forçado da origem.
    /// Grava <c>teste_sincronia.txt</c>.
    /// </summary>
    internal sealed class SyncSelfTest : EntrySelfTest
    {
        const float SameSpotMetres = 2f;
        const float StillMetresPerSecond = 0.5f;
        const int MenuSubstep = 5;
        static readonly Vector3 ForcedShift = new(-300f, 0f, -300f);

        GhostClient? _ghost;
        System.Numerics.Vector3 _mapBeforeShift;
        Vector3 _anchorBeforeShift;
        Vector3 _worldBeforeShift;

        internal SyncSelfTest(MultiplayerFlow flow, string address) : base(flow, address, "teste_sincronia.txt", "mp_sinc_")
        {
        }

        SessionClient? Game => Flow.Join.Game;

        protected override void RunStep(int step)
        {
            _ghost?.Tick(JoinFlow.NowMs, Game?.LastSent);
            if (step < DrivingDoneStep)
            {
                base.RunStep(step);
                return;
            }
            int substep = step - DrivingDoneStep;
            if (substep > 0 && substep < MenuSubstep && Game?.LastSent == null)
            {
                Check(false, "partida aberta durante o teste: " + (Flow.Join.LastMessage ?? "sem motivo"));
                Finish();
                return;
            }
            switch (substep)
            {
                case 0: WaitFor(() => Game is { AnnouncedSections: > 0, SnapshotsSent: > 10 }, 30, "ônibus anunciado e snapshots saindo", StartGhost, null); break;
                case 1: WaitFor(() => _ghost!.Joined, 15, "fantasma entrou no servidor", Next, null); break;
                case 2: WaitFor(() => BothSidesSeeEachOther() && HostIsStill(), 20, "snapshots circulam nos dois sentidos", CheckGhostPosition, "mp_sinc_fantasma"); break;
                case 3: ForceOriginShift(); break;
                case 4: WaitFor(() => StepSeconds > 2, 10, "jogo seguiu depois do deslocamento", CheckShift, null); break;
                case MenuSubstep: WaitForMenu(); break;
            }
        }

        protected override void LeaveDriving() => Next();

        void StartGhost()
        {
            ContentSession session = Flow.Session!;
            VehicleChoice vehicle = GameRedirect.Selection!.Vehicle with { SectionCount = (byte)Game!.AnnouncedSections };
            Note($"seções anunciadas: {Game.AnnouncedSections}; snapshots enviados: {Game.SnapshotsSent}");
            _ghost = new GhostClient(session.EndPoint, session.CatalogDigest.ToArray(), vehicle, JoinFlow.NowMs);
            Next();
        }

        RemotePlayer? GhostSeenHere() => Game?.Roster.Players.FirstOrDefault(p => p.Name == GhostClient.PlayerName);

        RemotePlayer? HostSeenByGhost() => _ghost?.Roster.Players.FirstOrDefault(p => p.Id == Game?.Roster.OwnId);

        bool BothSidesSeeEachOther() =>
            GhostSeenHere() is { } ghost && ghost.Motion.Count > 0
            && HostSeenByGhost() is { } host && host.Vehicle.SectionCount == Game!.AnnouncedSections && _ghost!.Roster.SnapshotsApplied >= 20;

        // O fantasma é desenhado com atraso; comparar com o último envio só vale com o ônibus parado.
        bool HostIsStill() => Game?.LastSent is { } sent && sent.Sections.All(p => p.Velocity.Length() < StillMetresPerSecond);

        void CheckGhostPosition()
        {
            InterpolatedState? ghost = GhostSeenHere()!.Motion.Sample(JoinFlow.NowMs);
            LocalVehicleState? host = Game!.LastSent;
            Note($"fantasma visto aqui: {ghost?.Sections[0].Position}; ônibus local: {host?.Sections[0].Position}; " +
                 $"recebidos pelo fantasma: {_ghost!.Roster.SnapshotsApplied}, descartes aqui: {string.Join(", ", Game.Roster.Drops.Select(d => d.Key + "=" + d.Value))}");
            float distance = ghost == null || host == null ? float.MaxValue
                : System.Numerics.Vector3.Distance(ghost.Sections[0].Position, host.Sections[0].Position + new System.Numerics.Vector3(GhostClient.OffsetMetres, 0, 0));
            Check(distance < SameSpotMetres, $"fantasma aparece a {GhostClient.OffsetMetres} m do ônibus em coordenadas de mapa (erro {distance:0.00} m)");
            Next();
        }

        void ForceOriginShift()
        {
            _mapBeforeShift = Game!.LastSent!.Sections[0].Position;
            _anchorBeforeShift = Game.Anchor.Offset;
            _worldBeforeShift = PBSLoaderCommonUtils.Veiculos.Veiculo.Raiz.position;
            Il2Cpp.FloatingOriginMove? mover = Il2Cpp.FloatingOriginMove.instance;
            if (mover == null) Note("sem FloatingOriginMove neste mapa");
            else mover.MoveSaPorra(ForcedShift);
            Next();
        }

        void CheckShift()
        {
            Vector3 anchorMoved = Game!.Anchor.Offset - _anchorBeforeShift;
            Vector3 worldMoved = PBSLoaderCommonUtils.Veiculos.Veiculo.Raiz.position - _worldBeforeShift;
            Note($"deslocamento: âncora {anchorMoved}, ônibus {worldMoved}; âncora na cena {Game.Anchor.SceneName}");
            if (anchorMoved.magnitude < 1f)
            {
                Note("o jogo não deslocou a origem neste mapa; a checagem de mapa ficou sem efeito");
            }
            else
            {
                Check((anchorMoved - worldMoved).magnitude < SameSpotMetres, "âncora e ônibus andaram juntos no deslocamento");
                float drift = System.Numerics.Vector3.Distance(Game.LastSent!.Sections[0].Position, _mapBeforeShift);
                Check(drift < SameSpotMetres, $"posição de mapa igual antes e depois do deslocamento (diferença {drift:0.00} m)");
            }
            _ghost?.Dispose();
            _ghost = null;
            SceneManager.LoadScene(0);
            Next();
        }

        protected override void BeforeQuit()
        {
            _ghost?.Dispose();
            _ghost = null;
            base.BeforeQuit();
        }
    }
}
