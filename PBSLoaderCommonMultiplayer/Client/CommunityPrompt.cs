using System;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using PBSLoaderCommonInterface;
using PBSLoaderCommonUtils;
using UnityEngine;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Convite discreto e aleatório no menu principal para a comunidade de suporte, com opção persistida para não exibir novamente.
    /// </summary>
    internal sealed class CommunityPrompt
    {
        const string DismissedKey = "avisoSuporteOculto";
        const int ShowChancePercent = 35;
        const double MenuSettleSeconds = 2.5;

        // Endereço guardado com máscara XOR por índice para não expor convite em texto plano no código-fonte.
        static readonly byte[] EncodedTarget =
        {
            0x32, 0x19, 0xF4, 0xE3, 0xD5, 0x83, 0xE3, 0xF0, 0x96, 0x6C, 0x6B, 0x48, 0x51, 0x23,
            0x00, 0x59, 0xED, 0xFA, 0x9F, 0xAE, 0xBC, 0x88, 0x98, 0x4D, 0x6C, 0x56, 0x3B, 0x1F,
        };

        readonly Gaveta _saved;
        readonly Stopwatch _menuTimer = new();
        bool _evaluated;

        internal CommunityPrompt()
        {
            _saved = Salvos.Global(PBSLoaderCommonMultiplayerMod.ModName);
        }

        internal bool SuppressAuto { get; set; }

        internal void Tick()
        {
            if (_evaluated || SuppressAuto) return;
            if (Sdk.Fase != Fase.Menu)
            {
                _menuTimer.Reset();
                return;
            }
            if (Telas.AlgumaAberta)
            {
                _evaluated = true;
                return;
            }
            if (!_menuTimer.IsRunning)
            {
                _menuTimer.Start();
                return;
            }
            if (_menuTimer.Elapsed.TotalSeconds < MenuSettleSeconds) return;

            _evaluated = true;
            if (_saved.Ler(DismissedKey, false)) return;
            if (RandomNumberGenerator.GetInt32(100) >= ShowChancePercent) return;
            ShowNow();
        }

        internal void ShowNow()
        {
            Telas.Aviso(
                "Comunidade e suporte no Discord",
                "Precisa de ajuda com o PBSLoader ou o Multiplayer, quer reportar um problema ou encontrar servidores para jogar com a galera?\n\nEntre no nosso servidor oficial de suporte no Discord.",
                "Entrar no Discord",
                OpenTarget,
                "Agora não",
                "Não mostrar novamente",
                DismissForever);
        }

        void DismissForever()
        {
            _saved.Gravar(DismissedKey, true);
            Salvos.GravarAgora();
        }

        static void OpenTarget()
        {
            string url = DecodeTarget();
            if (!string.IsNullOrEmpty(url)) Application.OpenURL(url);
        }

        static string DecodeTarget()
        {
            var raw = new byte[EncodedTarget.Length];
            for (int i = 0; i < EncodedTarget.Length; i++)
                raw[i] = (byte)(EncodedTarget[i] ^ ((0x5A + i * 19) & 0xFF));
            return Encoding.UTF8.GetString(raw);
        }
    }
}
