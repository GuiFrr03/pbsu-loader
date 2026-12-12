using System;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using PBSLoaderCommonUtils.Partida;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>Lê o itinerário/letreiro ativo do jogador local (linha escolhida na entrada ou trocada durante a viagem).</summary>
    internal static class LocalSignReader
    {
        internal static string Read()
        {
            string? candidate = FirstValid(
                () => Il2Cpp.MepMobileControls.instance?.textPastaModLetreiro?.text,
                () => Il2Cpp.MepMobileControls.entryPointEscolhido,
                () => Il2Cpp.GerenciaModMapa1.entrypoint,
                () => Sessao.PontoDePartida);
            return candidate ?? "";
        }

        static string? FirstValid(params Func<string?>[] readers)
        {
            foreach (Func<string?> read in readers)
            {
                try
                {
                    string? value = read();
                    if (string.IsNullOrWhiteSpace(value)) continue;
                    string trimmed = value.Trim();
                    if (TextRules.IsSafeFileName(trimmed) && TextRules.IsValidSign(trimmed)) return trimmed;
                }
                catch
                {
                }
            }
            return null;
        }
    }
}
