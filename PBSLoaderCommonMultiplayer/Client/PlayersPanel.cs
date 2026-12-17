using System;
using System.Collections.Generic;
using System.Globalization;
using MelonLoader;
using PBSLoaderCommonInterface;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Sync;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>Central da sessão multiplayer durante a partida: jogadores, controles do host, opções rápidas e saída.</summary>
    internal sealed class PlayersPanel
    {
        internal const string Shortcut = "Ctrl+Alt+J";

        readonly Func<SessionClient?> _game;
        readonly Func<string> _sessionName;
        readonly Func<string?> _mapName;
        readonly Func<string> _localPlayerName;
        readonly Func<PrivateRoomHost?> _activeHost;
        readonly Action _leaveToMenu;
        readonly Painel _panel;

        int _tab;
        bool _showDiagnostics;

        internal PlayersPanel(
            Func<SessionClient?> game,
            Func<string> sessionName,
            Func<string?> mapName,
            Func<string> localPlayerName,
            MelonPreferences_Entry<bool> animate,
            MelonPreferences_Entry<int> remoteVolume,
            MelonPreferences_Entry<bool> chatVisible,
            MelonPreferences_Entry<bool> feedVisible,
            MelonPreferences_Entry<bool> acceptRides,
            Action openVehicleSwitch,
            Action leaveToMenu,
            Func<PrivateRoomHost?>? activeHost = null)
        {
            _game = game;
            _sessionName = sessionName;
            _mapName = mapName;
            _localPlayerName = localPlayerName;
            _leaveToMenu = leaveToMenu;
            _activeHost = activeHost ?? (() => null);

            _panel = Paineis.Criar(PBSLoaderCommonMultiplayerMod.ModName, "jogadores", "Sessão Multiplayer", Shortcut);
            _panel.Largura = 460f;
            _panel
                .Abas(() => _tab, i => _tab = Math.Clamp(i, 0, 1),
                    () => $"Jogadores ({TotalOnline()})",
                    () => "Opções")
                .Se(() => _tab == 0 && _game() == null)
                .Alerta(() => "Você não está em uma partida multiplayer no momento.", NivelAlerta.Info, "Fora de sessão")
                .FimSe()
                .Se(() => _tab == 0 && _game() != null)
                .Valor("Sessão", () => _activeHost() != null ? $"{_sessionName()} (Host)" : _sessionName())
                .Valor("Mapa", () => _mapName() ?? "—")
                .FimSe()
                .Se(() => _tab == 0 && _activeHost() != null)
                .Secao("Sua sala privada")
                .Valor("Endereço", HostAddressText)
                .BotaoAcao("Copiar endereço para amigos", CopyHostAddress, icone: Icones.Link)
                .Alerta(() => "Fechar o jogo ou voltar ao menu principal encerra a sala para todos os amigos.", NivelAlerta.Info)
                .FimSe()
                .Se(() => _tab == 0 && _game() != null)
                .Secao("Na pista")
                .Texto(Summary)
                .Lista(Rows, r => r.Name, OnRowClicked, detalhe: r => r.Detail, altura: 0f, vazio: "Nenhum jogador conectado.")
                .Secao("Ações")
                .BotaoAcao("Trocar ônibus / pintura", () =>
                {
                    _panel.Fechar();
                    openVehicleSwitch();
                }, icone: Icones.Onibus)
                .BotaoAcao("Sair da sessão", ConfirmLeave, perigo: true, icone: Icones.Desligar)
                .FimSe()
                .Se(() => _tab == 1)
                .Secao("Carona")
                .Preferencia(acceptRides)
                .Secao("Áudio e visual")
                .Preferencia(remoteVolume, 0f, 100f, 5f)
                .Preferencia(chatVisible)
                .Preferencia(feedVisible)
                .Preferencia(animate)
                .SecaoRecolhivel("Diagnóstico técnico", () => _showDiagnostics, v => _showDiagnostics = v)
                .FimSe()
                .Se(() => _tab == 1 && _showDiagnostics)
                .Valor("Proteção anti-colisão", () => _game() == null ? "—" : _game()!.IsLocalProtected ? "Ativa (spawn)" : "Desativada")
                .Valor("Visual P2P", () => _game() is { IsPrivateRoom: true } g ? (g.LocalVisualStatus ?? "—") : "Servidor dedicado")
                .FimSe();
        }

        internal bool IsOpen => _panel.Aberto;

        internal void Toggle() => _panel.Alternar();

        internal void Close() => _panel.Fechar();

        internal int TotalOnline()
        {
            SessionClient? game = _game();
            return game == null ? 0 : game.Roster.Players.Count + 1;
        }

        sealed record Row(ushort PlayerId, bool IsLocal, string Name, string Detail, float Distance);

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
                $"Envie {addr} para seus amigos colarem em Adicionar IP.");
        }

        void OnRowClicked(Row row)
        {
            if (row.IsLocal) return;
            SessionClient? game = _game();
            if (game != null && game.Roster.OwnId is ushort own && game.Rides.Rides.RideOf(row.PlayerId)?.DriverId == own)
            {
                Telas.Confirmar(
                    "Tirar do ônibus",
                    $"Deseja tirar {row.Name} do seu ônibus? Essa pessoa só poderá subir de novo depois que você trocar de ônibus.",
                    "Tirar",
                    () => game.Rides.Eject(row.PlayerId));
                return;
            }
            PrivateRoomHost? host = _activeHost();
            if (host == null) return;
            Telas.Confirmar(
                "Expulsar jogador",
                $"Deseja expulsar {row.Name} da sua sala privada?",
                "Expulsar",
                () => host.Kick(row.PlayerId));
        }

        void ConfirmLeave()
        {
            bool isHost = _activeHost() != null;
            string title = isHost ? "Encerrar sala privada?" : "Sair da sessão?";
            string body = isHost
                ? "Você é o Host desta sala. Voltar ao menu principal vai encerrar a sala e desconectar todos os amigos conectados."
                : "Você vai desconectar da partida atual e voltar ao menu principal.";
            string confirm = isHost ? "Encerrar sala" : "Sair";
            Telas.Confirmar(title, body, confirm, () =>
            {
                _panel.Fechar();
                _leaveToMenu();
            });
        }

        string Summary()
        {
            SessionClient? game = _game();
            if (game == null) return "";
            int others = game.Roster.Players.Count;
            if (game.IsPrivateRoom)
            {
                if (others == 0) return "Só você está na sala privada.";
                string hint = _activeHost() != null ? " Clique em um nome para expulsar." : "";
                return $"Você e mais {others} amigo{(others == 1 ? "" : "s")} na sala.{hint}";
            }
            return others == 0 ? "Só você está no servidor." : $"Você e mais {others} jogador{(others == 1 ? "" : "es")}.";
        }

        IReadOnlyList<Row> Rows()
        {
            SessionClient? game = _game();
            if (game == null) return Array.Empty<Row>();
            bool p2p = game.IsPrivateRoom;
            bool isHost = _activeHost() != null;
            var rows = new List<Row>(game.Roster.Players.Count + 1);

            string rawLocal = (_localPlayerName() ?? "").Trim();
            string localBase = rawLocal.Length > 0 ? rawLocal : "Você";
            string localName = isHost ? $"{localBase} (você · Host)" : $"{localBase} (você)";
            string localState = RideStatus(game, game.Roster.OwnId ?? 0) ?? (game.IsLocalWalking ? "a pé" : "dirigindo");
            rows.Add(new Row(game.Roster.OwnId ?? 0, IsLocal: true, localName, $"{VehicleName(game.LocalVehicle.VehicleId)} · {localState}", -1f));

            var remotes = new List<Row>(game.Roster.Players.Count);
            foreach (RemotePlayer player in game.Roster.Players)
            {
                game.Puppets.TryGet(player.Id, out RemotePuppet? puppet);
                float? distance = puppet?.DistanceToCamera;
                string where = distance == null ? "localizando…" : FormatDistance(distance.Value);
                string status = RideStatus(game, player.Id) ?? (game.IsPlayerWalking(player.Id) ? "a pé" : Status(puppet, p2p));
                remotes.Add(new Row(player.Id, IsLocal: false, player.Name, $"{VehicleName(player.Vehicle.VehicleId)} · {where} · {status}", distance ?? float.MaxValue));
            }
            remotes.Sort((a, b) =>
            {
                int cmp = a.Distance.CompareTo(b.Distance);
                return cmp != 0 ? cmp : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            });
            rows.AddRange(remotes);
            return rows;
        }

        static string? RideStatus(SessionClient game, ushort playerId)
        {
            RideState? ride = game.Rides.Rides.RideOf(playerId);
            if (ride == null) return null;
            if (ride.DriverId == game.Roster.OwnId) return "no seu ônibus (clique para tirar)";
            string driver = game.Roster.TryGet(ride.DriverId, out RemotePlayer d) ? d.Name : "outro jogador";
            return $"de carona com {driver}";
        }

        static string FormatDistance(float metres) =>
            metres < 1000f
                ? $"{Math.Round(metres).ToString("0", CultureInfo.InvariantCulture)} m"
                : (metres / 1000f).ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',') + " km";

        static string VehicleName(string vehicleId) =>
            vehicleId.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) ? vehicleId.Substring(0, vehicleId.Length - 4) : vehicleId;

        static string Status(RemotePuppet? puppet, bool p2p)
        {
            if (puppet == null) return "aguardando";
            if (puppet.ActiveDisplay == Protocol.Visual.DisplayLod.Lod0) return "visível";
            if (puppet.ActiveDisplay == Protocol.Visual.DisplayLod.Lod1) return "visível (distante)";
            if (puppet.ActiveDisplay == Protocol.Visual.DisplayLod.Lod2) return "visível (longe)";
            if (puppet.DesiredDisplay == Protocol.Visual.DisplayLod.Hidden && puppet.DistanceToCamera != null) return "fora de alcance";
            return puppet.Visual.State switch
            {
                VisualState.Fetching when puppet.Visual.Progress is float done => $"carregando {done * 100:0}%",
                VisualState.Fetching => "conferindo cache",
                VisualState.Building => "montando",
                VisualState.Ready => "montando",
                VisualState.Unavailable => "sem modelo",
                VisualState.Failed => "não carregou",
                _ => p2p ? "aguardando ônibus" : "na fila",
            };
        }
    }
}
