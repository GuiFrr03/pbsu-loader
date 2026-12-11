using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MelonLoader;
using MelonLoader.Utils;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Autoteste das telas contra um servidor de verdade (<c>--pbsloadercommonmultiplayer-teste-telas=host:porta</c>):
    /// instala o mapa, baixa o menor ônibus com cancelamento e retomada e confere que um ônibus acima do limite pede confirmação.
    /// Grava <c>teste_telas.txt</c> e capturas <c>mp_*.png</c> e fecha o jogo.
    /// </summary>
    internal sealed class ScreenSelfTest
    {
        const double StartAfterSeconds = 12;

        readonly MultiplayerFlow _flow;
        readonly string _address;
        readonly string _folder;
        readonly List<string> _report = new();
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly Stopwatch _stepClock = new();
        int _step;
        int _failures;
        Action? _pending;
        int _pendingFrame;

        internal ScreenSelfTest(MultiplayerFlow flow, string address)
        {
            _flow = flow;
            _address = address;
            _folder = Path.Combine(MelonEnvironment.UserDataDirectory, PBSLoaderCommonMultiplayerMod.ModName);
            Directory.CreateDirectory(_folder);
            foreach (string old in Directory.GetFiles(_folder, "mp_*.png")) File.Delete(old);
        }

        internal void Tick()
        {
            if (_step == 0 && _clock.Elapsed.TotalSeconds < StartAfterSeconds) return;
            if (!_stepClock.IsRunning) _stepClock.Start();
            if (_pending != null)
            {
                if (Time.frameCount < _pendingFrame) return;
                Action then = _pending;
                _pending = null;
                then();
                return;
            }
            switch (_step)
            {
                case 0: AddServer(); break;
                case 1: WaitFor(() => _flow.Servers.Selected?.State == ServerState.Online && Settled(), 10, "servidor respondeu à consulta", OpenContent, "mp_servidores"); break;
                case 2: WaitFor(() => (MapState()?.Plan != null || MapState()?.Error != null) && Settled(), 60, "catálogo lido e mapa conferido", InstallMap, "mp_conteudo"); break;
                case 3: WaitFor(() => MapState()?.Installed == true, 180, "mapa instalado", OpenVehicles, null); break;
                case 4: WaitFor(() => VehicleReady() && Settled(), 60, "ônibus conferido e prévia carregada", StartVehicleDownload, "mp_veiculo"); break;
                case 5: WaitFor(() => VehicleState().Done > 0 || !VehicleState().Downloading, 60, "download do ônibus começou", CancelVehicle, "mp_baixando"); break;
                case 6: WaitFor(() => !VehicleState().Downloading && VehicleState().Plan != null, 60, "cancelamento devolveu o plano", ResumeVehicle, null); break;
                case 7: WaitFor(() => VehicleState().Installed, 300, "ônibus instalado depois de retomar", PickLargeVehicle, null); break;
                case 8: WaitFor(() => VehicleReady() && Settled(), 60, "segundo ônibus conferido", AskLargeVehicle, null); break;
                case 9: WaitFor(Settled, 5, "pedido de download grande", Finish, "mp_confirmar"); break;
            }
        }

        void AddServer()
        {
            _flow.Servers.Open();
            _flow.Servers.NewAddress = _address;
            string? error = _flow.Servers.AddTypedAddress();
            if (error != null && ServerAddress.TryParse(_address, out ServerAddress? typed, out _))
                _flow.Servers.Selected = _flow.Servers.Servers.Entries.FirstOrDefault(e => e.Address.Equals(typed));
            Check(_flow.Servers.Selected != null, "endereço adicionado ou já presente" + (error != null ? $" ({error})" : ""));
            Check(_flow.Servers.Screen.Aberta, "tela de servidores aberta");
            Next();
        }

        void OpenContent()
        {
            Check(_flow.Servers.Blocker() == null, "servidor pode avançar: " + (_flow.Servers.Blocker() ?? "ok"));
            ServerEntry server = _flow.Servers.Selected!;
            _report.Add($"info: {server.Info!.ServerName}, mapa {server.Info.MapName}, {server.PingMs} ms");
            _flow.Servers.Screen.Fechar();
            _flow.OpenContent(server);
            Check(_flow.Content.Content.Aberta, "tela de conteúdo aberta");
            Next();
        }

        void InstallMap()
        {
            Check(_flow.Session?.Catalog != null, "catálogo conferido pelo hash anunciado");
            ContentRow map = _flow.Content.MapRow!;
            _report.Add("mapa: " + _flow.Content.RowSummary(map));
            Check(MapState()!.Error == null, "plano do mapa sem erro: " + (MapState()!.Error ?? "ok"));
            _flow.Content.MapAction();
            Next();
        }

        void OpenVehicles()
        {
            _report.Add("mapa depois: " + _flow.Content.RowSummary(_flow.Content.MapRow!));
            string root = _flow.Session!.ItemRoot(ContentKind.Map, _flow.Content.MapRow!.ItemName);
            Check(File.Exists(Path.Combine(root, _flow.Session.Catalog!.Map.MapFile)), "arquivo do mapa na pasta do multiplayer");
            Check(File.Exists(Path.Combine(_flow.ContentRoot, InstallLog.FileName)), "instalacoes.jsonl gravado");
            _flow.Content.MapAction();
            Check(_flow.Content.Vehicles.Aberta, "tela de veículo aberta");
            ContentRow? smallest = _flow.Content.VehicleRows().OrderBy(r => r.TotalBytes).FirstOrDefault();
            if (!Check(smallest != null, "o servidor tem ônibus")) { Finish(); return; }
            _flow.Content.Select(smallest!, vehicle: true);
            Next();
        }

        bool Settled() => _stepClock.Elapsed.TotalSeconds > 1.5;

        ItemState VehicleState() => _flow.Session!.State(_flow.Content.SelectedVehicle!.ManifestSha256);

        void StartVehicleDownload()
        {
            ContentRow vehicle = _flow.Content.SelectedVehicle!;
            PreviewImage preview = _flow.Session!.Preview(vehicle.Vehicle!);
            _report.Add($"ônibus: {vehicle.Name}: {_flow.Content.RowSummary(vehicle)}; prévia: {(preview.Texture != null ? $"{preview.Texture.width}x{preview.Texture.height}" : preview.Note)}");
            Check(vehicle.Vehicle!.Preview == null || preview.Texture != null, "prévia carregada como textura");
            _flow.Session.Download(ContentKind.Bus, vehicle.ManifestSha256, vehicle.ItemName);
            Check(VehicleState().Downloading, "download do ônibus iniciado");
            Next();
        }

        void CancelVehicle()
        {
            ItemState state = VehicleState();
            _report.Add($"progresso ao cancelar: {state.Progress:P0}");
            if (state.Downloading) ContentSession.CancelDownload(state);
            else _report.Add("info: o download terminou antes do cancelamento");
            Next();
        }

        void ResumeVehicle()
        {
            ItemState state = VehicleState();
            _report.Add("depois de cancelar: " + (state.Error ?? _flow.Content.RowSummary(_flow.Content.SelectedVehicle!)));
            ContentRow vehicle = _flow.Content.SelectedVehicle!;
            if (!state.Installed) _flow.Session!.Download(ContentKind.Bus, vehicle.ManifestSha256, vehicle.ItemName);
            Next();
        }

        void PickLargeVehicle()
        {
            ContentRow vehicle = _flow.Content.SelectedVehicle!;
            string root = _flow.Session!.ItemRoot(ContentKind.Bus, vehicle.ItemName);
            Check(File.Exists(Path.Combine(root, vehicle.Vehicle!.Id)), "ini do ônibus na pasta do multiplayer");
            ContentRow? large = _flow.Content.VehicleRows().Where(r => r.TotalBytes > ContentScreens.ConfirmAboveBytes && r.ManifestSha256 != vehicle.ManifestSha256)
                .OrderBy(r => r.TotalBytes).FirstOrDefault();
            if (large == null)
            {
                _report.Add($"info: nenhum outro ônibus acima de {ContentScreens.Bytes(ContentScreens.ConfirmAboveBytes)}; confirmação não testada");
                Finish();
                return;
            }
            _flow.Content.Select(large, vehicle: true);
            Next();
        }

        void AskLargeVehicle()
        {
            long download = VehicleState().Plan?.Fetch.BytesToDownload ?? 0;
            if (download <= ContentScreens.ConfirmAboveBytes)
            {
                _report.Add($"info: falta baixar só {ContentScreens.Bytes(download)} (cópia dos mods locais); confirmação não testada");
                Finish();
                return;
            }
            _flow.Content.VehicleAction();
            Check(!VehicleState().Downloading, "download grande espera a confirmação");
            Next();
        }

        bool VehicleReady()
        {
            ContentRow? vehicle = _flow.Content.SelectedVehicle;
            if (vehicle?.Vehicle == null || _flow.Session == null) return false;
            ItemState state = _flow.Session.State(vehicle.ManifestSha256);
            PreviewImage preview = _flow.Session.Preview(vehicle.Vehicle);
            bool previewDone = preview.Texture != null || !preview.Note.StartsWith("Carregando", StringComparison.Ordinal);
            return (state.Plan != null || state.Error != null) && previewDone;
        }

        void Finish()
        {
            _report.Add(_failures == 0 ? "RESULTADO: tudo certo" : $"RESULTADO: {_failures} falha(s)");
            File.WriteAllLines(Path.Combine(_folder, "teste_telas.txt"), _report);
            MelonLogger.Msg("[Multiplayer] teste das telas: " + _report.Last());
            _step = 99;
            Application.Quit();
        }

        void WaitFor(Func<bool> done, double seconds, string what, Action then, string? capture)
        {
            if (done())
            {
                Check(true, what);
                if (capture == null)
                {
                    then();
                    return;
                }
                ScreenCapture.CaptureScreenshot(Path.Combine(_folder, capture + ".png"));
                _pending = then;
                _pendingFrame = Time.frameCount + 2;
                return;
            }
            if (_stepClock.Elapsed.TotalSeconds < seconds) return;
            Check(false, what + " (prazo esgotado)");
            Finish();
        }

        ItemState? MapState() =>
            _flow.Session?.Catalog == null ? null : _flow.Session.State(_flow.Session.Catalog.Map.ManifestSha256);

        bool Check(bool ok, string what)
        {
            if (!ok) _failures++;
            _report.Add((ok ? "ok     " : "FALHOU ") + what);
            return ok;
        }

        void Next()
        {
            _step++;
            _stepClock.Restart();
        }
    }
}
