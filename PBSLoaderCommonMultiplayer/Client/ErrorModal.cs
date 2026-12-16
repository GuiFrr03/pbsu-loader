using System.Diagnostics;
using MelonLoader;
using PBSLoaderCommonInterface;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Mostra em modal os erros do multiplayer que pedem atenção do jogador, além do texto que já fica na tela de origem.
    /// Chamar só na thread principal.
    /// </summary>
    internal static class ErrorModal
    {
        // Uma falha costuma chegar duas vezes seguidas (o download falha e o replanejamento repete o motivo).
        const long RepeatWindowMs = 10_000;

        static readonly Stopwatch Clock = Stopwatch.StartNew();
        static string? _lastShown;
        static long _lastShownMs = long.MinValue;

        internal static void Show(string title, string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            string key = title + "\n" + message;
            long nowMs = Clock.ElapsedMilliseconds;
            if (key == _lastShown && nowMs - _lastShownMs < RepeatWindowMs) return;
            _lastShown = key;
            _lastShownMs = nowMs;
            MelonLogger.Msg($"[Multiplayer] erro mostrado ao jogador: {title}: {message}");
            Telas.Aviso(title, message, "Copiar erro", () => GUIUtility.systemCopyBuffer = title + ": " + message, rotuloFechar: "Fechar");
        }
    }
}
