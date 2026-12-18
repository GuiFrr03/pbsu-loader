using System;
using System.Linq;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Client;
using PBSLoaderCommonMultiplayer.Export;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonUtils;

[assembly: MelonInfo(typeof(PBSLoaderCommonMultiplayer.PBSLoaderCommonMultiplayerMod), "PBSLoaderCommonMultiplayer", "0.11.0", "nzrn")]
[assembly: MelonGame(null, "Proton Bus Simulator")]
[assembly: MelonAdditionalDependencies("PBSLoaderCommonUtils", "PBSLoaderCommonInterface")]

namespace PBSLoaderCommonMultiplayer
{
    public sealed class PBSLoaderCommonMultiplayerMod : MelonMod
    {
        internal const string ModName = "PBSLoaderCommonMultiplayer";
        const string ExportFlag = "--pbsloadercommonmultiplayer-exportar=";
        const string ScreenTestFlag = "--pbsloadercommonmultiplayer-teste-telas=";
        const string EntryTestFlag = "--pbsloadercommonmultiplayer-teste-entrada=";
        const string SyncTestFlag = "--pbsloadercommonmultiplayer-teste-sincronia=";
        const string ScreenTestNoCopyFlag = "--pbsloadercommonmultiplayer-teste-sem-copia";
        const string InterfaceName = "PBSLoaderCommonInterface";
        static readonly Version MinimumInterface = new(0, 12, 1);

        VisualExportRun? _export;
        MultiplayerFlow? _flow;
        SelfTestBase? _selfTest;

        public override void OnInitializeMelon()
        {
            if (!Sdk.Requer("2.4.0", ModName)) return;
            VerifyContentCodec();
            string? preparedFolder = ArgumentValue(ExportFlag);
            if (preparedFolder != null)
            {
                _export = new VisualExportRun(preparedFolder);
                Sdk.Quadro += _export.Tick;
                return;
            }
            if (!InterfaceIsRecentEnough()) return;
            _flow = new MultiplayerFlow();
            Sdk.Quadro += _flow.Tick;
            string? screenTest = ArgumentValue(ScreenTestFlag);
            string? entryTest = ArgumentValue(EntryTestFlag);
            string? syncTest = ArgumentValue(SyncTestFlag);
            if (screenTest != null) _selfTest = new ScreenSelfTest(_flow, screenTest);
            else if (entryTest != null) _selfTest = new EntrySelfTest(_flow, entryTest);
            else if (syncTest != null) _selfTest = new SyncSelfTest(_flow, syncTest);
            if (_selfTest == null) return;
            _flow.Community.SuppressAuto = true;
            _flow.CopyFromPlayerMods = !Environment.GetCommandLineArgs().Contains(ScreenTestNoCopyFlag, StringComparer.OrdinalIgnoreCase);
            Sdk.Quadro += _selfTest.Tick;
        }

        // Antes do OnDestroy do MepPrefs, que grava e fecha o INI do jogo: depois dele a restauração não teria onde gravar.
        public override void OnApplicationQuit() => Shutdown();

        public override void OnDeinitializeMelon() => Shutdown();

        void Shutdown()
        {
            if (_selfTest != null) Sdk.Quadro -= _selfTest.Tick;
            _selfTest = null;
            if (_flow == null) return;
            Sdk.Quadro -= _flow.Tick;
            _flow.Dispose();
            _flow = null;
        }

        bool InterfaceIsRecentEnough()
        {
            MelonBase? ui = MelonBase.RegisteredMelons.FirstOrDefault(m => m.Info.Name == InterfaceName);
            if (ui != null && Version.TryParse(ui.Info.Version, out Version? version) && version >= MinimumInterface) return true;
            LoggerInstance.Error($"O multiplayer precisa do {InterfaceName} {MinimumInterface} ou mais novo (encontrado: {ui?.Info.Version ?? "nenhum"}). Atualize o loader.");
            return false;
        }

        void VerifyContentCodec()
        {
            try
            {
                ChunkCodec.VerifyRuntime();
            }
            catch (Exception e)
            {
                LoggerInstance.Error($"Brotli indisponível neste runtime; o download de conteúdo não vai funcionar: {e.GetType().Name}: {e.Message}");
            }
        }

        static string? ArgumentValue(string prefix)
        {
            string? argument = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (argument == null) return null;
            string value = argument.Substring(prefix.Length).Trim().Trim('"');
            return value.Length > 0 ? value : null;
        }
    }
}
