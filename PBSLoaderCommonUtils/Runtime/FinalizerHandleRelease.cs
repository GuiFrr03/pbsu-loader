using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using MelonLoader;

namespace PBSLoaderCommonUtils.Runtime
{
    // Tira o il2cpp_gchandle_free de Il2CppObjectBase.Finalize (Il2CppInterop) e manda o handle para a fila que a
    // thread principal esvazia. O resto do finalizador, inclusive o Il2CppObjectPool.Remove, segue igual.
    internal static class FinalizerHandleRelease
    {
        const int MaxReleasesPerFrame = 8192;

        static readonly DeferredHandleRelease s_queue = new(IL2CPP.il2cpp_gchandle_free, MaxReleasesPerFrame);
        static MelonPreferences_Entry<bool> s_enabledPreference;
        static bool s_installed;
        static string s_status = "não instalado";

        internal static void Install(MelonPreferences_Category category, HarmonyLib.Harmony harmony)
        {
            s_enabledPreference = category.CreateEntry("LiberarHandlesNaThreadPrincipal", true,
                "Liberar handles do Il2Cpp na thread principal",
                "Evita a travada de 100 a 250 ms depois de cada coleta de lixo do .NET. Desligue se o jogo fechar sozinho; vale ao reabrir o jogo.");
            if (!s_enabledPreference.Value) { s_status = "desligado nas preferências"; return; }

            var finalizer = AccessTools.Method(typeof(Il2CppObjectBase), "Finalize");
            if (finalizer == null) { s_status = "Il2CppObjectBase.Finalize não encontrado"; MelonLogger.Warning("[Handles] " + s_status); return; }
            try
            {
                harmony.Patch(finalizer, transpiler: new HarmonyMethod(typeof(FinalizerHandleRelease), nameof(RetargetHandleFree)));
            }
            catch (Exception e)
            {
                s_installed = false;
                s_status = "patch falhou: " + e.Message;
                MelonLogger.Warning("[Handles] " + s_status);
                return;
            }
            if (s_installed) MelonLogger.Msg("[Handles] handles do Il2Cpp liberados na thread principal");
            else MelonLogger.Warning("[Handles] " + s_status);
        }

        internal static void ReleasePending()
        {
            if (s_installed) s_queue.ReleasePending();
        }

        internal static string Summary() => s_installed ? "ativo; " + s_queue.Summary() + "\n" : s_status + "\n";

        static void DeferHandle(IntPtr handle) => s_queue.Defer(handle);

        static IEnumerable<CodeInstruction> RetargetHandleFree(IEnumerable<CodeInstruction> original)
        {
            var handleFree = AccessTools.Method(typeof(IL2CPP), nameof(IL2CPP.il2cpp_gchandle_free));
            var deferHandle = AccessTools.Method(typeof(FinalizerHandleRelease), nameof(DeferHandle));
            var instructions = original.ToList();
            s_installed = DeferredHandleRelease.TryRetargetSingleCall(instructions,
                i => i.opcode == OpCodes.Call && Equals(i.operand, handleFree),
                i => { i.operand = deferHandle; return i; });
            s_status = s_installed ? "ativo" : "IL do Il2CppObjectBase.Finalize diferente do esperado; patch não aplicado";
            return instructions;
        }
    }
}
