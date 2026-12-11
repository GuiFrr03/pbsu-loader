using System;
using System.Linq;
using MelonLoader;
using PBSLoaderCommonMultiplayer.Export;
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
            string? preparedFolder = ArgumentValue(ExportFlag);
            if (preparedFolder == null) return;
            _export = new VisualExportRun(preparedFolder);
            Sdk.Quadro += _export.Tick;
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
