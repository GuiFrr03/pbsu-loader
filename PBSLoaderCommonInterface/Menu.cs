using System;
using System.Collections.Generic;
using MelonLoader;

namespace PBSLoaderCommonInterface
{
    /// <summary>
    /// Ações de outros mods no menu principal: entram na coluna "Jogar", numeradas depois das três do jogo e no mesmo
    /// estilo. Registre no <c>OnInitializeMelon</c>; uma ação registrada com o menu já aberto aparece na hora.
    /// </summary>
    public static class Menu
    {
        internal sealed class Acao
        {
            public string Mod, Rotulo, Descricao;
            public Action Executar;
            public int Ordem;
        }

        static readonly List<Acao> _acoes = new();

        /// <summary>Muda a cada registro; o menu aberto compara para saber quando remontar a lista.</summary>
        internal static int Versao { get; private set; }

        /// <summary>As ações em ordem crescente de <c>ordem</c> e, no empate, de registro.</summary>
        internal static IReadOnlyList<Acao> Acoes => _acoes;

        /// <summary>
        /// Adiciona (ou troca, pelo mesmo <paramref name="mod"/> e <paramref name="rotulo"/>) uma ação no menu principal.
        /// <paramref name="acao"/> roda na thread principal; uma exceção nela vira aviso no log.
        /// </summary>
        public static void AcaoPrincipal(string mod, string rotulo, string descricao, Action acao, int ordem = 100)
        {
            if (string.IsNullOrWhiteSpace(mod)) throw new ArgumentException("mod vazio", nameof(mod));
            if (string.IsNullOrWhiteSpace(rotulo)) throw new ArgumentException("rótulo vazio", nameof(rotulo));
            if (acao == null) throw new ArgumentNullException(nameof(acao));
            _acoes.RemoveAll(a => a.Mod == mod && a.Rotulo == rotulo);
            var nova = new Acao { Mod = mod, Rotulo = rotulo, Descricao = descricao, Executar = acao, Ordem = ordem };
            int i = _acoes.FindIndex(a => a.Ordem > ordem);
            _acoes.Insert(i < 0 ? _acoes.Count : i, nova);
            Versao++;
        }

        /// <summary>Tira do menu principal a ação <paramref name="rotulo"/> de <paramref name="mod"/>, se houver.</summary>
        public static void Remover(string mod, string rotulo)
        {
            if (_acoes.RemoveAll(a => a.Mod == mod && a.Rotulo == rotulo) > 0) Versao++;
        }

        internal static void Rodar(Acao a)
        {
            try { a.Executar(); }
            catch (Exception e) { MelonLogger.Warning($"[Menu] {a.Mod} / {a.Rotulo}: {e.Message}"); }
        }
    }
}
