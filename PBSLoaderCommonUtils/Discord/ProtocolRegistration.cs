using System;
using Microsoft.Win32;

namespace PBSLoaderCommonUtils.Discord
{
    /// <summary>
    /// Registra o protocolo <c>discord-&lt;id&gt;://</c> do usuário atual no Windows. É o que o Discord usa para abrir o jogo
    /// quando alguém clica em "Participar" e o jogo está fechado. Só escreve em HKCU, sem precisar de administrador.
    /// </summary>
    internal static class ProtocolRegistration
    {
        internal const string DefaultRoot = @"Software\Classes";

        /// <summary>Devolve true se gravou algo; false quando o registro já estava certo.</summary>
        internal static bool Register(string clientId, string exePath, string root = DefaultRoot)
        {
            if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(exePath)) return false;
            string command = "\"" + exePath + "\"";
            string key = root + @"\discord-" + clientId;
            using RegistryKey commandKey = Registry.CurrentUser.CreateSubKey(key + @"\shell\open\command");
            if (commandKey == null) return false;
            if ((commandKey.GetValue("") as string) == command) return false;

            using (RegistryKey protocol = Registry.CurrentUser.CreateSubKey(key))
            {
                protocol.SetValue("", "URL:Run game " + clientId);
                protocol.SetValue("URL Protocol", "");
            }
            using (RegistryKey icon = Registry.CurrentUser.CreateSubKey(key + @"\DefaultIcon")) icon.SetValue("", "\"" + exePath + "\",0");
            commandKey.SetValue("", command);
            return true;
        }

        /// <summary>Remove o que <see cref="Register"/> gravou (usado pelos testes e ao desligar o botão de participar).</summary>
        internal static void Unregister(string clientId, string root = DefaultRoot)
        {
            if (!OperatingSystem.IsWindows()) return;
            Registry.CurrentUser.DeleteSubKeyTree(root + @"\discord-" + clientId, throwOnMissingSubKey: false);
        }
    }
}
