using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using PBSLoaderCommonInterface;
using PBSLoaderCommonMultiplayer.Protocol.Content;

namespace PBSLoaderCommonMultiplayer.Client
{
    internal sealed record ContentRow(ContentKind Kind, string Name, string ItemName, string ManifestSha256, long TotalBytes, CatalogVehicle? Vehicle);

    internal sealed class ContentScreens
    {
        /// <summary>Acima disso o download pede confirmação com o tamanho e o espaço livre.</summary>
        internal const long ConfirmAboveBytes = 100L << 20;

        readonly Func<ContentSession?> _session;
        readonly Func<ContentRow, string?, string?> _enterLine;
        string? _enterError;
        ContentCatalog? _rowsOf;
        ContentRow? _mapRow;
        IReadOnlyList<ContentRow> _vehicleRows = Array.Empty<ContentRow>();
        bool _inSessionMode;
        bool _showDrivingOptions;

        /// <summary><paramref name="enterLine"/> leva o ônibus e a pintura escolhidos para a tela de linha; devolve o motivo se não der.</summary>
        internal ContentScreens(Func<ContentSession?> session, Action backToServers, Func<ContentRow, string?, string?> enterLine)
        {
            _session = session;
            _enterLine = enterLine;
            Vehicles = BuildVehicles(backToServers);
            Skins = BuildSkins();
        }

        internal TelaCheia Vehicles { get; }

        internal TelaCheia Skins { get; }

        /// <summary>Quando verdadeiro, as telas estão abertas durante uma partida ativa para trocar ônibus sem desconectar.</summary>
        internal bool InSessionMode
        {
            get => _inSessionMode;
            set
            {
                _inSessionMode = value;
                ConfigureChrome();
            }
        }

        void ConfigureChrome()
        {
            if (_inSessionMode)
            {
                Vehicles.Titulo = "Trocar ônibus";
                Vehicles.Trilha = "Multiplayer · Troca de ônibus";
                Vehicles.Etapas = null;
                Skins.Titulo = "Trocar pintura";
                Skins.Trilha = "Multiplayer · Troca de ônibus";
                Skins.Etapas = null;
            }
            else
            {
                Vehicles.Titulo = "Escolha o ônibus";
                Vehicles.Trilha = "Multiplayer · Servidor dedicado";
                Vehicles.Etapas = ServerScreen.Steps;
                Skins.Titulo = "Escolha a pintura";
                Skins.Trilha = "Multiplayer · Servidor dedicado";
                Skins.Etapas = ServerScreen.Steps;
            }
        }

        internal ContentRow? SelectedVehicle { get; set; }

        internal string? SelectedSkin { get; set; }

        ContentSession? Session => _session();

        internal ContentRow? MapRow
        {
            get
            {
                SyncCatalog();
                return _mapRow;
            }
        }

        internal IReadOnlyList<ContentRow> VehicleRows()
        {
            SyncCatalog();
            return _vehicleRows;
        }

        internal IReadOnlyList<string> SkinRows() =>
            SelectedVehicle?.Vehicle?.Skins ?? (IReadOnlyList<string>)Array.Empty<string>();

        void SyncCatalog()
        {
            ContentCatalog? catalog = Session?.Catalog;
            if (catalog == _rowsOf) return;
            _rowsOf = catalog;
            if (catalog == null)
            {
                _mapRow = null;
                _vehicleRows = Array.Empty<ContentRow>();
                SelectedVehicle = null;
                SelectedSkin = null;
                return;
            }
            _mapRow = new ContentRow(ContentKind.Map, catalog.Map.Name, catalog.Map.Name, catalog.Map.ManifestSha256, catalog.Map.TotalBytes, null);
            _vehicleRows = catalog.Vehicles
                .Select(v => new ContentRow(ContentKind.Bus, v.DisplayName, v.Folder, v.ManifestSha256, v.TotalBytes, v))
                .ToList();
            SelectedVehicle = null;
            SelectedSkin = null;
            if (_vehicleRows.Count > 0) SelectVehicle(_vehicleRows[0]);
        }

