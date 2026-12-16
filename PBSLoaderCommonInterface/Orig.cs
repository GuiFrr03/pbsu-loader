using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace PBSLoaderCommonInterface
{
    // Ponte com a UI original do jogo. A UI nova nunca reimplementa lógica: ela lê estado/textos
    // daqui e dispara os mesmos callbacks que um clique real dispararia.
    internal static class Orig
    {
        // Raiz da cena ativa com esse nome que contém "filho" (há vários roots chamados "Canvas").
        // Procura em todas as cenas carregadas: no sceneLoaded a cena nova ainda pode não ser a ativa.
        internal static Transform Raiz(string nome, string filho = null)
        {
            // As telas originais são Canvas na raiz da cena: o índice de Canvas por nome resolve quase sempre.
            CanvasesPorNome().TryGetValue(nome, out var canvases);
            if (canvases != null)
                foreach (var c in canvases)
                    if (c.t != null && c.topo && (filho == null || c.t.Find(filho) != null)) return c.t;
            if (Raizes().TryGetValue(nome, out var comNome))
                foreach (var t in comNome)
                    if (t != null && (filho == null || t.Find(filho) != null)) return t;
            // Canvas que não estão no topo da cena (dentro de outro objeto) ou em DontDestroyOnLoad,
            // que não aparece em SceneManager.
            if (canvases != null && nome != "PBSLoaderCommonInterface" && nome != "PBSLoaderCommonInterface_Carregando")
                foreach (var c in canvases)
                    if (c.t != null && c.raizCanvas && (filho == null || c.t.Find(filho) != null)) return c.t;
            return null;
        }

        // Raízes das cenas carregadas por nome: o mapa tem milhares de raízes, e cada
        // tela que ainda não achou o seu original varria todas elas de novo (25-30 ms a cada segundo na partida).
        // Fica válida 5 s (a troca de cena invalida): só serve quando a raiz com o nome procurado não é um Canvas.
        static readonly Dictionary<string, List<Transform>> _raizes = new();
        static float _raizesAte = -1f;

        static float _cenaEm;

        internal static void CenaMudou()
        {
            _raizesAte = -1f;
            _cenaEm = Time.unscaledTime;
            _raizPorPonteiro.Clear();
            _canvasPorPonteiro.Clear();
        }

        internal static float SegundosDesdeCena => Time.unscaledTime - _cenaEm;

        static Dictionary<string, List<Transform>> Raizes()
        {
            if (Time.unscaledTime < _raizesAte) return _raizes;
            _raizesAte = Time.unscaledTime + 5f;
            foreach (var l in _raizes.Values) l.Clear();
            _vistos.Clear();
            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                var cena = SceneManager.GetSceneAt(i);
                if (!cena.isLoaded) continue;
                var raizes = cena.GetRootGameObjects();
                if (!ArrayIl2Cpp.LerPonteiros(raizes, _ponteiros))
                {
                    _ponteiros.Clear();
                    foreach (var go in raizes) if (go != null) _ponteiros.Add(go.Pointer);
                }
                foreach (var p in _ponteiros)
                {
                    if (p == System.IntPtr.Zero) continue;
                    _vistos.Add(p);
                    if (!_raizPorPonteiro.TryGetValue(p, out var raiz) || raiz.t == null)
                    {
                        var go = new GameObject(p);
                        raiz = (go.name, go.transform);
                        _raizPorPonteiro[p] = raiz;
                    }
                    if (!_raizes.TryGetValue(raiz.nome, out var l)) _raizes[raiz.nome] = l = new List<Transform>();
                    l.Add(raiz.t);
                }
                System.GC.KeepAlive(raizes);
            }
            EsquecerAusentes(_raizPorPonteiro);
            return _raizes;
        }

        // Nome e Transform de cada raiz e de cada Canvas já vistos, por ponteiro: o mapa tem milhares de raízes e
        // centenas de Canvas, e ler nome, transform e pai de todos cria wrappers a cada varredura. Só os novos são lidos
        // (e os Canvas vencidos); uma raiz renomeada continua com o nome antigo até ser destruída.
        static readonly Dictionary<System.IntPtr, (string nome, Transform t)> _raizPorPonteiro = new();
        static readonly Dictionary<System.IntPtr, (string nome, Transform t, bool topo, bool raizCanvas, float validoAte)> _canvasPorPonteiro = new();
        // Um Canvas movido de pai muda topo e raizCanvas: os dados dele são relidos depois desse tempo.
        const float CanvasValidoSegundos = 10f;
        static readonly List<System.IntPtr> _ponteiros = new();
        static readonly HashSet<System.IntPtr> _vistos = new();
        static readonly List<System.IntPtr> _ausentes = new();

        static void EsquecerAusentes<TValor>(Dictionary<System.IntPtr, TValor> porPonteiro)
        {
            _ausentes.Clear();
            foreach (var p in porPonteiro.Keys) if (!_vistos.Contains(p)) _ausentes.Add(p);
            foreach (var p in _ausentes) porPonteiro.Remove(p);
        }

        // Canvas por nome, montado uma vez por frame: percorrer a lista pela ponte do IL2CPP (um objeto e um nome
        // convertido por Canvas, e o mapa tem centenas em placas e letreiros) custava ~4 ms a cada tela procurada.
        static readonly Dictionary<string, List<(Transform t, bool topo, bool raizCanvas)>> _porNome = new();
        static int _framePorNome = -1;

        static Dictionary<string, List<(Transform t, bool topo, bool raizCanvas)>> CanvasesPorNome()
        {
            if (_framePorNome == Time.frameCount) return _porNome;
            _framePorNome = Time.frameCount;
            foreach (var l in _porNome.Values) l.Clear();
            var canvases = Canvases();
            if (!ArrayIl2Cpp.LerPonteiros(canvases, _ponteiros))
            {
                _ponteiros.Clear();
                foreach (var cv in canvases) if (cv != null) _ponteiros.Add(cv.Pointer);
            }
            _vistos.Clear();
            foreach (var p in _ponteiros)
            {
                if (p == System.IntPtr.Zero) continue;
                _vistos.Add(p);
                if (!_canvasPorPonteiro.TryGetValue(p, out var c) || c.t == null || Time.unscaledTime >= c.validoAte)
                {
                    var cv = new Canvas(p);
                    var t = cv.transform;
                    c = (cv.name, t, t.parent == null, cv.isRootCanvas, Time.unscaledTime + CanvasValidoSegundos);
                    _canvasPorPonteiro[p] = c;
                }
                if (!_porNome.TryGetValue(c.nome, out var l)) _porNome[c.nome] = l = new List<(Transform, bool, bool)>();
                l.Add((c.t, c.topo, c.raizCanvas));
            }
            System.GC.KeepAlive(canvases);
            EsquecerAusentes(_canvasPorPonteiro);
            return _porNome;
        }

        // Lista de Canvas da cena, no máximo uma varredura por frame (várias telas procuram ao mesmo tempo).
        static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<Canvas> _canvases;
        static int _frameCanvases = -1;

        static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppArrayBase<Canvas> Canvases()
        {
            if (_frameCanvases != Time.frameCount || _canvases == null)
            {
                _canvases = Object.FindObjectsOfType<Canvas>(true);
                _frameCanvases = Time.frameCount;
            }
            return _canvases;
        }

        // Ativo considerando os pais até "raiz" (exclusive). Permite mostrar itens de painéis
        // que o jogo mantém fechados (ex.: MENU ENTRADA), respeitando o que o jogo esconde dentro deles.
        internal static bool Ativo(Transform t, Transform raiz)
        {
            for (var x = t; x != null && x != raiz;)
            {
                var elo = EloDe(x);
                if (!elo.go.activeSelf) return false;
                x = elo.pai;
            }
            return t != null;
        }

        internal static bool AtivoProprio(Transform t) => t != null && EloDe(t).go.activeSelf;

        // GameObject, pai e componentes de cada Transform original consultado por quadro. Cada acesso desses ao Il2Cpp
        // cria um wrapper .NET com finalizador, e os vínculos das telas fazem isso dezenas de vezes por quadro. O que
        // fica guardado é relido a cada EloSegundos: um objeto do jogo trocado de pai ou ganhando componente nesse
        // intervalo é visto com até esse atraso.
        sealed class Elo
        {
            internal GameObject go;
            internal Transform pai;
            internal Button botao;
            internal bool botaoLido;
            internal Text texto;
            internal List<(GameObject go, Text txt)> filhosComTexto;
            internal bool textoLido;
            internal float validoAte;
        }

        static readonly Dictionary<System.IntPtr, Elo> _elos = new();
        const float EloSegundos = 1f;
        const int MaxElos = 4096;

        static Elo EloDe(Transform t)
        {
            float agora = Time.unscaledTime;
            if (_elos.TryGetValue(t.Pointer, out var elo) && agora < elo.validoAte && elo.go != null) return elo;
            if (elo == null)
            {
                if (_elos.Count >= MaxElos) _elos.Clear();
                elo = new Elo();
                _elos[t.Pointer] = elo;
            }
            elo.go = t.gameObject;
            elo.pai = t.parent;
            elo.botao = null;
            elo.botaoLido = false;
            elo.texto = null;
            elo.filhosComTexto = null;
            elo.textoLido = false;
            elo.validoAte = agora + EloSegundos;
            return elo;
        }

        static void LerTexto(Transform t, Elo elo)
        {
            elo.textoLido = true;
            elo.texto = t.GetComponent<Text>();
            if (elo.texto != null) return;
            elo.filhosComTexto = new List<(GameObject, Text)>();
            for (int i = 0; i < t.childCount; i++)
            {
                var f = t.GetChild(i);
                var ft = f.GetComponent<Text>();
                if (ft != null) elo.filhosComTexto.Add((f.gameObject, ft));
            }
        }

        // Clique equivalente ao do jogador: Button.onClick, senão os callbacks de clique do EventTrigger.
        internal static void Clicar(Transform t)
        {
            if (t == null) return;
            var btn = t.GetComponent<Button>();
            if (btn != null)
            {
                if (btn.interactable) btn.onClick.Invoke();
                return;
            }
            var et = t.GetComponent<EventTrigger>();
            if (et == null) return;
            EventTrigger.Entry escolhido = null;
            foreach (var e in et.triggers)
            {
                if (e.eventID == EventTriggerType.PointerClick) { escolhido = e; break; }
                if (escolhido == null && (e.eventID == EventTriggerType.PointerDown || e.eventID == EventTriggerType.PointerUp)) escolhido = e;
            }
            escolhido?.callback.Invoke(new PointerEventData(EventSystem.current));
        }

        internal static bool Clicavel(Transform t)
        {
            if (t == null) return false;
            var elo = EloDe(t);
            if (!elo.botaoLido) { elo.botao = t.GetComponent<Button>(); elo.botaoLido = true; }
            return elo.botao == null || elo.botao.interactable;
        }

        // Texto do próprio objeto ou do primeiro Text ativo dentro dele (botões têm o rótulo num filho).
        internal static string Texto(Transform t)
        {
            if (t == null) return null;
            var elo = EloDe(t);
            if (!elo.textoLido) LerTexto(t, elo);
            if (elo.texto != null) return elo.texto.text;
            foreach (var (go, ft) in elo.filhosComTexto)
            {
                if (go == null || !go.activeSelf || ft == null) continue;
                var s = ft.text;
                if (!string.IsNullOrWhiteSpace(s)) return s;
            }
            return null;
        }

        // Botão cujo onClick tem uma chamada persistente (configurada no editor) para "metodo".
        // GetPersistentMethodName foi removido do build, mas os campos internos do UnityEvent
        // (m_PersistentCalls.m_Calls[i].m_MethodName / m_Arguments) continuam lá.
        // Ler as chamadas de cada botão é caro (vários acessos ao IL2CPP por botão), e uma tela procura
        // vários métodos ao montar: os botões da raiz são indexados uma vez por frame.
        internal static Transform BotaoQueChama(Transform raiz, string metodo, int? arg = null)
        {
            if (raiz == null) return null;
            foreach (var (b, m, a) in Indice(raiz))
            {
                if (m != metodo) continue;
                if (arg.HasValue && a != arg.Value) continue;
                if (b != null && !b.WasCollected) return b.transform;
            }
            return null;
        }

        static readonly List<(Button b, string metodo, int? arg)> _indice = new();
        static System.IntPtr _indiceRaiz;
        static int _indiceQuadro = -1;

        static List<(Button b, string metodo, int? arg)> Indice(Transform raiz)
        {
            if (_indiceQuadro == Time.frameCount && _indiceRaiz == raiz.Pointer) return _indice;
            _indiceQuadro = Time.frameCount;
            _indiceRaiz = raiz.Pointer;
            _indice.Clear();
            foreach (var b in raiz.GetComponentsInChildren<Button>(true))
            {
                var chamadas = b.onClick?.m_PersistentCalls?.m_Calls;
                if (chamadas == null) continue;
                for (int i = 0; i < chamadas.Count; i++)
                {
                    var c = chamadas[i];
                    if (c == null) continue;
                    _indice.Add((b, c.m_MethodName, c.m_Arguments != null ? c.m_Arguments.m_IntArgument : (int?)null));
                }
            }
            return _indice;
        }

        // Primeiro botão dentro de "raiz" cujo nome contém "parte" (sem diferenciar maiúsculas).
        internal static Transform BotaoPorNome(Transform raiz, string parte)
        {
            if (raiz == null) return null;
            foreach (var b in raiz.GetComponentsInChildren<Button>(true))
                if (b.name.IndexOf(parte, System.StringComparison.OrdinalIgnoreCase) >= 0) return b.transform;
            return null;
        }

        internal static string Limpo(string s) => string.IsNullOrEmpty(s) ? s : s.Replace("\n", " ").Trim();
    }
}
