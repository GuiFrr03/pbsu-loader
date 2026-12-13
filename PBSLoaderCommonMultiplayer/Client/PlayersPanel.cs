using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MelonLoader;
using PBSLoaderCommonInterface;
using PBSLoaderCommonMultiplayer.Protocol.Sync;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>Painel com os jogadores da partida, o ônibus e a distância de cada um e o estado do carregamento.</summary>
    internal sealed class PlayersPanel
    {
        internal const string Shortcut = "Ctrl+Alt+J";

        readonly Func<SessionClient?> _game;
        readonly Painel _panel;

        internal PlayersPanel(Func<SessionClient?> game, MelonPreferences_Entry<bool> animate, Action openVehicleSwitch)
        {
            _game = game;
            _panel = Paineis.Criar(PBSLoaderCommonMultiplayerMod.ModName, "jogadores", "Jogadores no servidor", Shortcut);
            _panel.Texto(Summary)
                .Se(() => _game() != null)
                .Texto(() => _game()!.IsLocalProtected
                    ? "Proteção anti-colisão ativa (spawn / reposicionamento)."
                    : "Colisões ativas com outros jogadores.")
                .Botoes(("Trocar ônibus / pintura", () =>
                {
                    _panel.Fechar();
                    openVehicleSwitch();
                }))
                .FimSe()
                .Lista(Rows, r => r.Name, _ => { }, detalhe: r => r.Detail, vazio: "Ninguém além de você por enquanto.")
                .Preferencia(animate);
        }

        internal bool IsOpen => _panel.Aberto;

        internal void Toggle() => _panel.Alternar();

        internal void Close() => _panel.Fechar();

        sealed record Row(string Name, string Detail, float Distance);

        string Summary()
        {
            SessionClient? game = _game();
            if (game == null) return "Fora de um servidor.";
            int others = game.Roster.Players.Count;
            return others == 0 ? "Só você está no servidor." : $"Você e mais {others} jogador{(others == 1 ? "" : "es")}.";
        }

        IReadOnlyList<Row> Rows()
        {
            SessionClient? game = _game();
            if (game == null) return Array.Empty<Row>();
            var rows = new List<Row>();
            foreach (RemotePlayer player in game.Roster.Players)
            {
                game.Puppets.TryGet(player.Id, out RemotePuppet? puppet);
                float? distance = puppet?.DistanceToCamera;
                string where = distance == null ? "sem posição ainda" : FormatDistance(distance.Value);
                rows.Add(new Row(player.Name, $"{VehicleName(player.Vehicle.VehicleId)} · {where} · {Status(puppet)}", distance ?? float.MaxValue));
            }
            return rows.OrderBy(r => r.Distance).ToList();
        }

        static string FormatDistance(float metres) =>
            metres < 1000f ? $"{metres:0} m" : (metres / 1000f).ToString("0.0", CultureInfo.GetCultureInfo("pt-BR")) + " km";

        static string VehicleName(string vehicleId) =>
            vehicleId.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) ? vehicleId.Substring(0, vehicleId.Length - 4) : vehicleId;

        static string Status(RemotePuppet? puppet)
        {
            if (puppet == null) return "aguardando";
            if (puppet.ActiveDisplay == Protocol.Visual.DisplayLod.Lod0) return "visível (LOD0)";
            if (puppet.ActiveDisplay == Protocol.Visual.DisplayLod.Lod1) return "visível (LOD1)";
            if (puppet.ActiveDisplay == Protocol.Visual.DisplayLod.Lod2) return "visível (LOD2)";
            if (puppet.DesiredDisplay == Protocol.Visual.DisplayLod.Hidden && puppet.DistanceToCamera != null) return "fora de alcance";
            return puppet.Visual.State switch
            {
                VisualState.Fetching when puppet.Visual.Progress is float done => $"baixando {done * 100:0}%",
                VisualState.Fetching => "conferindo o cache",
                VisualState.Building => "montando",
                VisualState.Ready => "montando",
                VisualState.Unavailable => "sem modelo no servidor",
                VisualState.Failed => "modelo não carregou",
                _ => "na fila",
            };
        }
    }
}