        internal void SelectVehicle(ContentRow row)
        {
            SelectedVehicle = row;
            _enterError = null;
            if (row.Vehicle != null)
            {
                SelectedSkin = row.Vehicle.Skins.Count > 0 ? row.Vehicle.Skins[0] : null;
                Session?.Plan(row.Kind, row.ManifestSha256, row.ItemName);
                Session?.Preview(row.Vehicle);
            }
            else
            {
                SelectedSkin = null;
            }
        }

        internal void SelectSkin(string skin)
        {
            SelectedSkin = skin;
            _enterError = null;
            if (SelectedVehicle?.Vehicle != null) Session?.SkinPreview(SelectedVehicle.Vehicle, skin);
        }

        TelaCheia BuildVehicles(Action backToServers)
        {
            TelaCheia screen = Telas.Criar(PBSLoaderCommonMultiplayerMod.ModName, "veiculo", "Escolha o ônibus");
            screen.Trilha = "Multiplayer · Servidor dedicado";
            screen.Etapas = ServerScreen.Steps;
            screen.Etapa = 1;
            screen.Lista(VehicleRows, r => r.Name, SelectVehicle, r => r == SelectedVehicle, RowSummary,
                    "O servidor não oferece ônibus.", busca: true)
                .Situacao(() => Session?.LoadingCatalog == true ? "Lendo o conteúdo do servidor…" : null, () => Session?.CatalogError,
                    () => Session?.LoadCatalog())
                .Previa(() => PreviewOf(SelectedVehicle), () => PreviewNote(SelectedVehicle))
                .Resumo(() => BuildVehicleHero(SelectedVehicle), "Prévia")
                .Voltar(() =>
                {
                    if (InSessionMode)
                    {
                        InSessionMode = false;
                        screen.Fechar();
                    }
                    else
                    {
                        backToServers();
                    }
                })
                .Avancar(VehicleActionLabel, VehicleActionEnabled, VehicleAction)
                .Status(VehicleStatus);
            BuildVehicleDetails(screen.Detalhes);
            return screen;
        }

        TelaCheia BuildSkins()
        {
            TelaCheia screen = Telas.Criar(PBSLoaderCommonMultiplayerMod.ModName, "pintura", "Escolha a pintura");
            screen.Trilha = "Multiplayer · Servidor dedicado";
            screen.Etapas = ServerScreen.Steps;
            screen.Etapa = 2;
            screen.Lista(SkinRows, SkinDisplayName, SelectSkin, s => s == SelectedSkin, SkinDetail,
                    "Este ônibus não tem pinturas cadastradas.", busca: true)
                .Previa(SkinPreviewTexture, () => PreviewNote(SelectedVehicle))
                .Resumo(BuildSkinHero, "Pintura")
                .Voltar(() => Vehicles.Abrir())
                .Avancar(() => InSessionMode ? "Trocar ônibus" : "Escolher linha", () => SelectedVehicle != null && SelectedSkin != null, SkinAction)
                .Status(SkinStatus);
            BuildSkinDetails(screen.Detalhes);
            return screen;
        }

        string? MapAlertMessage()
        {
            ContentRow? map = MapRow;
            ItemState? state = map == null ? null : StateOf(map);
            if (map == null || state == null || state.Installed || state.Downloading) return null;
            if (state.Error != null) return state.Error;
            if (state.Plan != null && Session != null && Session.FreeBytes > 0 && state.Plan.Fetch.BytesToDownload > Session.FreeBytes)
                return $"Faltam {Bytes(state.Plan.Fetch.BytesToDownload)} para o mapa, mas há apenas {Bytes(Session.FreeBytes)} livres no disco.";
            return "O mapa do servidor é obrigatório. Use o botão abaixo para instalar o mapa antes de entrar.";
        }

        NivelAlerta MapAlertLevel()
        {
            ContentRow? map = MapRow;
            ItemState? state = map == null ? null : StateOf(map);
            if (state?.Error != null) return NivelAlerta.Perigo;
            if (state?.Plan != null && Session != null && Session.FreeBytes > 0 && state.Plan.Fetch.BytesToDownload > Session.FreeBytes)
                return NivelAlerta.Perigo;
            return NivelAlerta.Aviso;
        }

