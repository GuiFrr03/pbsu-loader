using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MelonLoader;
using PBSLoaderCommonInterface;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>Painel com os jogadores da partida, o ônibus e a distância de cada um e o estado do carregamento.</summary>
    internal sealed class PlayersPanel
    {
        internal const string Shortcut = "Ctrl+Alt+J";

        readonly Func<SessionClient?> _game;
        readonly Func<PrivateRoomHost?> _activeHost;
        readonly Painel _panel;

        internal PlayersPanel(Func<SessionClient?> game, MelonPreferences_Entry<bool> animate, Action openVehicleSwitch, Func<PrivateRoomHost?>? activeHost = null)
        {
            _game = game;
            _activeHost = activeHost ?? (() => null);
            _panel = Paineis.Criar(PBSLoaderCommonMultiplayerMod.ModName, "jogadores", "Jogadores no servidor", Shortcut);
            _panel.Texto(Summary)
                .Se(() => _activeHost() != null)
                .Secao("Sala privada (Host)")
                .Valor("Sala", () => _activeHost()?.Config.RoomName ?? "—")
                .Valor("Endereço", HostAddressText)
                .Botoes(("Copiar endereço", CopyHostAddress))
                .FimSe()
                .Se(() => _game() is { IsPrivateRoom: true })
                .Texto(() => $"Visual P2P: {_game()?.LocalVisualStatus ?? "—"}")
                .FimSe()
                .Se(() => _game() != null)
                .Texto(() => _game()?.IsLocalProtected == true
                    ? "Proteção anti-colisão ativa (spawn / reposicionamento)."
                    : "Colisões ativas com outros jogadores.")
                .Botoes(("Trocar ônibus / pintura", () =>
                {
                    _panel.Fechar();
                    openVehicleSwitch();
                }))
                .FimSe()
                .Lista(Rows, r => r.Name, OnRowClicked, detalhe: r => r.Detail, vazio: "Ninguém além de você por enquanto.")
                .Preferencia(animate);
        }

        internal bool IsOpen => _panel.Aberto;

        internal void Toggle() => _panel.Alternar();

        internal void Close() => _panel.Fechar();

        sealed record Row(ushort PlayerId, string Name, string Detail, float Distance);

        string HostAddressText()
        {
            PrivateRoomHost? host = _activeHost();
            if (host == null) return "—";
            IReadOnlyList<ShareableAddress> addrs = PrivateRoomHost.DetectShareAddresses(host.Port);
            return addrs.Count > 0 ? $"{addrs[0].AddressText} ({addrs[0].Label})" : $"porta UDP {host.Port}";
        }

        void CopyHostAddress()
        {
            PrivateRoomHost? host = _activeHost();
            if (host == null) return;
            IReadOnlyList<ShareableAddress> addrs = PrivateRoomHost.DetectShareAddresses(host.Port);
            string addr = addrs.Count > 0 ? addrs[0].AddressText : $"127.0.0.1:{host.Port}";
            GUIUtility.systemCopyBuffer = addr;
            PBSLoaderCommonUtils.Interface.Avisos.Notificar(
                PBSLoaderCommonMultiplayerMod.ModName, "p2p-ip",
                PBSLoaderCommonUtils.Interface.Gravidade.Info,
                "Endereço copiado",
                $"Envie {addr} para seus amigos.");
        }

        void OnRowClicked(Row row)
        {
            PrivateRoomHost? host = _activeHost();
            if (host == null) return;
            Telas.Confirmar(
                "Expulsar jogador",
                $"Deseja expulsar {row.Name} da sua sala privada?",
                "Expulsar",
                () => host.Kick(row.PlayerId));
        }

        string Summary()
        {
            SessionClient? game = _game();
            if (game == null) return "Fora de um servidor.";
            int others = game.Roster.Players.Count;
            if (game.IsPrivateRoom)
            {
                string hint = _activeHost() != null && others > 0 ? " (clique em um jogador para expulsar)" : "";
                return others == 0 ? "Só você está na sala privada." : $"Você e mais {others} amigo{(others == 1 ? "" : "s")} na sala.{hint}";
            }
            return others == 0 ? "Só você está no servidor." : $"Você e mais {others} jogador{(others == 1 ? "" : "es")}.";
        }

        IReadOnlyList<Row> Rows()
        {
            SessionClient? game = _game();
            if (game == null) return Array.Empty<Row>();
            bool p2p = game.IsPrivateRoom;
            var rows = new List<Row>();
            foreach (RemotePlayer player in game.Roster.Players)
            {
                game.Puppets.TryGet(player.Id, out RemotePuppet? puppet);
                float? distance = puppet?.DistanceToCamera;
                string where = distance == null ? "sem posição ainda" : FormatDistance(distance.Value);
                rows.Add(new Row(player.Id, player.Name, $"{VehicleName(player.Vehicle.VehicleId)} · {where} · {Status(puppet, p2p)}", distance ?? float.MaxValue));
            }
            return rows.OrderBy(r => r.Distance).ToList();
        }

        static string FormatDistance(float metres) =>
            metres < 1000f ? $"{metres:0} m" : (metres / 1000f).ToString("0.0", CultureInfo.GetCultureInfo("pt-BR")) + " km";

        static string VehicleName(string vehicleId) =>
            vehicleId.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) ? vehicleId.Substring(0, vehicleId.Length - 4) : vehicleId;

        static string Status(RemotePuppet? puppet, bool p2p)
        {
            if (puppet == null) return "aguardando";
            if (puppet.ActiveDisplay == Protocol.Visual.DisplayLod.Lod0) return p2p ? "visível" : "visível (LOD0)";
            if (puppet.ActiveDisplay == Protocol.Visual.DisplayLod.Lod1) return "visível (LOD1)";
            if (puppet.ActiveDisplay == Protocol.Visual.DisplayLod.Lod2) return "visível (LOD2)";
            if (puppet.DesiredDisplay == Protocol.Visual.DisplayLod.Hidden && puppet.DistanceToCamera != null) return "fora de alcance";
            return puppet.Visual.State switch
            {
                VisualState.Fetching when puppet.Visual.Progress is float done => $"recebendo {done * 100:0}%",
                VisualState.Fetching => "conferindo o cache",
                VisualState.Building => "montando",
                VisualState.Ready => "montando",
                VisualState.Unavailable => "sem modelo no servidor",
                VisualState.Failed => "modelo não carregou",
                _ => p2p ? "aguardando visual P2P" : "na fila",
            };
        }
    }
}
