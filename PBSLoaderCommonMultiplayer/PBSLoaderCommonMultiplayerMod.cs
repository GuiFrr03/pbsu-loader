using System;
using System.Linq;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Export;
using PBSLoaderCommonMultiplayer.Protocol.Content;
using PBSLoaderCommonUtils;

[assembly: MelonInfo(typeof(PBSLoaderCommonMultiplayer.PBSLoaderCommonMultiplayerMod), "PBSLoaderCommonMultiplayer", "0.1.0", "nzrn")]
[assembly: MelonGame(null, "Proton Bus Simulator")]
[assembly: MelonAdditionalDependencies("PBSLoaderCommonUtils")]

namespace PBSLoaderCommonMultiplayer
{
    public sealed class PBSLoaderCommonMultiplayerMod : MelonMod
    {
        internal const string ModName = "PBSLoaderCommonMultiplayer";
        const string ExportFlag = "--pbsloadercommonmultiplayer-exportar=";

        VisualExportRun? _export;

        public override void OnInitializeMelon()
        {
            if (!Sdk.Requer("2.2", ModName)) return;
            VerifyContentCodec();
            string? preparedFolder = ArgumentValue(ExportFlag);
            if (preparedFolder == null) return;
            _export = new VisualExportRun(preparedFolder);
            Sdk.Quadro += _export.Tick;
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