        string MapAlertTitle()
        {
            ContentRow? map = MapRow;
            ItemState? state = map == null ? null : StateOf(map);
            if (state?.Error != null) return "Erro no mapa";
            if (state?.Plan != null && Session != null && Session.FreeBytes > 0 && state.Plan.Fetch.BytesToDownload > Session.FreeBytes)
                return "Espaço insuficiente";
            return "Mapa obrigatório";
        }

        void BuildVehicleDetails(Painel details)
        {
            details
                .Se(() => InSessionMode)
                .Alerta(() => "Trocar de ônibus recarrega o mapa e reinicia o trajeto atual, sem desconectar do servidor.", NivelAlerta.Aviso, "Troca durante a partida")
                .FimSe()
                .Se(() => Session?.Catalog != null)
                .Secao("Mapa do servidor")
                .Valor("Servidor", () => Session?.Catalog?.ServerName ?? "—")
                .Valor("Mapa", () => Session?.Catalog?.Map.Name ?? "—")
                .Valor("Situação", () => MapRow is { } map ? RowSummary(map) : "—")
                .Alerta(MapAlertMessage, MapAlertLevel, MapAlertTitle)
                .FimSe()
                .Se(() => StateOf(MapRow)?.Downloading == true)
                .Barra("Progresso do mapa", () => StateOf(MapRow)?.Progress ?? 0, () => ProgressOrEmpty(StateOf(MapRow)))
                .BotaoAcao("Cancelar download do mapa", () => CancelDownloadOf(MapRow), perigo: true, icone: Icones.Fechar)
                .FimSe()
                .Se(() => StateOf(SelectedVehicle)?.Error != null)
                .Alerta(() => StateOf(SelectedVehicle)?.Error ?? "", NivelAlerta.Perigo, "Erro no ônibus")
                .FimSe()
                .Se(() => StateOf(SelectedVehicle)?.Downloading == true)
                .Secao("Download do ônibus")
                .Barra("Progresso", () => StateOf(SelectedVehicle)?.Progress ?? 0, () => ProgressOrEmpty(StateOf(SelectedVehicle)))
                .BotaoAcao("Cancelar download", () => CancelDownloadOf(SelectedVehicle), perigo: true, icone: Icones.Fechar)
                .FimSe()
                .Se(() => !string.IsNullOrWhiteSpace(SelectedVehicle?.Vehicle?.AuthorUrl))
                .Valor("Autor", () => SelectedVehicle?.Vehicle?.AuthorUrl ?? "")
                .FimSe()
                .SecaoRecolhivel(() => $"Opções de condução · {VehicleOptionsSummary()}", () => _showDrivingOptions, v => _showDrivingOptions = v)
                .Se(() => _showDrivingOptions);
            AddVehicleOptions(details);
            details.FimSe();
        }

        internal static string VehicleOptionsSummary()
        {
            string gear = PrefBool("usarCambioManual", false) ? "Manual" : "Automático";
            return PrefBool("usarCobrador", false) ? $"{gear} · Cobrador" : gear;
        }

        internal static void AddVehicleOptions(Painel details)
        {
            details.Abas(() => PrefBool("usarCambioManual", false) ? 1 : 0, i => SetPrefBool("usarCambioManual", i == 1), () => "Automático", () => "Manual")
                .Chave("Pedal de embreagem", () => PrefBool("usarEmbreagem", false), v => SetPrefBool("usarEmbreagem", v))
                .Chave("Iniciar com motor ligado", () => PrefBool("iniciarLigado", true), v => SetPrefBool("iniciarLigado", v))
                .Chave("Freio de estacionamento", () => PrefBool("freioEstacionamento", true), v => SetPrefBool("freioEstacionamento", v))
                .Chave("Exibir cobrador", () => PrefBool("usarCobrador", false), v => SetPrefBool("usarCobrador", v))
                .Chave("Placas personalizadas", () => PrefBool("usarPlacas", true), v => SetPrefBool("usarPlacas", v));
        }

        static bool PrefBool(string key, bool fallback) =>
            Il2Cpp.MepPrefs.hasInitialized ? Il2Cpp.MepPrefs.GetInt(key, fallback ? 1 : 0) != 0 : fallback;

        static void SetPrefBool(string key, bool value)
        {
            if (!Il2Cpp.MepPrefs.hasInitialized) return;
            Il2Cpp.MepPrefs.SetInt(key, value ? 1 : 0);
            Il2Cpp.MepPrefs.SaveNow();
        }

