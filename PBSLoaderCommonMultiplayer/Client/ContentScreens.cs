using System;
using System.Collections.Generic;
using System.Globalization;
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
        readonly Func<ContentRow, string?> _enterLine;
        string? _enterError;
        ContentCatalog? _rowsOf;
        IReadOnlyList<ContentRow> _rows = Array.Empty<ContentRow>();

        /// <summary><paramref name="enterLine"/> leva o ônibus instalado para a tela de linha; devolve o motivo se não der.</summary>
        internal ContentScreens(Func<ContentSession?> session, Action back, Func<ContentRow, string?> enterLine)
        {
            _session = session;
            _enterLine = enterLine;
            Content = BuildContent(back);
            Vehicles = BuildVehicles();
        }

        internal TelaCheia Content { get; }

        internal TelaCheia Vehicles { get; }

        internal ContentRow? SelectedContent { get; set; }

        internal ContentRow? SelectedVehicle { get; set; }

        ContentSession? Session => _session();

        internal IReadOnlyList<ContentRow> Rows()
        {
            ContentCatalog? catalog = Session?.Catalog;
            if (catalog == _rowsOf) return _rows;
            _rowsOf = catalog;
            _rows = catalog == null ? Array.Empty<ContentRow>()
                : new[] { new ContentRow(ContentKind.Map, catalog.Map.Name, catalog.Map.Name, catalog.Map.ManifestSha256, catalog.Map.TotalBytes, null) }
                    .Concat(catalog.Vehicles.Select(v => new ContentRow(ContentKind.Bus, v.DisplayName, v.Folder, v.ManifestSha256, v.TotalBytes, v)))
                    .ToList();
            SelectedContent = _rows.Count > 0 ? _rows[0] : null;
            SelectedVehicle = null;
            return _rows;
        }

        internal IReadOnlyList<ContentRow> VehicleRows() => Rows().Where(r => r.Kind == ContentKind.Bus).ToList();

        internal ContentRow? MapRow => Rows().FirstOrDefault(r => r.Kind == ContentKind.Map);

        internal void Select(ContentRow row, bool vehicle)
        {
            if (vehicle) SelectedVehicle = row;
            else SelectedContent = row;
            _enterError = null;
            Session?.Plan(row.Kind, row.ManifestSha256, row.ItemName);
            if (row.Vehicle != null) Session?.Preview(row.Vehicle);
        }

        TelaCheia BuildContent(Action back)
        {
            TelaCheia screen = Telas.Criar(PBSLoaderCommonMultiplayerMod.ModName, "conteudo", "Conteúdo do servidor");
            screen.Trilha = "Multiplayer";
            screen.Etapas = ServerScreen.Steps;
            screen.Etapa = 1;
            screen.Lista(Rows, r => r.Name, r => Select(r, false), r => r == SelectedContent, r => ContentListSummary(r),
                    "O servidor não oferece nada.")
                .Situacao(() => Session?.LoadingCatalog == true ? "Lendo o conteúdo do servidor…" : null, () => Session?.CatalogError,
                    () => Session?.LoadCatalog())
                .Previa(() => PreviewOf(SelectedContent), () => PreviewNote(SelectedContent))
                .Resumo(() => BuildContentHero(SelectedContent), "Visão geral")
                .Voltar(back)
                .Avancar(() => MapActionLabel(), () => MapActionEnabled(), MapAction)
                .Status(() => MapStatus());
            BuildContentDetails(screen.Detalhes);
            return screen;
        }

        TelaCheia BuildVehicles()
        {
            TelaCheia screen = Telas.Criar(PBSLoaderCommonMultiplayerMod.ModName, "veiculo", "Escolha o ônibus");
            screen.Trilha = "Multiplayer";
            screen.Etapas = ServerScreen.Steps;
            screen.Etapa = 2;
            screen.Lista(VehicleRows, r => r.Name, r => Select(r, true), r => r == SelectedVehicle, r => RowSummary(r),
                    "O servidor não oferece ônibus.", busca: true)
                .Previa(() => PreviewOf(SelectedVehicle), () => PreviewNote(SelectedVehicle))
                .Resumo(() => BuildContentHero(SelectedVehicle), "Prévia")
                .Voltar(() => Content.Abrir())
                .Avancar(() => VehicleActionLabel(), () => VehicleActionEnabled(), VehicleAction)
                .Status(() => VehicleStatus());
            BuildVehicleDetails(screen.Detalhes);
            return screen;
        }

        void BuildContentDetails(Painel details)
        {
            details.Se(() => Session?.Catalog != null)
                .Secao("Servidor")
                .Valor("Nome", () => Session!.Catalog!.ServerName)
                .Valor("Mapa", () => Session!.Catalog!.Map.Name)
                .Valor("Ônibus", () => Session!.Catalog!.Vehicles.Count.ToString(CultureInfo.InvariantCulture))
                .FimSe()
                .Se(() => SelectedContent != null && Session != null)
                .Secao("Selecionado")
                .Valor("Tipo", () => SelectedContent!.Kind == ContentKind.Map ? "Mapa obrigatório" : "Ônibus")
                .Valor("Tamanho", () => Bytes(SelectedContent!.TotalBytes))
                .Valor("Situação", () => RowSummary(SelectedContent!))
                .FimSe()
                .Se(() => SelectedContent?.Vehicle != null)
                .Valor("Pinturas", () => SelectedContent!.Vehicle!.Skins.Count.ToString(CultureInfo.InvariantCulture))
                .FimSe()
                .Se(() => !string.IsNullOrWhiteSpace(SelectedContent?.Vehicle?.AuthorUrl))
                .Valor("Autor", () => SelectedContent!.Vehicle!.AuthorUrl!)
                .FimSe();
            BuildDownloadSection(details, () => SelectedContent);
        }

        void BuildVehicleDetails(Painel details)
        {
            details.Se(() => SelectedVehicle != null && Session != null)
                .Secao("Ônibus selecionado")
                .Valor("Nome", () => SelectedVehicle!.Name)
                .Valor("Tamanho", () => Bytes(SelectedVehicle!.TotalBytes))
                .Valor("Pinturas", () => SelectedVehicle!.Vehicle!.Skins.Count.ToString(CultureInfo.InvariantCulture))
                .Valor("Situação", () => RowSummary(SelectedVehicle!))
                .FimSe()
                .Se(() => !string.IsNullOrWhiteSpace(SelectedVehicle?.Vehicle?.AuthorUrl))
                .Valor("Autor", () => SelectedVehicle!.Vehicle!.AuthorUrl!)
                .FimSe();
            BuildDownloadSection(details, () => SelectedVehicle);
        }

        void BuildDownloadSection(Painel details, Func<ContentRow?> row)
        {
            details.Se(() => row() != null && StateOf(row()!)?.Downloading == true)
                .Secao("Download")
                .Barra("Progresso", () => StateOf(row()!)!.Progress, () => Progress(StateOf(row()!)!))
                .Botoes(("Cancelar download", () => ContentSession.CancelDownload(StateOf(row()!)!)))
                .FimSe();
        }

        ResumoCentral? BuildContentHero(ContentRow? row)
        {
            if (row == null) return null;
            ItemState? state = StateOf(row);
            string kind = row.Kind == ContentKind.Map ? "Mapa obrigatório" : "Ônibus do servidor";
            string subtitle = Session?.Catalog != null ? $"Servidor: {Session.Catalog.ServerName}" : "";
            string thirdLabel = row.Kind == ContentKind.Map ? "Ônibus" : "Pinturas";
            string thirdValue = row.Kind == ContentKind.Map
                ? Session?.Catalog?.Vehicles.Count.ToString(CultureInfo.InvariantCulture) ?? "—"
                : row.Vehicle?.Skins.Count.ToString(CultureInfo.InvariantCulture) ?? "—";

            (string, string)[] metrics =
            {
                ("Tamanho", Bytes(row.TotalBytes)),
                ("Situação", ShortState(row, state)),
                (thirdLabel, thirdValue),
            };

            string? highlight;
            bool alert = false;
            if (state?.Error != null)
            {
                alert = true;
                highlight = state.Error;
            }
            else if (row.Kind == ContentKind.Map)
            {
                highlight = state?.Installed == true
                    ? "Mapa instalado na pasta do multiplayer. Avance para escolher o ônibus."
                    : "O mapa do servidor é obrigatório para entrar. Os arquivos ficam isolados em UserData e não alteram seus mods.";
            }
            else
            {
                string note = PreviewNote(row);
                highlight = string.IsNullOrWhiteSpace(note) ? RowSummary(row) : note;
            }

            return new ResumoCentral(kind, row.Name, subtitle, metrics, highlight, alert);
        }

        string ContentListSummary(ContentRow row)
        {
            string kind = row.Kind == ContentKind.Map ? "Mapa" : "Ônibus";
            return $"{kind} · {RowSummary(row)}";
        }

        static string ShortState(ContentRow row, ItemState? state)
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

        ItemState? StateOf(ContentRow row) => Session?.State(row.ManifestSha256);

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

        UnityEngine.Texture? PreviewOf(ContentRow? row) =>
            row?.Vehicle == null || Session == null ? null : Session.Preview(row.Vehicle).Texture;

        string PreviewNote(ContentRow? row)
        {
            if (row == null) return "Escolha um item";
            if (row.Vehicle == null) return "Mapa " + row.Name;
            return Session?.Preview(row.Vehicle).Note ?? "";
        }

        string MapActionLabel() => ActionLabel(MapRow, "Escolher ônibus", "mapa");

        bool MapActionEnabled() => ActionEnabled(MapRow, installedAction: true);

        internal void MapAction()
        {
            ContentRow? map = MapRow;
            if (map == null) return;
            if (StateOf(map)?.Installed == true) Vehicles.Abrir();
            else Download(map);
        }

        string MapStatus()
        {
            ContentRow? map = MapRow;
            if (map == null) return Session?.CatalogError ?? "Lendo o conteúdo do servidor…";
            ItemState? state = StateOf(map);
            if (state?.Installed == true) return "Mapa pronto. Escolha o ônibus que vai dirigir.";
            return "O mapa do servidor é obrigatório para entrar: " + RowSummary(map);
        }

        /// <summary>Por que o último "Escolher linha" não abriu a tela de linha; null se abriu.</summary>
        internal string? EnterError => _enterError;

        string VehicleActionLabel() => ActionLabel(SelectedVehicle, "Escolher linha", "ônibus");

        bool VehicleActionEnabled() => ActionEnabled(SelectedVehicle, installedAction: true);

        internal void VehicleAction()
        {
            if (SelectedVehicle == null) return;
            if (StateOf(SelectedVehicle)?.Installed != true)
            {
                Download(SelectedVehicle);
                return;
            }
            _enterError = _enterLine(SelectedVehicle);
        }

        string VehicleStatus()
        {
            if (SelectedVehicle == null) return "Escolha o ônibus que vai dirigir.";
            if (_enterError != null) return _enterError;
            if (StateOf(SelectedVehicle)?.Installed == true) return "Ônibus pronto. Escolha a linha e entre no servidor.";
            return RowSummary(SelectedVehicle);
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
