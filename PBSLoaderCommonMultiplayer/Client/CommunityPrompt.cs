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
        const string LegacyDismissedKey = "avisoSuporteOculto";
        const string DismissedKey = "avisoGrupoFacebookOculto";
        const int ShowChancePercent = 35;
        const double MenuSettleSeconds = 2.5;

        // Endereço guardado com máscara XOR por índice para não expor o link em texto plano no código-fonte.
        static readonly byte[] EncodedTarget =
        {
            0x32, 0x19, 0xF4, 0xE3, 0xD5, 0x83, 0xE3, 0xF0, 0x85, 0x60, 0x7A, 0x05, 0x58, 0x30, 0x07, 0x12,
            0xE8, 0xF2, 0xDF, 0xA8, 0xF8, 0x8A, 0x93, 0x62, 0x0D, 0x52, 0x3A, 0x34, 0x1B, 0xF1, 0xE7, 0x88,
            0x8B, 0xF9, 0xD2, 0xC7, 0x36, 0x2A, 0x1A, 0x0E, 0x6B, 0x53, 0x4D, 0xBE, 0xA7, 0x82, 0xF5, 0xE3,
        };

        readonly Gaveta _saved;
        readonly Stopwatch _menuTimer = new();
        bool _evaluated;

        internal CommunityPrompt()
        {
            _saved = Salvos.Global(PBSLoaderCommonMultiplayerMod.ModName);
            if (_saved.Ler(LegacyDismissedKey, false))
            {
                _saved.Gravar(LegacyDismissedKey, false);
                Salvos.GravarAgora();
            }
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
                "Grupo oficial no Facebook",
                "Agora temos um grupo oficial no Facebook para tirar dúvidas sobre o PBSLoader e o Multiplayer, compartilhar mods, reportar problemas e encontrar a galera para jogar!\n\nParticipe do nosso grupo no Facebook.",
                "Abrir grupo no Facebook",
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