        void BuildSkinDetails(Painel details)
        {
            details
                .Se(() => InSessionMode)
                .Alerta(() => "Trocar de ônibus recarrega o mapa e reinicia o trajeto atual, sem desconectar do servidor.", NivelAlerta.Aviso, "Troca durante a partida")
                .FimSe()
                .Se(() => SelectedVehicle != null && Session?.Catalog != null)
                .Secao("Resumo")
                .Valor("Servidor", () => Session?.Catalog?.ServerName ?? "—")
                .Valor("Mapa", () => Session?.Catalog?.Map.Name ?? "—")
                .Valor("Ônibus", () => SelectedVehicle?.Name ?? "—")
                .Valor("Pintura", () => SelectedSkin != null ? SkinDisplayName(SelectedSkin) : "—")
                .FimSe()
                .SecaoRecolhivel(() => $"Opções de condução · {VehicleOptionsSummary()}", () => _showDrivingOptions, v => _showDrivingOptions = v)
                .Se(() => _showDrivingOptions);
            AddVehicleOptions(details);
            details.FimSe();
        }

        ResumoCentral? BuildVehicleHero(ContentRow? row)
        {
            if (row == null) return null;
            ItemState? state = StateOf(row);
            string subtitle = Session?.Catalog != null ? $"Servidor: {Session.Catalog.ServerName}" : "";
            (string, string)[] metrics =
            {
                ("Tamanho", Bytes(row.TotalBytes)),
                ("Situação", ShortState(state)),
                ("Pinturas", row.Vehicle?.Skins.Count.ToString(CultureInfo.InvariantCulture) ?? "—"),
            };

            string? highlight;
            bool alert = false;
            if (state?.Error != null)
            {
                alert = true;
                highlight = state.Error;
            }
            else
            {
                string note = PreviewNote(row);
                highlight = string.IsNullOrWhiteSpace(note) ? RowSummary(row) : note;
            }
            return new ResumoCentral("Ônibus do servidor", row.Name, subtitle, metrics, highlight, alert);
        }

        ResumoCentral? BuildSkinHero()
        {
            if (SelectedVehicle == null) return null;
            string skinName = SelectedSkin != null ? SkinDisplayName(SelectedSkin) : "Sem pintura";
            (string, string)[] metrics =
            {
                ("Ônibus", SelectedVehicle.Name),
                ("Mapa", Session?.Catalog?.Map.Name ?? "—"),
                ("Pinturas", SelectedVehicle.Vehicle?.Skins.Count.ToString(CultureInfo.InvariantCulture) ?? "—"),
            };
            return new ResumoCentral("Pintura selecionada", skinName, SelectedVehicle.Name, metrics,
                InSessionMode
                    ? "Clique em Trocar ônibus para carregar este veículo sem sair do servidor."
                    : "Avance para escolher a linha e entrar na partida.");
        }

        ItemState? StateOf(ContentRow? row) => row == null ? null : Session?.State(row.ManifestSha256);

        internal string RowSummary(ContentRow row)
        {
            ItemState? state = StateOf(row);
            if (state == null) return Bytes(row.TotalBytes);
            if (state.Downloading) return "Baixando " + Progress(state);
            if (state.Error != null) return state.Error;
            if (state.Installed) return "Instalado";
            string summary = PlanSummary(state, row);
            return state.Notice == null ? summary : state.Notice + " " + summary;
        }

        static string PlanSummary(ItemState state, ContentRow row)
        {
            if (state.Planning) return "Conferindo o que você já tem…";
            if (state.Plan == null) return Bytes(row.TotalBytes);
            long download = state.Plan.Fetch.BytesToDownload;
            return download == 0 ? "Pronto para instalar (copiado dos seus mods)" : "Falta baixar " + Bytes(download);
        }

        static string ShortState(ItemState? state)
        {
            if (state == null) return "Disponível";
            if (state.Downloading) return $"{(int)(state.Progress * 100)}%";
            if (state.Error != null) return "Erro";
            if (state.Installed) return "Instalado";
            if (state.Planning) return "Conferindo…";
            if (state.Plan == null) return "Pendente";
            long download = state.Plan.Fetch.BytesToDownload;
            return download == 0 ? "Pronto" : "Baixar " + Bytes(download);
        }

