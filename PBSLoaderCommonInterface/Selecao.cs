using System;

namespace PBSLoaderCommonInterface
{
    /// <summary>
    /// Ganchos nas telas de seleção do jogo para o fluxo de outro mod. Hoje só a tela de linha: com um fluxo ativo, o
    /// "Iniciar viagem" vira o rótulo do mod e passa por ele antes de o jogo seguir (por exemplo, conectar a um servidor).
    /// </summary>
    public static class Selecao
    {
        internal sealed class Fluxo
        {
            public string Mod, Rotulo;
            public Action<Action<bool>> AoAvancar;
            public Action AoVoltar;
            public string[] Etapas;
            public int Etapa;
        }

        internal static Fluxo Linha { get; private set; }

        /// <summary>
        /// Até <see cref="EncerrarFluxoDaLinha"/>, a tela de linha mostra <paramref name="rotuloAvancar"/> no lugar de
        /// "Iniciar viagem" e, no clique, chama <paramref name="aoAvancar"/> com a resposta: o mod a chama uma vez, de
        /// qualquer thread, com <c>true</c> para o jogo seguir ou <c>false</c> para ficar na tela. Até a resposta o botão
        /// fica desabilitado; chamadas depois da primeira são ignoradas. <paramref name="aoVoltar"/>, se houver,
        /// substitui o "Voltar" do jogo. <paramref name="etapas"/> e <paramref name="etapa"/> trocam o indicador do
        /// cabeçalho; valem na próxima vez que a tela for montada.
        /// </summary>
        public static void FluxoDaLinha(string mod, string rotuloAvancar, Action<Action<bool>> aoAvancar, Action aoVoltar = null,
            string[] etapas = null, int etapa = 0)
        {
            if (string.IsNullOrWhiteSpace(mod)) throw new ArgumentException("mod vazio", nameof(mod));
            if (aoAvancar == null) throw new ArgumentNullException(nameof(aoAvancar));
            Linha = new Fluxo
            {
                Mod = mod, Rotulo = string.IsNullOrWhiteSpace(rotuloAvancar) ? null : rotuloAvancar, AoAvancar = aoAvancar,
                AoVoltar = aoVoltar, Etapas = etapas is { Length: > 0 } ? (string[])etapas.Clone() : null, Etapa = etapa,
            };
        }

        /// <summary>Devolve a tela de linha ao normal, se o fluxo ativo for de <paramref name="mod"/>.</summary>
        public static void EncerrarFluxoDaLinha(string mod)
        {
            if (Linha != null && Linha.Mod == mod) Linha = null;
        }
    }
}
