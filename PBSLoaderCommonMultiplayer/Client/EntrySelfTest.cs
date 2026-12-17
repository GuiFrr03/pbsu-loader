using System;
using System.IO;
using System.Linq;
using PBSLoaderCommonMultiplayer.Protocol.Joining;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Servers;
using PBSLoaderCommonUtils;
using PBSLoaderCommonUtils.Veiculos;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Autoteste da entrada (<c>--pbsloadercommonmultiplayer-teste-entrada=host:porta</c>), com o mapa e o menor ônibus já
    /// instalados: abre a tela de linha pelo ônibus, entra no servidor, confere que o jogo carregou o conteúdo da pasta do
    /// multiplayer com a conexão viva e que, de volta ao menu, as escolhas e as pastas do jogador voltaram.
    /// Grava <c>teste_entrada.txt</c> e capturas <c>mp_entrada_*.png</c> e fecha o jogo.
    /// </summary>
    internal class EntrySelfTest : SelfTestBase
    {
        const double DrivingDeadlineSeconds = 400;

        string _busesBefore = "";
        string _mapsBefore = "";
        string _mapBefore = "";
        string _busBefore = "";
        string _entryPointOriginal = "";
        const string EntryPointKey = "entrypoint";
        const string EntryPointMark = "teste-entrada-mp";

        /// <summary>Primeiro passo depois das checagens com o ônibus na pista.</summary>
        protected const int DrivingDoneStep = 8;

        internal EntrySelfTest(MultiplayerFlow flow, string address) : this(flow, address, "teste_entrada.txt", "mp_entrada_")
        {
        }

        protected EntrySelfTest(MultiplayerFlow flow, string address, string reportFile, string capturePrefix)
            : base(flow, address, reportFile, capturePrefix)
        {
        }

        protected override void RunStep(int step)
        {
            switch (step)
            {
                case 0: RememberPlayerChoices(); break;
                case 1: AddServer(); break;
                case 2: WaitFor(() => Flow.Servers.Selected?.State == ServerState.Online, 10, "servidor respondeu à consulta", OpenContent, null); break;
                case 3: WaitFor(() => MapState()?.Installed == true, 60, "mapa já instalado", OpenVehicles, null); break;
                case 4: WaitFor(() => PreferInstalledVehicle() && Settled(), 60, "ônibus já instalado", OpenLine, "mp_entrada_veiculo"); break;
                case 5: WaitFor(LineScreenReady, 60, "tela de linha do jogo aberta", Enter, "mp_entrada_linha"); break;
                case 6: WaitFor(() => Flow.Join.Joined, 15, "entrou no servidor", StartTrip, null); break;
                case 7: WaitFor(() => Sdk.Fase == Fase.Dirigindo && StepSeconds > 5, DrivingDeadlineSeconds, "mapa e ônibus carregados", CheckLoadedContent, "mp_entrada_dirigindo"); break;
                case DrivingDoneStep: WaitForMenu(); break;
            }
        }

        void RememberPlayerChoices()
        {
            _busesBefore = Il2Cpp.ProtonPaths.pastaModsBuses ?? "";
            _mapsBefore = Il2Cpp.ProtonPaths.pastaModsMapas ?? "";
            _mapBefore = Il2Cpp.MepPrefs.GetString("mapamod", "");
            _busBefore = Il2Cpp.MepPrefs.GetString("onibusDaPasta", "");
            Note($"antes: mapa '{_mapBefore}', ônibus '{_busBefore}', pastas '{_busesBefore}' e '{_mapsBefore}'");
            _entryPointOriginal = Il2Cpp.MepPrefs.GetString(EntryPointKey, "");
            Il2Cpp.MepPrefs.SetString(EntryPointKey, EntryPointMark);
            Check(!GameRedirect.Active, "nenhuma sessão ativa ao iniciar");
            Next();
        }

        ItemState? VehicleState() =>
            Flow.Content.SelectedVehicle is { } row && Flow.Session != null ? Flow.Session.State(row.ManifestSha256) : null;

        void OpenVehicles()
        {
            Check(Flow.Content.Vehicles.Aberta, "tela de veículo aberta");
            ContentRow? smallest = Flow.Content.VehicleRows().OrderBy(r => r.TotalBytes).FirstOrDefault();
            if (!Check(smallest != null, "o servidor tem ônibus")) { Finish(); return; }
            foreach (ContentRow row in Flow.Content.VehicleRows())
                Flow.Session?.Plan(row.Kind, row.ManifestSha256, row.ItemName);
            Flow.Content.SelectVehicle(smallest!);
            Next();
        }

        const string VehicleFlag = "--pbsloadercommonmultiplayer-teste-onibus=";

        /// <summary>Parte do nome do ônibus a usar no teste; sem a opção, o menor já instalado.</summary>
        static string? WantedVehicle =>
            Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith(VehicleFlag, StringComparison.OrdinalIgnoreCase))?.Substring(VehicleFlag.Length);

        static bool IsWanted(ContentRow row) =>
            WantedVehicle is not { Length: > 0 } wanted
            || row.Name.Contains(wanted, StringComparison.OrdinalIgnoreCase)
            || row.ItemName.Contains(wanted, StringComparison.OrdinalIgnoreCase);

        // O plano de cada ônibus chega em segundo plano; assim que um já instalado aparece, ele passa a ser o escolhido.
        bool PreferInstalledVehicle()
        {
            if (VehicleState()?.Installed == true && Flow.Content.SelectedVehicle is { } selected && IsWanted(selected)) return true;
            ContentRow? installed = Flow.Content.VehicleRows()
                .Where(r => Flow.Session?.State(r.ManifestSha256)?.Installed == true && IsWanted(r))
                .OrderBy(r => r.TotalBytes)
                .FirstOrDefault();
            if (installed != null) Flow.Content.SelectVehicle(installed);
            return false;
        }

        void OpenLine()
        {
            Flow.Content.OpenSkins();
            Check(Flow.Content.Skins.Aberta, "tela de pintura aberta");
            Flow.Content.SkinAction();
            string? error = Flow.Content.EnterError;
            if (!Check(error == null && GameRedirect.Active, "ônibus leva à tela de linha: " + (error ?? "ok"))) { Finish(); return; }
            GameSelection selection = GameRedirect.Selection!;
            Note($"escolha: {selection.Prefs.Count} chaves, ônibus {selection.Vehicle.VehicleId}, pintura {selection.Vehicle.Skin}, pastas '{selection.BusesFolder}' e '{selection.MapsFolder}'");
            Next();
        }

        static Il2Cpp.cenaEscolhaLinha? LineScreen() => UnityEngine.Object.FindObjectOfType<Il2Cpp.cenaEscolhaLinha>();

        bool LineScreenReady() => LineScreen() != null && Settled();

        void Enter()
        {
            GameSelection selection = GameRedirect.Selection!;
            Check(Il2Cpp.ProtonPaths.pastaModsBuses == selection.BusesFolder && Il2Cpp.ProtonPaths.pastaModsMapas == selection.MapsFolder,
                "pastas do jogo apontam para o multiplayer na tela de linha");
            int lines = LineScreen()!.listaEscolhaLinha?.options?.Count ?? 0;
            Check(lines > 0, $"o jogo leu as linhas do mapa baixado ({lines})");
            Flow.Join.Enter(go =>
            {
                if (go) LineScreen()?.SalvaLinhaEVaiproMapa();
                else Note("entrada recusada: " + Flow.Join.LastMessage);
            });
            Next();
        }

        void StartTrip()
        {
            Welcome welcome = Flow.Join.Connection!.Handshake.Welcome!;
            Note($"jogador {welcome.PlayerId}, outros {welcome.Players.Count}");
            Next();
        }

        void CheckLoadedContent()
        {
            string contentRoot = Path.GetFullPath(Flow.ContentRoot);
            Note($"ônibus da partida: {PBSLoaderCommonUtils.Partida.Sessao.Onibus} em {Veiculo.Pasta}");
            Check(string.Equals(Path.GetFileName(PBSLoaderCommonUtils.Partida.Sessao.Onibus), GameRedirect.Selection?.Vehicle.VehicleId, StringComparison.OrdinalIgnoreCase)
                && IsUnder(Veiculo.Pasta, contentRoot),
                "ônibus da partida é o do servidor, na pasta do multiplayer");
            string textures = Il2Cpp.GerenciaModMapa1.pastaBaseDasTexturas ?? "";
            Note("pastaBaseDasTexturas: " + textures);
            Check(IsUnder(textures, contentRoot), "mapa carregado da pasta do multiplayer");
            Check(Flow.Join.Joined, "conexão viva depois da carga");
            LeaveDriving();
        }

        protected virtual void LeaveDriving()
        {
            SceneManager.LoadScene(0);
            Next();
        }

        protected void WaitForMenu() => WaitFor(() => Sdk.Fase == Fase.Menu && Settled(), 120, "de volta ao menu", CheckRestored, null);

        static bool IsUnder(string path, string root)
        {
            try
            {
                string full = Path.GetFullPath(path);
                return full.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }

        void CheckRestored()
        {
            Check(!GameRedirect.Active && Flow.Join.Connection == null, "sessão encerrada ao voltar ao menu");
            Check(Il2Cpp.ProtonPaths.pastaModsBuses == _busesBefore && Il2Cpp.ProtonPaths.pastaModsMapas == _mapsBefore, "pastas do jogador de volta");
            Check(Il2Cpp.MepPrefs.GetString("mapamod", "") == _mapBefore && Il2Cpp.MepPrefs.GetString("onibusDaPasta", "") == _busBefore,
                "escolhas de mapa e ônibus do jogador de volta");
            Check(Il2Cpp.MepPrefs.GetString(EntryPointKey, "") == EntryPointMark, "ponto de partida da linha do jogador de volta");
            Finish();
        }

        protected override void BeforeQuit()
        {
            Flow.Join.Leave(null);
            if (Il2Cpp.MepPrefs.GetString(EntryPointKey, "") != EntryPointMark) return;
            Il2Cpp.MepPrefs.SetString(EntryPointKey, _entryPointOriginal);
            Il2Cpp.MepPrefs.SaveNow();
        }
    }
}
