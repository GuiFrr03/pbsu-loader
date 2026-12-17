using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace PBSLoaderCommonInterface
{
    /// <summary>Glifos da fonte de ícones expostos para ações de tela cheia e modais.</summary>
    public static class Icones
    {
        /// <summary>Sinal de mais (adicionar).</summary>
        public const string Adicionar = Ico.Adicionar;
        /// <summary>Setas circulares (atualizar).</summary>
        public const string Atualizar = Ico.Atualizar;
        /// <summary>Lixeira (excluir).</summary>
        public const string Excluir = Ico.Excluir;
        /// <summary>Estrela (favorito).</summary>
        public const string Estrela = Ico.Estrela;
        /// <summary>Triângulo de aviso.</summary>
        public const string Alerta = Ico.Alerta;
        /// <summary>Cadeado (acesso protegido).</summary>
        public const string Cadeado = Ico.Cadeado;
        /// <summary>Globo (rede / servidor).</summary>
        public const string Globo = Ico.Globo;
        /// <summary>Ônibus.</summary>
        public const string Onibus = Ico.Onibus;
        /// <summary>Marca de visto (confirmar).</summary>
        public const string Marca = Ico.Marca;
        /// <summary>X (fechar / cancelar).</summary>
        public const string Fechar = Ico.Fechar;
        /// <summary>Pessoas (jogadores / sala privada).</summary>
        public const string Pessoas = Ico.Pessoas;
        /// <summary>Perfil / motorista.</summary>
        public const string Contato = Ico.Contato;
        /// <summary>Informação.</summary>
        public const string Info = Ico.Info;
        /// <summary>Sair / encerrar.</summary>
        public const string Desligar = Ico.Desligar;
        /// <summary>Configurações.</summary>
        public const string Config = Ico.Config;
        /// <summary>Pintura / pincel.</summary>
        public const string Pintura = Ico.Pintura;
        /// <summary>Casa / início.</summary>
        public const string Casa = Ico.Casa;
        /// <summary>Link / copiar endereço.</summary>
        public const string Link = Ico.Link;
        /// <summary>Áudio / volume.</summary>
        public const string Som = Ico.Som;
    }

    /// <summary>Cartão estruturado mostrado no centro da <see cref="TelaCheia"/> quando não há imagem de prévia.</summary>
    /// <param name="Trilha">Etiqueta curta no topo do cartão (ex.: "Favorito", "Mapa obrigatório").</param>
    /// <param name="Titulo">Título principal em destaque.</param>
    /// <param name="Subtitulo">Linha secundária logo abaixo do título.</param>
    /// <param name="Indicadores">Pares de rótulo e valor mostrados em cartões lado a lado.</param>
    /// <param name="Destaque">Faixa opcional no rodapé do cartão com observação ou alerta.</param>
    /// <param name="Alerta">Quando verdadeiro, destaca a faixa de rodapé com a cor de alerta.</param>
    public sealed record ResumoCentral(
        string Trilha,
        string Titulo,
        string Subtitulo,
        IReadOnlyList<(string Rotulo, string Valor)> Indicadores,
        string Destaque = null,
        bool Alerta = false);

    /// <summary>
    /// Tela cheia de um mod, no visual das telas de seleção do "Iniciar jogo": cabeçalho com migalha e etapas, lista à
    /// esquerda (busca, setas do teclado e estados de carregando, erro e vazio), prévia ao centro, detalhes e ação
    /// principal à direita, status no rodapé. Não depende de cena do jogo, então abre no menu principal e na partida.
    /// Uma tela cheia por vez: abrir outra fecha a atual. Crie com <see cref="Telas.Criar"/>. As funções passadas são
    /// lidas na thread principal, a cada quadro; uma exceção nelas vira "—" e uma linha no log.
    /// </summary>
    public sealed class TelaCheia
    {
        public string Mod { get; }
        public string Id { get; }
        public string Titulo { get; set; }
        /// <summary>Migalha do cabeçalho e da lista (ex.: "Multiplayer").</summary>
        public string Trilha { get; set; }
        /// <summary>Nomes das etapas mostradas no cabeçalho; null esconde o indicador. Vale na próxima abertura.</summary>
        public string[] Etapas { get; set; }
        /// <summary>Índice da etapa atual em <see cref="Etapas"/>.</summary>
        public int Etapa { get; set; }
        /// <summary>Coluna direita, montada com os mesmos itens de um <see cref="Painel"/>.</summary>
        public Painel Detalhes { get; }
        public bool Aberta => Telas.Atual == this;

        internal Func<IReadOnlyList<Painel.LinhaDaLista>> Linhas;
        internal Action<int> Escolher;
        internal string Vazio;
        internal Func<string> VazioDinamico;
        internal bool ComBusca;
        internal Func<int> FiltroAtivo;
        internal Action<int> EscolherFiltro;
        internal Func<string>[] RotulosFiltro;
        internal Func<string> Carregando, Erro;
        internal Action TentarDeNovo;
        internal readonly List<(string rotulo, string icone, Action acao, bool destaque)> AcoesDaLista = new();
        internal Func<Texture> Imagem;
        internal Func<string> NotaDaPrevia;
        internal Func<ResumoCentral> ResumoCentro;
        internal string TituloVisor = "Prévia";
        internal Action AoVoltar;
        internal string RotuloVoltar = "Voltar";
        internal Func<string> RotuloAvancar;
        internal Func<bool> PodeAvancar;
        internal Action AoAvancar;
        internal Func<string> TextoStatus;
        internal string Busca = "";
        internal TelaCheiaVista Vista;

        internal TelaCheia(string mod, string id, string titulo)
        {
            Mod = mod;
            Id = id;
            Titulo = titulo;
            Detalhes = new Painel(mod, id + ".detalhes", titulo) { AoMudar = () => Vista?.MontarDetalhes() };
        }

        /// <summary>
        /// Lista da coluna esquerda, relida a cada 0,1 s. Um clique (ou as setas) chama <paramref name="escolher"/>;
        /// <paramref name="selecionado"/> marca a linha atual, que as setas usam como ponto de partida. Com
        /// <paramref name="busca"/>, um campo filtra pelo nome. Sem itens, mostra <paramref name="vazio"/>.
        /// </summary>
        public TelaCheia Lista<T>(Func<IReadOnlyList<T>> itens, Func<T, string> nome, Action<T> escolher, Func<T, bool> selecionado = null,
            Func<T, string> detalhe = null, string vazio = "Nada para mostrar.", bool busca = false)
        {
            if (itens == null) throw new ArgumentNullException(nameof(itens));
            if (nome == null) throw new ArgumentNullException(nameof(nome));
            if (escolher == null) throw new ArgumentNullException(nameof(escolher));
            IReadOnlyList<T> ultimo = Array.Empty<T>();
            Linhas = () =>
            {
                ultimo = itens()?.ToArray() ?? Array.Empty<T>();
                var r = new Painel.LinhaDaLista[ultimo.Count];
                for (int i = 0; i < r.Length; i++)
                {
                    var x = ultimo[i];
                    r[i] = new Painel.LinhaDaLista(nome(x) ?? "", detalhe?.Invoke(x) ?? "", selecionado != null && selecionado(x));
                }
                return r;
            };
            Escolher = i => { if (i >= 0 && i < ultimo.Count) escolher(ultimo[i]); };
            Vazio = vazio;
            ComBusca = busca;
            return this;
        }

        /// <summary>
        /// Estados da lista: enquanto <paramref name="carregando"/> devolver texto, ele aparece no lugar da lista; depois,
        /// enquanto <paramref name="erro"/> devolver texto, aparece o erro com "Tentar de novo" (se houver
        /// <paramref name="tentarDeNovo"/>). null nos dois mostra a lista.
        /// </summary>
        public TelaCheia Situacao(Func<string> carregando, Func<string> erro = null, Action tentarDeNovo = null)
        {
            Carregando = carregando;
            Erro = erro;
            TentarDeNovo = tentarDeNovo;
            return this;
        }

        /// <summary>Barra de chips de filtro dentro da coluna da lista, logo abaixo da busca.</summary>
        public TelaCheia Filtros(Func<int> ativa, Action<int> escolher, params Func<string>[] rotulos)
        {
            FiltroAtivo = ativa;
            EscolherFiltro = escolher;
            RotulosFiltro = rotulos;
            return this;
        }

        /// <summary>Texto dinâmico exibido quando a lista está vazia (ex.: específico para o filtro ativo).</summary>
        public TelaCheia TextoVazio(Func<string> vazio)
        {
            VazioDinamico = vazio;
            return this;
        }

        /// <summary>Botão na barra de ações abaixo da lista (ex.: "Adicionar", "Atualizar").</summary>
        public TelaCheia AcaoDaLista(string rotulo, Action acao, string icone = null, bool destaque = false)
        {
            if (acao == null) throw new ArgumentNullException(nameof(acao));
            AcoesDaLista.Add((rotulo, icone, acao, destaque));
            return this;
        }

        /// <summary>Imagem do centro, ajustada ao espaço sem distorcer; sem imagem, mostra <see cref="Resumo"/> ou <paramref name="nota"/>.</summary>
        public TelaCheia Previa(Func<Texture> imagem, Func<string> nota = null)
        {
            Imagem = imagem;
            NotaDaPrevia = nota;
            return this;
        }

        /// <summary>Cartão estruturado no centro quando não há imagem de prévia, com título, indicadores e destaque.</summary>
        public TelaCheia Resumo(Func<ResumoCentral> resumo, string tituloVisor = null)
        {
            ResumoCentro = resumo;
            if (!string.IsNullOrEmpty(tituloVisor)) TituloVisor = tituloVisor;
            return this;
        }

        /// <summary>Botão do cabeçalho e tecla Esc.</summary>
        public TelaCheia Voltar(Action acao, string rotulo = "Voltar")
        {
            AoVoltar = acao;
            RotuloVoltar = rotulo ?? "Voltar";
            return this;
        }

        /// <summary>
        /// Ação principal, no pé da coluna direita, e tecla Enter. O rótulo deve dizer o que acontece ("Baixar 2,7 GB",
        /// "Entrar"); quando <paramref name="habilitado"/> for falso, diga o motivo em <see cref="Status"/>.
        /// </summary>
        public TelaCheia Avancar(Func<string> rotulo, Func<bool> habilitado, Action acao)
        {
            RotuloAvancar = rotulo;
            PodeAvancar = habilitado;
            AoAvancar = acao ?? throw new ArgumentNullException(nameof(acao));
            return this;
        }

        /// <summary>Texto da faixa de status no rodapé.</summary>
        public TelaCheia Status(Func<string> texto)
        {
            TextoStatus = texto;
            return this;
        }

        public void Abrir() => Telas.Abrir(this);

        public void Fechar() => Telas.Fechar(this);

        internal void ApertarVoltar()
        {
            if (AoVoltar != null) Rodar(AoVoltar);
        }

        internal void ApertarAvancar()
        {
            if (AoAvancar != null && LerBool(PodeAvancar, true)) Rodar(AoAvancar);
        }

        internal string Ler(Func<string> f)
        {
            if (f == null) return null;
            try { return f(); }
            catch (Exception e) { PBSLoaderCommonUtils.Sdk.Registrar(e, $"Tela {Mod}.{Id}"); return "—"; }
        }

        internal bool LerBool(Func<bool> f, bool padrao)
        {
            if (f == null) return padrao;
            try { return f(); }
            catch (Exception e) { PBSLoaderCommonUtils.Sdk.Registrar(e, $"Tela {Mod}.{Id}"); return false; }
        }

        internal void Rodar(Action a) => Paineis.Rodar(Detalhes, a);
    }

    /// <summary>
    /// Telas cheias dos mods (<see cref="TelaCheia"/>), a janela de confirmação e a fila para a thread principal.
    /// </summary>
    public static class Telas
    {
        static readonly List<TelaCheia> _todas = new();
        static readonly System.Collections.Concurrent.ConcurrentQueue<Action> _fila = new();
        static GameObject _canvas, _modal;
        static Action _confirmar, _cancelar;
        static Func<bool> _podeConfirmar;
        static int _quadroDaUltimaTroca = -1;

        internal static TelaCheia Atual { get; private set; }

        /// <summary>Cria (ou devolve a já criada) a tela <paramref name="id"/> do mod <paramref name="mod"/>.</summary>
        public static TelaCheia Criar(string mod, string id, string titulo)
        {
            if (string.IsNullOrWhiteSpace(mod)) throw new ArgumentException("mod vazio", nameof(mod));
            if (string.IsNullOrWhiteSpace(id)) throw new ArgumentException("id vazio", nameof(id));
            foreach (var t in _todas) if (t.Mod == mod && t.Id == id) return t;
            var nova = new TelaCheia(mod, id, titulo);
            _todas.Add(nova);
            return nova;
        }

        /// <summary>
        /// Janela de confirmação por cima de tudo. Enter confirma e Esc cancela. Use antes de um download grande, dizendo
        /// o tamanho e o espaço livre.
        /// </summary>
        public static void Confirmar(string titulo, string texto, string rotuloConfirmar, Action confirmar, Action cancelar = null)
        {
            if (confirmar == null) throw new ArgumentNullException(nameof(confirmar));
            FecharConfirmacao();
            Canvas();
            var janela = Kit.Modal(_canvas.transform, 560, out _modal);
            var t = Kit.Texto(janela, titulo ?? "", 22, Theme.Texto, true);
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            var corpo = Kit.Texto(janela, texto ?? "", 14, Theme.TextoDim);
            corpo.font = Theme.TextoCorrido;
            corpo.horizontalOverflow = HorizontalWrapMode.Wrap;
            corpo.verticalOverflow = VerticalWrapMode.Overflow;
            var botoes = Kit.Novo("Botoes", janela);
            Kit.Linha(botoes, 12, 0, TextAnchor.MiddleRight);
            Kit.Tam(botoes, -1, 44);
            Kit.Tam(Kit.NovoBotao(botoes, "Cancelar", Ico.Fechar, Estilo.Secundario, Cancelar, 44).btn, 180, 44);
            Kit.Tam(Kit.NovoBotao(botoes, rotuloConfirmar ?? "Confirmar", Ico.Marca, Estilo.Primario, Aceitar, 44).btn, 220, 44);
            _confirmar = confirmar;
            _cancelar = cancelar;
            _podeConfirmar = null;
            MarcarTroca();
            Anim.Aparecer(_modal, janela);
        }

        /// <summary>
        /// Janela modal com um campo de texto e validação ao digitar. Enter confirma quando válido e Esc cancela.
        /// </summary>
        public static void PedirTexto(string titulo, string texto, string dica, string valorInicial, string rotuloConfirmar,
            Func<string, string> validar, Action<string> confirmar, Action cancelar = null, string icone = null)
        {
            if (confirmar == null) throw new ArgumentNullException(nameof(confirmar));
            FecharConfirmacao();
            Canvas();
            var janela = Kit.Modal(_canvas.transform, 560, out _modal);
            var t = Kit.Texto(janela, titulo ?? "", 22, Theme.Texto, true);
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            if (!string.IsNullOrEmpty(texto))
            {
                var corpo = Kit.Texto(janela, texto, 14, Theme.TextoDim);
                corpo.font = Theme.TextoCorrido;
                corpo.horizontalOverflow = HorizontalWrapMode.Wrap;
                corpo.verticalOverflow = VerticalWrapMode.Overflow;
            }

            string atual = valorInicial ?? "";
            Text erroTxt = null;
            Kit.Botao btnConfirmar = null;
            bool alterado = !string.IsNullOrEmpty(atual);

            string ValidarAtual()
            {
                if (validar == null) return null;
                try { return validar(atual); }
                catch (Exception e) { MelonLoader.MelonLogger.Warning("[Telas] validação: " + e.Message); return "Valor inválido."; }
            }

            void AtualizarEstado()
            {
                string err = ValidarAtual();
                bool valido = err == null;
                if (btnConfirmar != null) btnConfirmar.Interagivel(valido);
                if (erroTxt != null)
                {
                    bool mostrarErro = alterado && err != null;
                    if (erroTxt.gameObject.activeSelf != mostrarErro) erroTxt.gameObject.SetActive(mostrarErro);
                    if (mostrarErro && erroTxt.text != err) erroTxt.text = err;
                }
            }

            var campo = Kit.Campo(janela, dica ?? "", s =>
            {
                atual = s ?? "";
                alterado = true;
                AtualizarEstado();
            }, null, icone);
            campo.text = atual;
            Kit.Tam(campo, -1, 44);

            erroTxt = Kit.Texto(janela, "", 13, Theme.Acento);
            erroTxt.font = Theme.TextoCorrido;
            erroTxt.horizontalOverflow = HorizontalWrapMode.Wrap;
            erroTxt.verticalOverflow = VerticalWrapMode.Overflow;
            erroTxt.gameObject.SetActive(false);

            var botoes = Kit.Novo("Botoes", janela);
            Kit.Linha(botoes, 12);
            Kit.Tam(botoes, -1, 44);
            Kit.Tam(Kit.NovoBotao(botoes, "Cancelar", Ico.Fechar, Estilo.Secundario, Cancelar, 44).btn, 190, 44);
            btnConfirmar = Kit.NovoBotao(botoes, rotuloConfirmar ?? "Confirmar", Ico.Marca, Estilo.Primario, Aceitar, 44);
            Kit.Tam(btnConfirmar.btn, -1, 44, 1);

            _podeConfirmar = () =>
            {
                alterado = true;
                AtualizarEstado();
                return ValidarAtual() == null;
            };
            _confirmar = () => confirmar(atual);
            _cancelar = cancelar;
            AtualizarEstado();
            MarcarTroca();
            Anim.Aparecer(_modal, janela);
            campo.Select();
            campo.ActivateInputField();
        }

        /// <summary>Verdadeiro quando há uma tela cheia ou modal aberto.</summary>
        public static bool AlgumaAberta => Atual != null || ConfirmacaoAberta;

        /// <summary>
        /// Janela modal informativa com ação principal, botão para fechar agora e botão opcional para não mostrar novamente.
        /// Enter aciona o botão principal e Esc fecha.
        /// </summary>
        public static void Aviso(string titulo, string texto, string rotuloAcao, Action acao,
            string rotuloFechar = "Agora não", string rotuloNaoMostrar = null, Action aoNaoMostrar = null)
        {
            if (acao == null) throw new ArgumentNullException(nameof(acao));
            FecharConfirmacao();
            Canvas();
            var janela = Kit.Modal(_canvas.transform, 560, out _modal);
            var t = Kit.Texto(janela, titulo ?? "", 22, Theme.Texto, true);
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            if (!string.IsNullOrEmpty(texto))
            {
                var corpo = Kit.Texto(janela, texto, 14, Theme.TextoDim);
                corpo.font = Theme.TextoCorrido;
                corpo.horizontalOverflow = HorizontalWrapMode.Wrap;
                corpo.verticalOverflow = VerticalWrapMode.Overflow;
            }
            var botoes = Kit.Novo("Botoes", janela);
            Kit.Linha(botoes, 12);
            Kit.Tam(botoes, -1, 44);
            Kit.Tam(Kit.NovoBotao(botoes, rotuloFechar ?? "Fechar", Ico.Fechar, Estilo.Secundario, Cancelar, 44).btn, 190, 44);
            Kit.Tam(Kit.NovoBotao(botoes, rotuloAcao ?? "Abrir", Ico.Avancar, Estilo.Primario, Aceitar, 44).btn, -1, 44, 1);

            if (!string.IsNullOrEmpty(rotuloNaoMostrar) && aoNaoMostrar != null)
            {
                var naoMostrar = Kit.NovoBotao(janela, rotuloNaoMostrar, null, Estilo.Fantasma, () => Responder(aoNaoMostrar), 34, 13, TextAnchor.MiddleCenter);
                naoMostrar.maiusculas = false;
                naoMostrar.visual.tN = Theme.TextoMudo;
                Kit.Tam(naoMostrar.btn, -1, 34);
            }

            _confirmar = acao;
            _cancelar = null;
            _podeConfirmar = null;
            MarcarTroca();
            Anim.Aparecer(_modal, janela);
        }

        /// <summary>Fecha o modal aberto por <see cref="Confirmar"/>, <see cref="PedirTexto"/> ou <see cref="Aviso"/>, se houver.</summary>
        public static void FecharModal() => FecharConfirmacao();

        /// <summary>
        /// Roda <paramref name="acao"/> na thread principal, no próximo quadro. Pode ser chamada de qualquer thread (fim de
        /// um download, resposta da rede); uma exceção na ação vira aviso no log.
        /// </summary>
        public static void NaThreadPrincipal(Action acao)
        {
            if (acao == null) throw new ArgumentNullException(nameof(acao));
            _fila.Enqueue(acao);
        }

        internal static void Abrir(TelaCheia tela)
        {
            if (Atual == tela) return;
            if (Atual != null) Desmontar(Atual);
            Canvas();
            Atual = tela;
            MarcarTroca();
            tela.Vista = new TelaCheiaVista(tela, _canvas.transform);
            if (_modal != null) _modal.transform.SetAsLastSibling();
            Anim.EntrarTela(tela.Vista.Raiz);
        }

        internal static void Fechar(TelaCheia tela)
        {
            if (Atual != tela) return;
            Desmontar(tela);
            Atual = null;
            MarcarTroca();
        }

        static void Desmontar(TelaCheia tela)
        {
            if (tela.Vista != null) UnityEngine.Object.Destroy(tela.Vista.Raiz.gameObject);
            tela.Vista = null;
        }

        static void Canvas()
        {
            if (_canvas != null && !_canvas.WasCollected) return;
            Theme.Carregar();
            _canvas = new GameObject("PBSLoaderCommonInterface_Telas") { layer = 5 };
            UnityEngine.Object.DontDestroyOnLoad(_canvas);
            var cv = _canvas.AddComponent<UnityEngine.Canvas>();
            cv.renderMode = RenderMode.ScreenSpaceOverlay;
            cv.sortingOrder = 880; // acima dos painéis (850), abaixo do menu Mods (900)
            var sc = _canvas.AddComponent<CanvasScaler>();
            sc.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            sc.referenceResolution = new Vector2(1920, 1080);
            sc.matchWidthOrHeight = 0.5f;
            _canvas.AddComponent<GraphicRaycaster>();
        }

        static void Aceitar()
        {
            if (_podeConfirmar != null && !_podeConfirmar()) return;
            Responder(_confirmar);
        }

        static void Cancelar() => Responder(_cancelar);

        static void Responder(Action resposta)
        {
            FecharConfirmacao();
            if (resposta == null) return;
            try { resposta(); }
            catch (Exception e) { MelonLoader.MelonLogger.Warning("[Telas] confirmação: " + e.Message); }
        }

        static void FecharConfirmacao()
        {
            if (_modal != null && !_modal.WasCollected) UnityEngine.Object.Destroy(_modal);
            _modal = null;
            _confirmar = _cancelar = null;
            _podeConfirmar = null;
            MarcarTroca();
        }

        static bool ConfirmacaoAberta => _modal != null && !_modal.WasCollected;

        // Uma tecla que abre ou fecha uma tela ou confirmação não pode ser lida de novo no mesmo quadro, nem por estas
        // telas nem pela tela de seleção do jogo por baixo.
        static void MarcarTroca() => _quadroDaUltimaTroca = Time.frameCount;

        /// <summary>Verdadeiro com tela cheia ou confirmação aberta, ou se uma delas abriu ou fechou neste quadro.</summary>
        internal static bool Ocupando => Atual != null || ConfirmacaoAberta || _quadroDaUltimaTroca == Time.frameCount;

        internal static void Atualizar()
        {
            while (_fila.TryDequeue(out var acao))
            {
                try { acao(); }
                catch (Exception e) { MelonLoader.MelonLogger.Warning("[Telas] ação na thread principal: " + e.Message); }
            }
            PBSLoaderCommonUtils.Entrada.Mouse.Soltar("TelaCheia", Atual != null || ConfirmacaoAberta);
            if (TelaMods.Aberta || CommunityNoticeScreen.Busy || _quadroDaUltimaTroca == Time.frameCount) return;
            if (ConfirmacaoAberta)
            {
                TeclasDaConfirmacao();
                return;
            }
            if (CampoEmFoco()) return;
            if (Atual?.Vista != null) TeclasDaTela(Atual);
        }

        static void TeclasDaConfirmacao()
        {
            if (Input.GetKeyDown(KeyCode.Escape)) Cancelar();
            else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) Aceitar();
        }

        static void TeclasDaTela(TelaCheia tela)
        {
            if (Input.GetKeyDown(KeyCode.Escape)) tela.ApertarVoltar();
            else if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) tela.ApertarAvancar();
            else if (Input.GetKeyDown(KeyCode.DownArrow)) tela.Vista.Mover(1);
            else if (Input.GetKeyDown(KeyCode.UpArrow)) tela.Vista.Mover(-1);
        }

        static bool CampoEmFoco()
        {
            var es = UnityEngine.EventSystems.EventSystem.current;
            var sel = es != null ? es.currentSelectedGameObject : null;
            var campo = sel != null ? sel.GetComponent<InputField>() : null;
            return campo != null && campo.isFocused;
        }
    }
}
