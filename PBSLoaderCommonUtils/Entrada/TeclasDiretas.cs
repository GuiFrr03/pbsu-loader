using System;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime;
using MelonLoader;
using MelonLoader.NativeUtils;
using UnityEngine;

namespace PBSLoaderCommonUtils.Entrada
{
    /// <summary>
    /// Gancho nativo nas leituras de tecla que os scripts do jogo fazem direto do Input (GetKey/GetKeyDown/GetKeyUp com
    /// KeyCode), que passam por fora do Rewired: números trocam a câmera, S, espaço, F5..F8 e Shift/Ctrl acionam o ônibus,
    /// Esc fecha o jogo. Enquanto <see cref="Bloqueando"/>, todas devolvem "solta"; quem pediu o bloqueio lê as próprias
    /// teclas por <see cref="Desceu"/>, que chama a função original.
    /// </summary>
    internal static class TeclasDiretas
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate byte LerTecla(int tecla);

        // Os delegates de desvio precisam viver enquanto o gancho existir: o GC não pode recolhê-los.
        static readonly LerTecla DesvioSegurada = tecla => Bloquear(tecla) ? (byte)0 : _segurada!.Trampoline(tecla);
        static readonly LerTecla DesvioDesceu = tecla => Bloquear(tecla) ? (byte)0 : _desceu!.Trampoline(tecla);
        static readonly LerTecla DesvioSubiu = tecla => Bloquear(tecla) ? (byte)0 : _subiu!.Trampoline(tecla);

        static NativeHook<LerTecla>? _segurada, _desceu, _subiu;

        /// <summary>Lido a cada chamada do jogo; o <see cref="Teclado"/> atualiza uma vez por quadro.</summary>
        internal static volatile bool Bloqueando;

        /// <summary>Quando verdadeiro, oculta apenas LeftAlt/RightAlt das leituras diretas do jogo (sem duplicar NativeHook).</summary>
        internal static volatile bool OcultandoAlt;

        static bool Bloquear(int tecla) =>
            Bloqueando || (OcultandoAlt && (tecla == (int)KeyCode.LeftAlt || tecla == (int)KeyCode.RightAlt));

        static bool _tentou;

        internal static bool Instalado => _desceu != null;

        internal static void Instalar()
        {
            if (_tentou) return;
            _tentou = true;
            try
            {
                Ganchar("UnityEngine.Input::GetKeyInt(UnityEngine.KeyCode)", DesvioSegurada, out _segurada);
                Ganchar("UnityEngine.Input::GetKeyDownInt(UnityEngine.KeyCode)", DesvioDesceu, out _desceu);
                Ganchar("UnityEngine.Input::GetKeyUpInt(UnityEngine.KeyCode)", DesvioSubiu, out _subiu);
            }
            catch (Exception e)
            {
                // Sem o gancho, digitar no chat ainda suspende o Rewired; só as teclas diretas continuam valendo.
                MelonLogger.Warning("[Teclado] gancho das teclas diretas do jogo indisponível: " + e.Message);
                Bloqueando = false;
                OcultandoAlt = false;
            }
        }

        static void Ganchar(string icall, LerTecla desvio, out NativeHook<LerTecla> destino)
        {
            IntPtr alvo = IL2CPP.il2cpp_resolve_icall(icall);
            if (alvo == IntPtr.Zero) throw new InvalidOperationException("icall não encontrado: " + icall);
            destino = new NativeHook<LerTecla>(alvo, Marshal.GetFunctionPointerForDelegate(desvio));
            destino.Attach();
        }

        /// <summary>A tecla desceu neste quadro, mesmo com o bloqueio ligado.</summary>
        internal static bool Desceu(KeyCode tecla) =>
            _desceu != null ? _desceu.Trampoline((int)tecla) != 0 : Input.GetKeyDown(tecla);
    }
}
