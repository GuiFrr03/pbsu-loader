using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace PBSLoaderCommonInterface
{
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
        internal bool ComBusca;
        internal Func<string> Carregando, Erro;
        internal Action TentarDeNovo;
        internal readonly List<(string rotulo, string icone, Action acao)> AcoesDaLista = new();
        internal Func<Texture> Imagem;
        internal Func<string> NotaDaPrevia;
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

        /// <summary>Botão abaixo da lista (ex.: "Adicionar por endereço", "Atualizar").</summary>
        public TelaCheia AcaoDaLista(string rotulo, Action acao, string icone = null)
        {
            if (acao == null) throw new ArgumentNullException(nameof(acao));
            AcoesDaLista.Add((rotulo, icone, acao));
            return this;
        }

        /// <summary>Imagem do centro, ajustada ao espaço sem distorcer; sem imagem, mostra <paramref name="nota"/>.</summary>
        public TelaCheia Previa(Func<Texture> imagem, Func<string> nota = null)
        {
            Imagem = imagem;
            NotaDaPrevia = nota;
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
            MarcarTroca();
            Anim.Aparecer(_modal, janela);
        }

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

        static void Aceitar() => Responder(_confirmar);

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
            if (TelaMods.Aberta || CampoEmFoco() || _quadroDaUltimaTroca == Time.frameCount) return;
            if (ConfirmacaoAberta) TeclasDaConfirmacao();
            else if (Atual?.Vista != null) TeclasDaTela(Atual);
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