        static string SkinDisplayName(string skinFile)
        {
            string stem = Path.GetFileNameWithoutExtension(skinFile);
            return string.IsNullOrWhiteSpace(stem) ? skinFile : stem;
        }

        string SkinDetail(string skinFile)
        {
            IReadOnlyList<string> all = SkinRows();
            return all.Count > 0 && all[0] == skinFile ? "Pintura padrão" : "Pintura";
        }

        UnityEngine.Texture? PreviewOf(ContentRow? row) =>
            row?.Vehicle == null || Session == null ? null : Session.Preview(row.Vehicle).Texture;

        UnityEngine.Texture? SkinPreviewTexture()
        {
            if (SelectedVehicle?.Vehicle == null || Session == null) return null;
            if (SelectedSkin != null)
            {
                PreviewImage? skinPreview = Session.SkinPreview(SelectedVehicle.Vehicle, SelectedSkin);
                if (skinPreview?.Texture != null) return skinPreview.Texture;
            }
            return Session.Preview(SelectedVehicle.Vehicle).Texture;
        }

        string PreviewNote(ContentRow? row)
        {
            if (row == null) return "Escolha um ônibus";
            if (row.Vehicle == null) return "Mapa " + row.Name;
            return Session?.Preview(row.Vehicle).Note ?? "";
        }

        /// <summary>Por que o último "Escolher linha" não abriu a tela de linha; null se abriu.</summary>
        internal string? EnterError => _enterError;

        string VehicleActionLabel()
        {
            ContentRow? map = MapRow;
            if (map == null) return "Carregando…";
            if (StateOf(map)?.Installed != true) return ActionLabel(map, "Continuar", "mapa");
            return ActionLabel(SelectedVehicle, "Escolher pintura", "ônibus");
        }

        bool VehicleActionEnabled()
        {
            ContentRow? map = MapRow;
            if (map == null) return false;
            if (StateOf(map)?.Installed != true) return ActionEnabled(map, installedAction: false);
            return ActionEnabled(SelectedVehicle, installedAction: true);
        }

        internal void VehicleAction()
        {
            ContentRow? map = MapRow;
            if (map == null) return;
            if (StateOf(map)?.Installed != true)
            {
                Download(map);
                return;
            }
            if (SelectedVehicle == null) return;
            if (StateOf(SelectedVehicle)?.Installed != true)
            {
                Download(SelectedVehicle);
                return;
            }
            OpenSkins();
        }

        internal void OpenSkins()
        {
            if (SelectedVehicle?.Vehicle == null) return;
            IReadOnlyList<string> skins = SelectedVehicle.Vehicle.Skins;
            if (SelectedSkin == null || !skins.Contains(SelectedSkin, StringComparer.Ordinal))
                SelectedSkin = skins.Count > 0 ? skins[0] : null;
            if (SelectedSkin != null) Session?.SkinPreview(SelectedVehicle.Vehicle, SelectedSkin);
            _enterError = null;
            Skins.Abrir();
        }

        internal void SkinAction()
        {
            if (SelectedVehicle == null || SelectedSkin == null) return;
            if (InSessionMode)
            {
                ContentRow vehicle = SelectedVehicle;
                string skin = SelectedSkin;
                Telas.Confirmar(
                    "Trocar ônibus agora?",
                    $"Carregar \"{vehicle.Name}\" ({SkinDisplayName(skin)})?\n\nO mapa será recarregado e o trajeto atual será reiniciado, sem sair do servidor.",
                    "Trocar ônibus",
                    () => ShowEnterError(_enterError = _enterLine(vehicle, skin), "Não deu para trocar o ônibus"));
                return;
            }
            ShowEnterError(_enterError = _enterLine(SelectedVehicle, SelectedSkin), "Não deu para entrar no servidor");
        }

        static void ShowEnterError(string? error, string title)
        {
            if (error != null) ErrorModal.Show(title, error);
        }

