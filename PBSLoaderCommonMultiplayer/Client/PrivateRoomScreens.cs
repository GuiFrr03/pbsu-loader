using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using PBSLoaderCommonInterface;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Host;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using PBSLoaderCommonUtils.Partida;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>Destino de uma entrada em sala privada P2P: ou o próprio jogador abrindo a sala, ou entrando num amigo.</summary>
    internal sealed record PrivateRoomTarget(
        bool IsHost,
        PrivateRoomConfig? HostConfig,
        int HostPort,
        IPEndPoint? GuestEndPoint,
        byte[]? ExpectedPublicKey,
        string? Password,
        string DisplayName);

    /// <summary>
    /// Telas do modo Sala Privada P2P (LAN / Radmin VPN / Hamachi): escolha de mapa + configurações da sala pelo host,
    /// e seleção livre de qualquer ônibus e pintura instalados na pasta local do jogador (sem lista estática de mods).
    /// </summary>
    internal sealed class PrivateRoomScreens : IDisposable
    {
        static readonly string[] HostSteps = { "Sala", "Ônibus", "Pintura", "Linha" };
        static readonly string[] GuestSteps = { "Servidor", "Ônibus", "Pintura", "Linha" };
        static readonly byte[] MaxPlayerOptions = { 4, 8, 12, 16 };
        const string DefaultSkinLabel = "(Pintura padrão)";

        readonly Func<string> _playerName;
        readonly Func<string> _guestPassword;
        readonly Action _backToServers;
        readonly Action _openProfileModal;
        readonly Func<PrivateRoomTarget, LocalMapInfo, LocalBusInfo, string?, string?> _enterLine;
        readonly Func<LocalMapInfo, LocalBusInfo, string?, string?> _switchVehicle;

        readonly Dictionary<string, PreviewImage> _busPreviews = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, PreviewImage> _skinPreviews = new(StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<LocalMapInfo> _maps = Array.Empty<LocalMapInfo>();
        IReadOnlyList<LocalBusInfo> _buses = Array.Empty<LocalBusInfo>();
        IReadOnlyList<ShareableAddress> _shareAddresses = Array.Empty<ShareableAddress>();

        bool _isHostFlow;
        bool _inSessionMode;
        bool _showAdvancedNetwork;
        bool _showDrivingOptions;
        ServerEntry? _guestServer;
        LocalMapInfo? _selectedMap;
        LocalBusInfo? _selectedBus;
        string? _selectedSkin;
        string _roomName = "";
        string _roomPassword = "";
        int _maxPlayersIndex = 1; // 8 jogadores
        string _portText = ServerAddress.DefaultPort.ToString(CultureInfo.InvariantCulture);
        string? _enterError;

        internal PrivateRoomScreens(
            Func<string> playerName,
            Func<string> guestPassword,
            Action backToServers,
            Func<PrivateRoomTarget, LocalMapInfo, LocalBusInfo, string?, string?> enterLine,
            Func<LocalMapInfo, LocalBusInfo, string?, string?> switchVehicle,
            Action? openProfileModal = null)
        {
            _playerName = playerName;
            _guestPassword = guestPassword;
            _backToServers = backToServers;
            _openProfileModal = openProfileModal ?? (() => { });
            _enterLine = enterLine;
            _switchVehicle = switchVehicle;

            CreateRoom = BuildCreateRoom();
            Buses = BuildBuses();
            Skins = BuildSkins();
        }

        internal TelaCheia CreateRoom { get; }
        internal TelaCheia Buses { get; }
        internal TelaCheia Skins { get; }
        internal bool InSessionMode => _inSessionMode;

        /// <summary>Abre o assistente para criar uma nova sala privada P2P.</summary>
        internal void OpenCreateRoom()
        {
            _isHostFlow = true;
            _inSessionMode = false;
            _guestServer = null;
            _enterError = null;
            if (string.IsNullOrWhiteSpace(_roomName))
            {
                string who = (_playerName() ?? "").Trim();
                _roomName = who.Length > 0 ? $"Sala de {who}" : "Sala Privada";
            }
            RefreshLocalMaps();
            RefreshShareAddresses();
            CreateRoom.Abrir();
        }

        /// <summary>Abre o seletor de ônibus local para entrar numa sala privada de um amigo.</summary>
        internal void OpenJoin(ServerEntry server, LocalMapInfo localMap)
        {
            _isHostFlow = false;
            _inSessionMode = false;
            _guestServer = server;
            _selectedMap = localMap;
            _enterError = null;
            RefreshLocalBuses();
            ConfigureBusAndSkinChrome();
            Buses.Abrir();
        }

        /// <summary>Abre o seletor de ônibus local durante uma sala privada ativa para trocar de veículo sem desconectar.</summary>
        internal void OpenInSessionSwitch(LocalMapInfo currentMap)
        {
            _inSessionMode = true;
            _selectedMap = currentMap;
            _enterError = null;
            RefreshLocalBuses();
            ConfigureBusAndSkinChrome();
            Buses.Abrir();
        }

        void ConfigureBusAndSkinChrome()
        {
            if (_inSessionMode)
            {
                Buses.Titulo = "Trocar ônibus";
                Buses.Trilha = "Multiplayer · Troca de ônibus";
                Buses.Etapas = null;
                Skins.Titulo = "Trocar pintura";
                Skins.Trilha = "Multiplayer · Troca de ônibus";
                Skins.Etapas = null;
            }
            else
            {
                string[] steps = _isHostFlow ? HostSteps : GuestSteps;
                Buses.Titulo = "Escolha seu ônibus";
                Buses.Trilha = "Multiplayer · Sala privada (P2P)";
                Buses.Etapas = steps;
                Skins.Titulo = "Escolha a pintura";
                Skins.Trilha = "Multiplayer · Sala privada (P2P)";
                Skins.Etapas = steps;
            }
        }

        internal void CloseAll()
        {
            _inSessionMode = false;
            if (Skins.Aberta) Skins.Fechar();
            if (Buses.Aberta) Buses.Fechar();
            if (CreateRoom.Aberta) CreateRoom.Fechar();
        }

        internal void ClearPreviews()
        {
            foreach (PreviewImage img in _busPreviews.Values) img.Dispose();
            _busPreviews.Clear();
            foreach (PreviewImage img in _skinPreviews.Values) img.Dispose();
            _skinPreviews.Clear();
        }

        void RefreshLocalMaps()
        {
            _maps = LocalModCatalog.ScanMaps(Caminhos.ModsDeMapas);
            if (_selectedMap == null || !_maps.Any(m => string.Equals(m.MapFile, _selectedMap.MapFile, StringComparison.OrdinalIgnoreCase)))
                _selectedMap = _maps.FirstOrDefault();
        }

        void RefreshLocalBuses()
        {
            ClearPreviews();
            _buses = LocalModCatalog.ScanBuses(Caminhos.ModsDeOnibus);
            if (_selectedBus == null || !_buses.Any(b => string.Equals(b.Id, _selectedBus.Id, StringComparison.OrdinalIgnoreCase)))
                SelectBus(_buses.FirstOrDefault());
            else
                SelectBus(_buses.First(b => string.Equals(b.Id, _selectedBus.Id, StringComparison.OrdinalIgnoreCase)));
        }

        void RefreshShareAddresses() => _shareAddresses = PrivateRoomHost.DetectShareAddresses(ParsedPort());

        void SelectBus(LocalBusInfo? bus)
        {
            _selectedBus = bus;
            _enterError = null;
            _selectedSkin = bus is { Skins.Count: > 0 } ? bus.Skins[0] : DefaultSkinLabel;
            if (bus != null) EnsureBusPreview(bus);
        }

        void SelectSkin(string skin)
        {
            _selectedSkin = skin;
            _enterError = null;
            if (_selectedBus != null && skin != DefaultSkinLabel) EnsureSkinPreview(_selectedBus, skin);
        }

        int ParsedPort() =>
            int.TryParse(_portText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p is >= 1024 and <= 65535
                ? p
                : ServerAddress.DefaultPort;

        bool IsPortValid() =>
            int.TryParse(_portText?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int p) && p is >= 1024 and <= 65535;

        string PrimaryShareAddress() =>
            _shareAddresses.Count > 0
                ? _shareAddresses[0].AddressText
                : $"127.0.0.1:{ParsedPort()}";

        void CopyPrimaryAddress()
        {
            RefreshShareAddresses();
            string addr = PrimaryShareAddress();
            GUIUtility.systemCopyBuffer = addr;
            PBSLoaderCommonUtils.Interface.Avisos.Notificar(
                PBSLoaderCommonMultiplayerMod.ModName, "p2p-ip",
                PBSLoaderCommonUtils.Interface.Gravidade.Info,
                "Endereço copiado",
                $"Envie {addr} para seus amigos colarem em Multiplayer → Adicionar.");
        }

        bool HasVpnAddress() =>
            _shareAddresses.Any(a =>
                a.Label.Contains("Radmin", StringComparison.OrdinalIgnoreCase)
                || a.Label.Contains("Hamachi", StringComparison.OrdinalIgnoreCase)
                || a.Label.Contains("VPN", StringComparison.OrdinalIgnoreCase)
                || a.Label.Contains("ZeroTier", StringComparison.OrdinalIgnoreCase)
                || a.Label.Contains("Tailscale", StringComparison.OrdinalIgnoreCase));

        bool IsPlayerNameDefaultOrInvalid()
        {
            string name = (_playerName() ?? "").Trim();
            return Protocol.Validation.TextRules.NormalizePlayerName(name) == null
                || string.Equals(name, "Jogador", StringComparison.OrdinalIgnoreCase);
        }

        string NetworkAlertTitle() =>
            _shareAddresses.Count == 0 ? "Sem rede detectada"
            : HasVpnAddress() ? "Rede virtual pronta"
            : "Somente rede local (LAN)";

        NivelAlerta NetworkAlertLevel() =>
            _shareAddresses.Count == 0 ? NivelAlerta.Perigo
            : HasVpnAddress() ? NivelAlerta.Info
            : NivelAlerta.Aviso;

        string NetworkAlertBody() =>
            _shareAddresses.Count == 0
                ? "Nenhum endereço IPv4 foi detectado. Verifique sua conexão ou abra o Radmin VPN / Hamachi."
                : HasVpnAddress()
                    ? $"Rede virtual ({_shareAddresses[0].Label}) detectada. Amigos na mesma rede veem a sala na aba LAN ou podem colar seu endereço em Adicionar IP."
                    : "Nenhuma VPN detectada. Na mesma rede Wi-Fi/LAN funciona direto; para amigos fora de casa, conectem-se no Radmin VPN ou Hamachi.";

        TelaCheia BuildCreateRoom()
        {
            TelaCheia screen = Telas.Criar(PBSLoaderCommonMultiplayerMod.ModName, "criar-sala", "Criar sala privada");
            screen.Trilha = "Multiplayer · Sala privada (P2P)";
            screen.Etapas = HostSteps;
            screen.Etapa = 0;
            screen.Lista(() => _maps, m => m.Name, m => { _selectedMap = m; _enterError = null; }, m => m == _selectedMap,
                    m => m.MapFile, "Nenhum mapa mod (*.map.txt) encontrado na pasta de mapas.", busca: true)
                .AcaoDaLista("Atualizar mapas", () => { RefreshLocalMaps(); RefreshShareAddresses(); }, Icones.Atualizar)
                .Resumo(BuildCreateHero, "Sala privada")
                .Voltar(_backToServers)
                .Avancar(() => "Escolher ônibus", () => CreateRoomBlocker() == null, () =>
                {
                    RefreshLocalBuses();
                    ConfigureBusAndSkinChrome();
                    Buses.Abrir();
                })
                .Status(() => CreateRoomBlocker() ?? $"Mapa: {_selectedMap!.Name} · até {MaxPlayerOptions[_maxPlayersIndex]} jogadores");

            screen.Detalhes
                .Se(IsPlayerNameDefaultOrInvalid)
                .Alerta(
                    () => Protocol.Validation.TextRules.NormalizePlayerName((_playerName() ?? "").Trim()) == null
                        ? "Seu nome de motorista é inválido. Altere antes de abrir a sala."
                        : "Você está usando o nome padrão \"Jogador\". Troque para seus amigos te identificarem facilmente.",
                    () => Protocol.Validation.TextRules.NormalizePlayerName((_playerName() ?? "").Trim()) == null ? NivelAlerta.Perigo : NivelAlerta.Aviso,
                    () => "Seu perfil")
                .BotaoAcao("Alterar meu nome", _openProfileModal, icone: Icones.Contato)
                .FimSe()
                .Secao("Configuração da sala")
                .Campo("Nome da sala", () => _roomName, v => _roomName = v ?? "", "nome exibido para seus amigos",
                    v => string.IsNullOrWhiteSpace(v) ? "Digite um nome para a sala." : null)
                .Campo("Senha (opcional)", () => _roomPassword, v => _roomPassword = v ?? "", "vazio = sala aberta")
                .Secao("Limite de jogadores")
                .Abas(() => _maxPlayersIndex, i => _maxPlayersIndex = Math.Clamp(i, 0, MaxPlayerOptions.Length - 1),
                    () => "4", () => "8", () => "12", () => "16")
                .Secao("Convite para amigos")
                .Alerta(NetworkAlertBody, NetworkAlertLevel, NetworkAlertTitle)
                .Valor("Seu endereço", () => _shareAddresses.Count > 0 ? $"{_shareAddresses[0].AddressText} ({_shareAddresses[0].Label})" : "Nenhum IPv4 detectado")
                .BotaoAcao("Copiar endereço", CopyPrimaryAddress, icone: Icones.Link)
                .SecaoRecolhivel("Opções avançadas (porta e rede)", () => _showAdvancedNetwork, v => _showAdvancedNetwork = v)
                .Se(() => _showAdvancedNetwork)
                .Campo("Porta UDP", () => _portText, v => { _portText = v ?? ""; RefreshShareAddresses(); }, "padrão 7777",
                    _ => IsPortValid() ? null : "Use uma porta entre 1024 e 65535.")
                .FimSe()
                .Se(() => _showAdvancedNetwork && _shareAddresses.Count > 1)
                .Valor("Alternativo", () => $"{_shareAddresses[1].AddressText} ({_shareAddresses[1].Label})")
                .FimSe();

            return screen;
        }

        TelaCheia BuildBuses()
        {
            TelaCheia screen = Telas.Criar(PBSLoaderCommonMultiplayerMod.ModName, "p2p-onibus", "Escolha seu ônibus");
            screen.Trilha = "Multiplayer · Sala privada (P2P)";
            screen.Etapas = HostSteps;
            screen.Etapa = 1;
            screen.Lista(() => _buses, b => b.DisplayName, SelectBus, b => b == _selectedBus,
                    b => b.Skins.Count > 0 ? $"{b.Skins.Count} pintura(s)" : "Pintura padrão",
                    "Nenhum ônibus mod (*.ini) encontrado na sua pasta de ônibus.", busca: true)
                .AcaoDaLista("Atualizar", RefreshLocalBuses, Icones.Atualizar)
                .Previa(() => BusPreviewTexture(_selectedBus), () => _selectedBus == null ? "Escolha qualquer ônibus instalado no seu jogo" : _selectedBus.DisplayName)
                .Resumo(BuildBusHero, "Prévia")
                .Voltar(() =>
                {
                    if (_inSessionMode)
                    {
                        _inSessionMode = false;
                        ClearPreviews();
                        screen.Fechar();
                    }
                    else if (_isHostFlow)
                    {
                        CreateRoom.Abrir();
                    }
                    else
                    {
                        _backToServers();
                    }
                })
                .Avancar(() => _selectedBus is { Skins.Count: > 0 } ? "Escolher pintura" : (_inSessionMode ? "Trocar ônibus" : "Escolher linha"),
                    () => _selectedBus != null && _selectedMap != null,
                    () =>
                    {
                        if (_selectedBus == null) return;
                        if (_selectedBus.Skins.Count > 0)
                        {
                            if (_selectedSkin == null || !_selectedBus.Skins.Contains(_selectedSkin, StringComparer.Ordinal))
                                _selectedSkin = _selectedBus.Skins[0];
                            EnsureSkinPreview(_selectedBus, _selectedSkin);
                            Skins.Abrir();
                        }
                        else
                        {
                            FinishSelection(null);
                        }
                    })
                .Status(() => _enterError ?? (_selectedBus == null
                    ? "Escolha um ônibus instalado."
                    : _inSessionMode
                        ? $"Trocar para {_selectedBus.DisplayName} (recarrega o mapa mantendo a sala)"
                        : $"{_selectedBus.DisplayName} · modo P2P com visual compartilhado"));

            screen.Detalhes
                .Se(() => _inSessionMode)
                .Alerta(
                    () => _isHostFlow
                        ? "Trocar de ônibus recarrega o mapa e reinicia o trajeto atual. Sua sala privada continua aberta sem desconectar seus amigos."
                        : "Trocar de ônibus recarrega o mapa e reinicia o trajeto atual, sem sair da sala privada.",
                    NivelAlerta.Aviso,
                    "Troca durante a partida")
                .FimSe()
                .Secao("Sala privada")
                .Valor("Sala", CurrentRoomDisplayName)
                .Valor("Mapa", () => _selectedMap?.Name ?? "—")
                .Alerta(() => "Qualquer ônibus instalado pode ser usado — o visual é compartilhado direto com seus amigos.", NivelAlerta.Info)
                .SecaoRecolhivel(() => $"Opções de condução · {ContentScreens.VehicleOptionsSummary()}", () => _showDrivingOptions, v => _showDrivingOptions = v)
                .Se(() => _showDrivingOptions);
            ContentScreens.AddVehicleOptions(screen.Detalhes);
            screen.Detalhes.FimSe();
            return screen;
        }

        TelaCheia BuildSkins()
        {
            TelaCheia screen = Telas.Criar(PBSLoaderCommonMultiplayerMod.ModName, "p2p-pintura", "Escolha a pintura");
            screen.Trilha = "Multiplayer · Sala privada (P2P)";
            screen.Etapas = HostSteps;
            screen.Etapa = 2;
            screen.Lista(SkinList, SkinDisplayName, SelectSkin, s => s == _selectedSkin,
                    s => s == DefaultSkinLabel ? "Padrão" : "Pintura local",
                    "Sem pinturas cadastradas.", busca: true)
                .Previa(SkinPreviewTexture, () => _selectedBus?.DisplayName ?? "")
                .Resumo(BuildSkinHero, "Pintura")
                .Voltar(() => Buses.Abrir())
                .Avancar(() => _inSessionMode ? "Trocar ônibus" : (_isHostFlow ? "Escolher linha (criar sala)" : "Escolher linha"),
                    () => _selectedBus != null && _selectedMap != null,
                    () => FinishSelection(_selectedSkin == DefaultSkinLabel ? null : _selectedSkin))
                .Status(() => _enterError ?? (_selectedSkin != null ? $"Pintura: {SkinDisplayName(_selectedSkin)}" : "Escolha uma pintura."));

            screen.Detalhes
                .Se(() => _inSessionMode)
                .Alerta(
                    () => _isHostFlow
                        ? "Trocar de ônibus recarrega o mapa e reinicia o trajeto atual. Sua sala continua aberta para seus amigos."
                        : "Trocar de ônibus recarrega o mapa e reinicia o trajeto atual, sem sair da sala.",
                    NivelAlerta.Aviso,
                    "Troca durante a partida")
                .FimSe()
                .Secao("Resumo")
                .Valor("Sala", CurrentRoomDisplayName)
                .Valor("Mapa", () => _selectedMap?.Name ?? "—")
                .Valor("Ônibus", () => _selectedBus?.DisplayName ?? "—")
                .Valor("Pintura", () => _selectedSkin != null ? SkinDisplayName(_selectedSkin) : "Padrão")
                .SecaoRecolhivel(() => $"Opções de condução · {ContentScreens.VehicleOptionsSummary()}", () => _showDrivingOptions, v => _showDrivingOptions = v)
                .Se(() => _showDrivingOptions);
            ContentScreens.AddVehicleOptions(screen.Detalhes);
            screen.Detalhes.FimSe();
            return screen;
        }

        void FinishSelection(string? skin)
        {
            if (_selectedMap == null || _selectedBus == null) return;
            _enterError = null;
            if (_inSessionMode)
            {
                LocalMapInfo map = _selectedMap;
                LocalBusInfo bus = _selectedBus;
                string extra = _isHostFlow
                    ? "\n\nComo você é o Host, a sala privada continuará aberta e seus amigos não serão desconectados."
                    : "\n\nVocê continuará conectado à sala privada.";
                Telas.Confirmar(
                    "Trocar ônibus agora?",
                    $"Carregar \"{bus.DisplayName}\"{(skin != null ? $" ({SkinDisplayName(skin)})" : "")}?\n\nO mapa será recarregado e o trajeto atual será reiniciado.{extra}",
                    "Trocar ônibus",
                    () =>
                    {
                        string? err = _switchVehicle(map, bus, skin);
                        if (err != null)
                        {
                            _enterError = err;
                            ErrorModal.Show("Não deu para trocar o ônibus", err);
                            return;
                        }
                        ClearPreviews();
                        CloseAll();
                    });
                return;
            }

            PrivateRoomTarget target = _isHostFlow
                ? new PrivateRoomTarget(
                    IsHost: true,
                    HostConfig: new PrivateRoomConfig(_roomName.Trim(), _selectedMap.Name, MaxPlayerOptions[_maxPlayersIndex], string.IsNullOrEmpty(_roomPassword) ? null : _roomPassword),
                    HostPort: ParsedPort(),
                    GuestEndPoint: null,
                    ExpectedPublicKey: null,
                    Password: string.IsNullOrEmpty(_roomPassword) ? null : _roomPassword,
                    DisplayName: _roomName.Trim())
                : new PrivateRoomTarget(
                    IsHost: false,
                    HostConfig: null,
                    HostPort: 0,
                    GuestEndPoint: _guestServer?.EndPoint,
                    ExpectedPublicKey: _guestServer?.Info?.ServerPublicKey,
                    Password: _guestPassword(),
                    DisplayName: CurrentRoomDisplayName());

            string? error = _enterLine(target, _selectedMap, _selectedBus, skin);
            if (error != null)
            {
                _enterError = error;
                ErrorModal.Show("Não deu para entrar na sala", error);
                return;
            }
            ClearPreviews();
            CloseAll();
        }

        string? CreateRoomBlocker()
        {
            if (Protocol.Validation.TextRules.NormalizePlayerName((_playerName() ?? "").Trim()) == null)
                return "Defina um nome de motorista válido antes de criar a sala.";
            if (_selectedMap == null) return "Escolha um mapa instalado para abrir a sala.";
            if (string.IsNullOrWhiteSpace(_roomName)) return "Digite um nome para a sala.";
            if (!IsPortValid()) return "Porta UDP inválida (use 1024 a 65535).";
            return null;
        }

        ResumoCentral? BuildCreateHero()
        {
            if (_selectedMap == null) return null;
            string netKind = _shareAddresses.Count == 0 ? "Sem IPv4" : HasVpnAddress() ? _shareAddresses[0].Label : "LAN local";
            (string, string)[] metrics =
            {
                ("Mapa", _selectedMap.Name),
                ("Limite", $"até {MaxPlayerOptions[_maxPlayersIndex]}"),
                ("Acesso", string.IsNullOrEmpty(_roomPassword) ? "Aberta" : "Com senha"),
                ("Rede", netKind),
            };
            string addr = _shareAddresses.Count > 0 ? $"{_shareAddresses[0].AddressText} ({_shareAddresses[0].Label})" : "Configure Radmin VPN, Hamachi ou LAN";
            bool alert = _shareAddresses.Count == 0 || !HasVpnAddress();
            string highlight = _shareAddresses.Count == 0
                ? "Nenhum endereço de rede detectado. Verifique sua rede ou abra o Radmin VPN / Hamachi."
                : !HasVpnAddress()
                    ? "Somente rede local (LAN) detectada. Todos precisam ter este mapa instalado; para amigos fora de casa, use Radmin VPN ou Hamachi."
                    : "Todos precisam ter este mapa instalado. Cada jogador escolhe qualquer ônibus próprio — o visual é enviado automaticamente.";
            return new ResumoCentral("Sala privada (P2P)", string.IsNullOrWhiteSpace(_roomName) ? "Sala Privada" : _roomName.Trim(),
                $"Endereço sugerido: {addr}", metrics, highlight, alert);
        }

        ResumoCentral? BuildBusHero()
        {
            if (_selectedBus == null) return null;
            (string, string)[] metrics =
            {
                ("Mapa", _selectedMap?.Name ?? "—"),
                ("Pinturas", _selectedBus.Skins.Count.ToString(CultureInfo.InvariantCulture)),
                ("Modo", "P2P (LOD0 completo)"),
            };
            return new ResumoCentral("Seu ônibus local", _selectedBus.DisplayName, _selectedBus.Id, metrics,
                "Este ônibus e a pintura escolhida serão compartilhados diretamente com quem entrar na sala.");
        }

        ResumoCentral? BuildSkinHero()
        {
            if (_selectedBus == null) return null;
            string skinName = _selectedSkin != null ? SkinDisplayName(_selectedSkin) : "Padrão";
            (string, string)[] metrics =
            {
                ("Ônibus", _selectedBus.DisplayName),
                ("Mapa", _selectedMap?.Name ?? "—"),
                ("Modo", "P2P (sem LOD)"),
            };
            return new ResumoCentral("Pintura selecionada", skinName, _selectedBus.DisplayName, metrics,
                _inSessionMode
                    ? "Clique em Trocar ônibus para carregar este veículo sem fechar a sala."
                    : "Avance para escolher a linha e entrar na pista.");
        }

        IReadOnlyList<string> SkinList() =>
            _selectedBus is { Skins.Count: > 0 } ? _selectedBus.Skins : new[] { DefaultSkinLabel };

        string CurrentRoomDisplayName() =>
            _isHostFlow
                ? (string.IsNullOrWhiteSpace(_roomName) ? "Sala Privada" : _roomName.Trim())
                : (_guestServer?.Info?.ServerName ?? _guestServer?.Address.ToString() ?? "Sala Privada");

        static string SkinDisplayName(string skinFile)
        {
            if (skinFile == DefaultSkinLabel) return DefaultSkinLabel;
            string stem = Path.GetFileNameWithoutExtension(skinFile);
            return string.IsNullOrWhiteSpace(stem) ? skinFile : stem;
        }

        void EnsureBusPreview(LocalBusInfo bus)
        {
            if (string.IsNullOrEmpty(bus.PreviewPath) || _busPreviews.ContainsKey(bus.Id)) return;
            var img = new PreviewImage();
            _busPreviews[bus.Id] = img;
            string path = bus.PreviewPath;
            Task.Run(() =>
            {
                try
                {
                    byte[] bytes = File.ReadAllBytes(path);
                    Telas.NaThreadPrincipal(() => img.Load(bytes));
                }
                catch
                {
                }
            });
        }

        void EnsureSkinPreview(LocalBusInfo bus, string skinFile)
        {
            string key = bus.Id + "|" + skinFile;
            if (_skinPreviews.ContainsKey(key)) return;
            string? path = LocalModCatalog.FindSkinPreview(bus, skinFile);
            if (path == null) return;
            var img = new PreviewImage();
            _skinPreviews[key] = img;
            Task.Run(() =>
            {
                try
                {
                    byte[] bytes = File.ReadAllBytes(path);
                    Telas.NaThreadPrincipal(() => img.Load(bytes));
                }
                catch
                {
                }
            });
        }

        Texture? BusPreviewTexture(LocalBusInfo? bus) =>
            bus != null && _busPreviews.TryGetValue(bus.Id, out PreviewImage? img) ? img.Texture : null;

        Texture? SkinPreviewTexture()
        {
            if (_selectedBus == null) return null;
            if (_selectedSkin != null && _skinPreviews.TryGetValue(_selectedBus.Id + "|" + _selectedSkin, out PreviewImage? skinImg) && skinImg.Texture != null)
                return skinImg.Texture;
            return BusPreviewTexture(_selectedBus);
        }

        public void Dispose() => ClearPreviews();
    }
}
