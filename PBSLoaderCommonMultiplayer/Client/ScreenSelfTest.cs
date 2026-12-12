using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MelonLoader;
using MelonLoader.Utils;
using PBSLoaderCommonInterface;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Autoteste das telas contra um servidor de verdade (<c>--pbsloadercommonmultiplayer-teste-telas=host:porta</c>):
    /// captura a lista de servidores, o modal de adicionar servidor, o conteúdo, a escolha de ônibus,
    /// instala o mapa, baixa o menor ônibus com cancelamento e retomada e confere que um ônibus acima do limite pede confirmação.
    /// Grava <c>teste_telas.txt</c> e capturas <c>mp_*.png</c> e fecha o jogo.
    /// </summary>
    internal sealed class ScreenSelfTest : SelfTestBase
    {
        internal ScreenSelfTest(MultiplayerFlow flow, string address) : base(flow, address, "teste_telas.txt", "mp_")
        {
        }

        protected override void RunStep(int step)
        {
            switch (step)
            {
                case 0: ShowCommunityPopup(); break;
                case 1: WaitFor(Settled, 5, "popup da comunidade aberto", ClosePopupAndAddServer, "mp_popup_suporte"); break;
                case 2: WaitFor(() => Flow.Servers.Selected?.State == ServerState.Online && Settled(), 10, "servidor respondeu à consulta", OpenAddModal, "mp_servidores"); break;
                case 3: WaitFor(Settled, 5, "modal de adicionar servidor aberto", CloseModalAndOpenContent, "mp_modal_adicionar"); break;
                case 4: WaitFor(() => (MapState()?.Plan != null || MapState()?.Error != null) && Settled(), 60, "catálogo lido e mapa conferido", InstallMap, null); break;
                case 5: WaitFor(() => MapState()?.Installed == true, 180, "mapa instalado", SelectSmallestVehicle, null); break;
                case 6: WaitFor(() => VehicleReady() && Settled(), 60, "ônibus conferido e prévia carregada", StartVehicleDownload, "mp_veiculo"); break;
                case 7: WaitFor(() => VehicleState().Done > 0 || !VehicleState().Downloading, 60, "download do ônibus começou", CancelVehicle, "mp_baixando"); break;
                case 8: WaitFor(() => !VehicleState().Downloading && VehicleState().Plan != null, 60, "cancelamento devolveu o plano", ResumeVehicle, null); break;
                case 9: WaitFor(() => VehicleState().Installed, 300, "ônibus instalado depois de retomar", OpenSkinsScreen, null); break;
                case 10: WaitFor(Settled, 5, "tela de pintura aberta", PickLargeVehicle, "mp_pintura"); break;
                case 11: WaitFor(() => VehicleReady() && Settled(), 60, "segundo ônibus conferido", AskLargeVehicle, null); break;
                case 12: WaitFor(Settled, 5, "pedido de download grande", Finish, "mp_confirmar"); break;
            }
        }

        void ShowCommunityPopup()
        {
            Flow.Community.ShowNow();
            Next();
        }

        void ClosePopupAndAddServer()
        {
            Telas.FecharModal();
            AddServer();
        }

        void OpenAddModal()
        {
            Flow.Servers.OpenAddServerModal();
            Next();
        }

        void CloseModalAndOpenContent()
        {
            Telas.FecharModal();
            OpenContent();
        }

        void InstallMap()
        {
            Check(Flow.Session?.Catalog != null, "catálogo conferido pelo hash anunciado");
            ContentRow map = Flow.Content.MapRow!;
            Note("mapa: " + Flow.Content.RowSummary(map));
            Check(MapState()!.Error == null, "plano do mapa sem erro: " + (MapState()!.Error ?? "ok"));
            if (!MapState()!.Installed) Flow.Content.VehicleAction();
            Next();
        }

        void SelectSmallestVehicle()
        {
            Note("mapa depois: " + Flow.Content.RowSummary(Flow.Content.MapRow!));
            string root = Flow.Session!.ItemRoot(ContentKind.Map, Flow.Content.MapRow!.ItemName);
            Check(File.Exists(Path.Combine(root, Flow.Session.Catalog!.Map.MapFile)), "arquivo do mapa na pasta do multiplayer");
            Check(File.Exists(Path.Combine(Flow.ContentRoot, InstallLog.FileName)), "instalacoes.jsonl gravado");
            ContentRow? smallest = Flow.Content.VehicleRows().OrderBy(r => r.TotalBytes).FirstOrDefault();
            if (!Check(smallest != null, "o servidor tem ônibus")) { Finish(); return; }
            Flow.Content.SelectVehicle(smallest!);
            Next();
        }

        void OpenSkinsScreen()
        {
            ContentRow vehicle = Flow.Content.SelectedVehicle!;
            string root = Flow.Session!.ItemRoot(ContentKind.Bus, vehicle.ItemName);
            Check(File.Exists(Path.Combine(root, vehicle.Vehicle!.Id)), "ini do ônibus na pasta do multiplayer");
            Flow.Content.OpenSkins();
            Check(Flow.Content.Skins.Aberta, "tela de pintura aberta");
            IReadOnlyList<string> skins = Flow.Content.SkinRows();
            if (skins.Count > 1) Flow.Content.SelectSkin(skins[1]);
            Note($"pintura selecionada: {Flow.Content.SelectedSkin ?? "nenhuma"} (de {skins.Count})");
            Next();
        }

        ItemState VehicleState() => Flow.Session!.State(Flow.Content.SelectedVehicle!.ManifestSha256);

        void StartVehicleDownload()
        {
            ContentRow vehicle = Flow.Content.SelectedVehicle!;
            PreviewImage preview = Flow.Session!.Preview(vehicle.Vehicle!);
            Note($"ônibus: {vehicle.Name}: {Flow.Content.RowSummary(vehicle)}; prévia: {(preview.Texture != null ? $"{preview.Texture.width}x{preview.Texture.height}" : preview.Note)}");
            Check(vehicle.Vehicle!.Preview == null || preview.Texture != null, "prévia carregada como textura");
            Flow.Session.Download(ContentKind.Bus, vehicle.ManifestSha256, vehicle.ItemName);
            Check(VehicleState().Downloading, "download do ônibus iniciado");
            Next();
        }

        void CancelVehicle()
        {
            ItemState state = VehicleState();
            Note($"progresso ao cancelar: {state.Progress:P0}");
            if (state.Downloading) ContentSession.CancelDownload(state);
            else Note("info: o download terminou antes do cancelamento");
            Next();
        }

        void ResumeVehicle()
        {
            ItemState state = VehicleState();
            Note("depois de cancelar: " + Flow.Content.RowSummary(Flow.Content.SelectedVehicle!));
            ContentRow vehicle = Flow.Content.SelectedVehicle!;
            if (!state.Installed) Flow.Session!.Download(ContentKind.Bus, vehicle.ManifestSha256, vehicle.ItemName);
            Next();
        }

        void PickLargeVehicle()
        {
            Flow.Content.Vehicles.Abrir();
            ContentRow vehicle = Flow.Content.SelectedVehicle!;
            ContentRow? large = Flow.Content.VehicleRows().Where(r => r.TotalBytes > ContentScreens.ConfirmAboveBytes && r.ManifestSha256 != vehicle.ManifestSha256)
                .OrderBy(r => r.TotalBytes).FirstOrDefault();
            if (large == null)
            {
                Note($"info: nenhum outro ônibus acima de {ContentScreens.Bytes(ContentScreens.ConfirmAboveBytes)}; confirmação não testada");
                Finish();
                return;
            }
            Flow.Content.SelectVehicle(large);
            Next();
        }

        void AskLargeVehicle()
        {
            long download = VehicleState().Plan?.Fetch.BytesToDownload ?? 0;
            if (download <= ContentScreens.ConfirmAboveBytes)
            {
                Note($"info: falta baixar só {ContentScreens.Bytes(download)} (cópia dos mods locais); confirmação não testada");
                Finish();
                return;
            }
            Flow.Content.VehicleAction();
            Check(!VehicleState().Downloading, "download grande espera a confirmação");
            Next();
        }

        bool VehicleReady()
        {
            ContentRow? vehicle = Flow.Content.SelectedVehicle;
            if (vehicle?.Vehicle == null || Flow.Session == null) return false;
            ItemState state = Flow.Session.State(vehicle.ManifestSha256);
            PreviewImage preview = Flow.Session.Preview(vehicle.Vehicle);
            bool previewDone = preview.Texture != null || !preview.Note.StartsWith("Carregando", StringComparison.Ordinal);
            return (state.Plan != null || state.Error != null) && previewDone;
        }

    }
}