        string VehicleStatus()
        {
            ContentRow? map = MapRow;
            if (map == null) return Session?.CatalogError ?? "Lendo o conteúdo do servidor…";
            ItemState? mapState = StateOf(map);
            if (mapState?.Installed != true) return "O mapa do servidor é obrigatório para entrar: " + RowSummary(map);
            if (SelectedVehicle == null) return "Escolha o ônibus que vai dirigir.";
            if (StateOf(SelectedVehicle)?.Installed == true) return "Mapa e ônibus prontos. Avance para escolher a pintura.";
            return RowSummary(SelectedVehicle);
        }

        string SkinStatus()
        {
            if (SelectedVehicle == null) return "Volte e escolha um ônibus.";
            if (_enterError != null) return _enterError;
            if (SelectedSkin == null) return "Escolha a pintura do ônibus.";
            return InSessionMode
                ? $"Pintura \"{SkinDisplayName(SelectedSkin)}\" pronta. Clique em Trocar ônibus para aplicar sem desconectar."
                : $"Pintura \"{SkinDisplayName(SelectedSkin)}\" pronta. Avance para escolher a linha.";
        }

        string ActionLabel(ContentRow? row, string whenInstalled, string what)
        {
            ItemState? state = row == null ? null : StateOf(row);
            if (row == null || state == null) return "Continuar";
            if (state.Installed) return whenInstalled;
            if (state.Downloading) return "Baixando " + Progress(state);
            if (PlanFailed(state)) return "Tentar de novo";
            if (state.Plan == null) return "Conferindo…";
            long download = state.Plan.Fetch.BytesToDownload;
            return download == 0 ? $"Instalar {what}" : $"Baixar {what} ({Bytes(download)})";
        }

        bool ActionEnabled(ContentRow? row, bool installedAction)
        {
            ItemState? state = row == null ? null : StateOf(row);
            if (state == null || state.Downloading || state.Planning) return false;
            if (state.Installed) return installedAction;
            return state.Plan != null || PlanFailed(state);
        }

        static bool PlanFailed(ItemState state) => state.Plan == null && !state.Planning && state.Error != null;

        void Download(ContentRow row)
        {
            ContentSession? session = Session;
            ItemState? state = StateOf(row);
            if (session == null || state == null) return;
            if (PlanFailed(state))
            {
                session.Plan(row.Kind, row.ManifestSha256, row.ItemName);
                return;
            }
            if (state.Plan == null) return;
            long download = state.Plan.Fetch.BytesToDownload;
            void Start() => session.Download(row.Kind, row.ManifestSha256, row.ItemName);
            if (session.FreeBytes > 0 && download > session.FreeBytes)
            {
                Telas.Confirmar($"Espaço insuficiente para {row.Name}",
                    $"O download precisa de {Bytes(download)}, mas há apenas {Bytes(session.FreeBytes)} livres no disco.\n\n" +
                    "Libere espaço antes de baixar para evitar falha no meio da instalação.",
                    "Tentar mesmo assim", Start);
                return;
            }
            if (download <= ConfirmAboveBytes)
            {
                Start();
                return;
            }
            Telas.Confirmar($"Baixar {row.Name}?",
                $"Vão ser baixados {Bytes(download)} do servidor {session.Server.Address}. Espaço livre no disco: {Bytes(session.FreeBytes)}.\n" +
                "O conteúdo fica na pasta do multiplayer (UserData), separado dos seus mods. Dá para cancelar e continuar depois.",
                $"Baixar {Bytes(download)}", Start);
        }

        static string ProgressOrEmpty(ItemState? state) => state != null ? Progress(state) : "";

        void CancelDownloadOf(ContentRow? row)
        {
            if (StateOf(row) is { } state) ContentSession.CancelDownload(state);
        }

        static string Progress(ItemState state) =>
            $"{(int)(state.Progress * 100)}% ({Bytes(System.Threading.Interlocked.Read(ref state.Done))} de {Bytes(state.Total)})";

        internal static string Bytes(long bytes)
        {
            CultureInfo invariant = CultureInfo.InvariantCulture;
            if (bytes >= 1L << 30) return (bytes / (double)(1L << 30)).ToString("0.0", invariant).Replace('.', ',') + " GB";
            if (bytes >= 1L << 20) return (bytes / (double)(1L << 20)).ToString("0", invariant) + " MB";
            if (bytes >= 1L << 10) return (bytes / (double)(1L << 10)).ToString("0", invariant) + " KB";
            return bytes.ToString(invariant) + " B";
        }
    }
}
