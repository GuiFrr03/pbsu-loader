using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using PBSLoaderCommonMultiplayer.Server.Config;

namespace PBSLoaderCommonMultiplayer.Server.Update
{
    /// <summary>Como o servidor volta depois de trocar os arquivos (ADR-MP9, decisão 7).</summary>
    internal static class ServerRestart
    {
        /// <summary>EX_TEMPFAIL: o systemd (com Restart=on-failure ou always) e o supervisor interno relançam.</summary>
        public const int ExitCode = 75;

        /// <summary>Marca o processo filho do supervisor: ele sai com <see cref="ExitCode"/> e o pai relança.</summary>
        public const string SupervisedVariable = "PBMP_SUPERVISIONADO";

        const int ChildShutdownGraceMs = 15_000;
        const int SigTerm = 15;

        /// <summary>Modo efetivo, ou null quando o atualizador fica desligado neste ambiente (Docker no automático).</summary>
        public static RestartMode? Effective(RestartMode configured, Func<string, string?> environment, Func<string, bool> fileExists,
            Func<string, string?> readFile)
        {
            if (!string.IsNullOrEmpty(environment(SupervisedVariable))) return RestartMode.Exit;
            if (configured != RestartMode.Automatic) return configured;
            if (StartedBySystemd(environment, readFile)) return RestartMode.Exit;
            if (fileExists("/.dockerenv")) return null;
            return RestartMode.Relaunch;
        }

        /// <summary>
        /// Só o INVOCATION_ID não basta: terminais de desktop rodam como serviço de usuário do systemd e passam a variável
        /// para o shell. Vale quando o pai direto do processo é o próprio systemd.
        /// </summary>
        static bool StartedBySystemd(Func<string, string?> environment, Func<string, string?> readFile)
        {
            if (string.IsNullOrEmpty(environment("INVOCATION_ID"))) return false;
            // /proc/self/stat: "pid (comando) estado ppid ..."; o comando pode ter espaço e parêntese, por isso o último ')'.
            string? stat = readFile("/proc/self/stat");
            int close = stat?.LastIndexOf(')') ?? -1;
            if (stat == null || close < 0 || close + 2 > stat.Length) return false;
            string[] fields = stat.Substring(close + 2).Split(' ');
            return fields.Length > 1 && readFile($"/proc/{fields[1]}/comm")?.Trim() == "systemd";
        }

        /// <summary>Mesmo executável e argumentos; com <c>dotnet mp-servidor.dll</c>, repete o caminho da DLL.</summary>
        public static ProcessStartInfo ChildStartInfo(string processPath, string entryAssembly, IReadOnlyList<string> args)
        {
            var info = new ProcessStartInfo(processPath) { UseShellExecute = false };
            if (Path.GetFileNameWithoutExtension(processPath).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                info.ArgumentList.Add(entryAssembly);
            foreach (string arg in args) info.ArgumentList.Add(arg);
            info.Environment[SupervisedVariable] = "1";
            return info;
        }

        /// <summary>
        /// O processo original vira supervisor: roda o servidor como filho, no mesmo console, e o relança enquanto ele sair
        /// para trocar de versão. Se o filho cai com uma troca ainda pendente, tenta de novo e, na segunda queda seguida,
        /// devolve os arquivos da versão anterior pelo <paramref name="rollBack"/> e relança.
        /// </summary>
        public static int Supervise(Func<ProcessStartInfo> startInfo, CancellationToken stop, Action<string> info,
            Func<bool> hasPendingSwap, Func<bool> rollBack, int childShutdownGraceMs = ChildShutdownGraceMs)
        {
            int failedStarts = 0;
            while (true)
            {
                info("[Atualização] reiniciando o servidor.");
                int code;
                using (Process child = Process.Start(startInfo()) ?? throw new InvalidOperationException("o processo do servidor não iniciou"))
                    code = WaitForChild(child, stop, childShutdownGraceMs);
                if (stop.IsCancellationRequested) return code;
                if (code == ExitCode)
                {
                    failedStarts = 0;
                    continue;
                }
                if (!hasPendingSwap()) return code;
                info($"[Atualização] o servidor saiu com o código {code} antes de confirmar a versão nova.");
                if (++failedStarts < UpdateInstaller.MaxUnconfirmedStarts) continue;
                info("[Atualização] voltando para a versão anterior.");
                if (!rollBack()) return code;
                failedStarts = 0;
            }
        }

        static int WaitForChild(Process child, CancellationToken stop, int graceMs)
        {
            try
            {
                child.WaitForExitAsync(stop).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                AskToStop(child);
                if (!child.WaitForExit(graceMs)) child.Kill(entireProcessTree: true);
                child.WaitForExit();
            }
            return child.ExitCode;
        }

        /// <summary>
        /// O Ctrl+C do console chega ao filho sozinho; o SIGTERM do systemctl, do painel ou do <c>kill</c> só chega ao pai,
        /// que repassa. No Windows o fechamento do console já vai para os dois.
        /// </summary>
        static void AskToStop(Process child)
        {
            if (OperatingSystem.IsWindows() || child.HasExited) return;
            _ = SendSignal(child.Id, SigTerm);
        }

        [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        static extern int SendSignal(int pid, int signal);
    }
}
