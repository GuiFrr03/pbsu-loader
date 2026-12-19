using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;
using Il2CppInterop.Runtime;
using MelonLoader.NativeUtils;
using PBSLoaderCommonUtils;
using UnityEngine;
using UnityEngine.UI;

namespace PBSLoaderCommonInterface
{
    // Menu da partida. No original é o overlay do ALT (CanvasPC, ativo só com a tecla pressionada).
    // Aqui ele vira uma sidebar à esquerda, no estilo do menu lateral do Assetto Corsa EVO, que não
    // depende do ALT: fechada, sobra só um chevron semi-opaco no canto superior esquerdo; aberta:
    //   cabeçalho com o chevron de fechar;
    //   seções em acordeão (veículo, controles, funções, animações, ambiente), cada uma com chevron;
    //   rodapé fixo com volume, menu principal e sair.
    // O atalho configurável (padrão `, a crase) também abre e fecha. Com a sidebar aberta o cursor fica livre;
    // ao fechar, o PBSLoaderCommonUtils devolve o cursor ao jogo.
    // Os itens chamam os botões originais direto (onClick), sem abrir os submenus do jogo.
    internal sealed partial class TelaAlt : Tela
    {
        protected override string NomeCanvas => "CanvasPC";
        protected override string FilhoObrigatorio => "btSeuOnibus";
        // A HUD (Canvas ordem 0) tem imagens invisíveis da interface mobile que recebem cliques.
        protected override int? OrdemCanvas => 500;
        protected override bool SempreVisivel => true;

        const float Largura = 340, Margem = 24;

        internal static Atalho TeclaMenu;
        static string NomeTecla => TeclaMenu != null ? TeclaMenu.Combinacao.Legivel() : "` (crase)";

        // Itens com rótulo próprio, agrupados (filho do CanvasPC ou do submenu, rótulo).
        static readonly (string grupo, (string filho, string rotulo)[] itens)[] MenuVeiculo =
        {
            ("Viagem", new[] { ("btDestino", "Destino e letreiro"), ("btSalvarJogo", "Salvar viagem"),
                               ("btCarregarJogo", "Carregar viagem"), ("btRelatorio", "Relatório da viagem") }),
            ("Cabine", new[] { ("btPosBancoMotorista", "Ajuste do banco") }),
            ("Tela", new[] { ("btResolucao", "Resolução"), ("btResolucao FULLSCREEN", "Alternar tela cheia") }),
            ("Sistema", new[] { ("btOpcoes Diversas", "Configurações"), ("btAtualizaRadio1", "Recarregar músicas da rádio") }),
            ("Ferramentas de mod", new[] { ("btTelemetry", "Telemetria"), ("btInspector", "Inspetor técnico"),
                                           ("btAeroSurface", "Superfícies aerodinâmicas"), ("btTrisCounter", "Contador de polígonos") }),
        };

        static readonly (string grupo, (string filho, string rotulo)[] itens)[] MenuControles =
        {
            ("Modo de controle", new[] { ("btTeclado", "Teclado"), ("btMouse", "Mouse"), ("btTecladoNumerico", "Teclado numérico"),
                                         ("btTecladoMouse", "Mouse e teclado"), ("btVolanteGenerico", "Volante ou joystick"),
                                         ("btVolanteG27", "Volante Logitech (antigo)"), ("btVolanteThrustmaster", "Volante Thrustmaster (antigo)") }),
            ("Ajustes", new[] { ("btSensibilidade", "Sensibilidade e opções"), ("btRemap", "Remapear controles") }),
        };

        // Funções do veículo (caminho no CanvasPC, ícone, rótulo), em grupos. As de carroceria (janelas, limpadores)
        // ficam no painel da direita (TelaAltCarroceria.cs).
        static readonly (string grupo, (string caminho, string icone, string rotulo)[] itens)[] Funcoes =
        {
            ("Fotos", new[] { ("bt screenshot", Ico.Camera, "Tirar foto"), ("bt screenshot 360", Ico.Foto360, "Foto 360°") }),
        };

        static readonly string[] Animacoes =
            { "btAnim", "btAnim (1)", "btAnim (2)", "btAnim (3)", "btAnim (4)", "btAnim (5)", "btAnim (6)", "btAnim (7)", "btAnim (8)", "btAnim (9)" };

        protected override string[] Cobertos
        {
            get
            {
                var l = new List<string> { "btControles", "btHoraEClima", "btConsole", "btSair", "btEntrada", "btSeuOnibus", "sliderVolume", "btDica do dia", "btFogClima" };
                foreach (var g in Funcoes) foreach (var f in g.itens) l.Add(f.caminho);
                foreach (var g in FuncoesCarroceria) foreach (var f in g.itens) l.Add(f.caminho);
                l.AddRange(Animacoes);
                return l.ToArray();
            }
        }

        // Estado entre partidas (enquanto o jogo estiver aberto): sidebar aberta e seções expandidas.
        static bool _aberta;
        static readonly HashSet<string> _abertas = new() { "Veículo" };
        static RectTransform _raizAtual, _sidebarAtual, _carroceriaAtual;

        internal static bool Aberta => _aberta && _raizAtual != null && !_raizAtual.WasCollected && _raizAtual.gameObject.activeInHierarchy;
        internal static bool AtivoNaPartida => _raizAtual != null && !_raizAtual.WasCollected && _raizAtual.gameObject.activeInHierarchy;
        internal static float LarguraEsquerdaOcupada => Aberta ? Largura + Margem : 0f;

        sealed class Secao
        {
            public string nome, icone;
            public RectTransform cabeca, corpo;
            public Text chevron;
        }

        readonly List<Secao> _secoes = new();
        RectTransform _sidebar, _chevron;
        ScrollRect _scroll;

        protected override void Construir()
        {
            _raizAtual = raiz;
            Sidebar();
            Chevron();
            Aplicar();
            Carroceria();
            ChevronCarroceria();
            AplicarCarroceria();
            Sync(() =>
            {
                if (TeclaMenu == null || !TeclaMenu.Apertou) return;
                Abrir(!_aberta);
                Som.Tocar(_aberta ? Som.Efeito.Lista : Som.Efeito.Cancelar);
            });
        }

        // ---------- sidebar expandida ----------

        void Sidebar()
        {
            _sidebar = Kit.Novo("Sidebar", raiz);
            _sidebarAtual = _sidebar;
            _sidebar.anchorMin = new Vector2(0, 0); _sidebar.anchorMax = new Vector2(0, 1); _sidebar.pivot = new Vector2(0, 0.5f);
            _sidebar.offsetMin = new Vector2(Margem, Margem); _sidebar.offsetMax = new Vector2(Margem + Largura, -Margem);
            Kit.Fundo(_sidebar, Theme.Solido, Theme.Painel);
            Kit.Contorno(_sidebar, Theme.Linha);
            var col = Kit.Coluna(_sidebar, 0);
            Kit.Pad(col, 0, 0, 0, 0);

            // Cabeçalho: marca + título + chevron de recolher.
            var cab = Kit.Novo("Cabecalho", _sidebar);
            var hl = Kit.Linha(cab, 10);
            Kit.Pad(hl, 18, 10, 0, 0);
            Kit.Tam(cab, -1, 64);
            var marca = Kit.Novo("Marca", cab);
            Kit.Tam(marca, 10, 30);
            var barra = Kit.Ancorar(Kit.Novo("Barra", marca), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(5, 30));
            barra.localEulerAngles = new Vector3(0, 0, -14f);
            Kit.Fundo(barra, null, Theme.Acento).raycastTarget = false;
            var tit = Kit.Texto(cab, "Menu da viagem", 20, Theme.Texto, true);
            tit.horizontalOverflow = HorizontalWrapMode.Overflow;
            Kit.Tam(tit, -1, 30, 1);
            var fechar = Kit.NovoBotao(cab, null, Ico.SetaEsq, Estilo.Icone, () => Abrir(false), 40);
            fechar.visual.som = Som.Efeito.Cancelar;
            fechar.visual.dica = Kit.Dica(fechar.go.GetComponent<RectTransform>(), "Fechar", direita: true);
            Kit.Divisoria(_sidebar);

            // Acesso rápido (sempre visível sem abrir seções)
            AcessoRapido(_sidebar);
            Kit.Divisoria(_sidebar);

            // Corpo com rolagem: seções em acordeão.
            var corpoLista = Kit.Novo("Corpo", _sidebar);
            Kit.Tam(corpoLista, -1, -1, 1, 1);
            var cl = Kit.Coluna(corpoLista, 0);
            Kit.Pad(cl, 8, 4, 8, 8);
            var conteudo = Kit.Lista(corpoLista, out _scroll, 2);

            SecaoMenu(conteudo, "Veículo", Ico.Onibus, "btSeuOnibus/menuSeuOnibus", MenuVeiculo);
            SecaoMenu(conteudo, "Controles", Ico.Teclado, "btControles/menuControles", MenuControles);
            SecaoFuncoes(conteudo);
            SecaoAmbiente(conteudo);
            SecaoMods(conteudo);

            // Rodapé fixo.
            Kit.Divisoria(_sidebar);
            var rod = Kit.Novo("Rodape", _sidebar);
            var rc = Kit.Coluna(rod, 4);
            Kit.Pad(rc, 12, 12, 10, 12);
            Volume(rod);
            Item(rod, "btEntrada", Ico.Casa, "Menu principal", null);
            var sair = Botao(rod, "btSair", Ico.Desligar, Estilo.Perigo, "Sair do jogo", null, altura: 42);
            Kit.Tam(sair.btn, -1, 42);
        }

        // Seção recolhível: cabeçalho (ícone, nome, chevron) e corpo.
        Secao NovaSecao(Transform pai, string nome, string icone)
        {
            var s = new Secao { nome = nome, icone = icone };
            var cab = Kit.NovoBotao(pai, nome, icone, Estilo.Fantasma, () => Alternar(s), 46);
            cab.rotulo.fontStyle = FontStyle.Bold;
            Kit.Pad(cab.go.GetComponent<HorizontalLayoutGroup>(), 12, 14, 0, 0);
            // Chevron "›" que gira 90° para "⌄" quando a seção abre.
            s.chevron = Kit.Icone(cab.go.transform, Ico.SetaDir, 11, Theme.TextoMudo);
            s.cabeca = cab.go.GetComponent<RectTransform>();
            s.corpo = Kit.Novo("Corpo " + nome, pai);
            Kit.Coluna(s.corpo, 2);
            Kit.Pad(s.corpo.GetComponent<VerticalLayoutGroup>(), 0, 0, 0, 10);
            _secoes.Add(s);
            Atualizar(s);
            return s;
        }

        void Alternar(Secao s)
        {
            if (!_abertas.Remove(s.nome)) _abertas.Add(s.nome);
            Atualizar(s, true);
        }

        void Atualizar(Secao s, bool animar = false)
        {
            bool aberta = _abertas.Contains(s.nome);
            bool mudou = s.corpo.gameObject.activeSelf != aberta;
            if (mudou) s.corpo.gameObject.SetActive(aberta);
            if (!animar) { s.chevron.transform.localEulerAngles = new Vector3(0, 0, aberta ? -90f : 0f); return; }
            Anim.Girar(s.chevron.transform, aberta ? -90f : 0f);
            if (mudou && aberta)
            {
                var filhos = new List<GameObject>();
                for (int i = 0; i < s.corpo.childCount; i++) if (s.corpo.GetChild(i).gameObject.activeSelf) filhos.Add(s.corpo.GetChild(i).gameObject);
                Anim.Cascata(filhos, 0.025f, 0.4f, 20, -24f);
            }
        }

        void SecaoMenu(Transform pai, string nome, string icone, string caminhoMenu, (string grupo, (string filho, string rotulo)[] itens)[] grupos)
        {
            var menu = O(caminhoMenu);
            if (menu == null) return;
            var s = NovaSecao(pai, nome, icone);
            var usados = new HashSet<string>();
            foreach (var (grupo, itens) in grupos)
            {
                var rotulo = RotuloGrupo(s.corpo, grupo);
                var botoes = new List<Kit.Botao>();
                foreach (var (filho, texto) in itens)
                {
                    usados.Add(filho);
                    if (menu.Find(filho) == null) continue;
                    botoes.Add(Item(s.corpo, caminhoMenu + "/" + filho, null, texto, caminhoMenu));
                    if (filho == "btResolucao") LinhaResolucao(s.corpo, menu, caminhoMenu, usados);
                }
                EsconderRotuloSemItens(rotulo, botoes);
            }

            // Botões que o jogo tenha e que não estão na lista acima (versões futuras).
            List<Kit.Botao> outros = null;
            GameObject rotuloOutros = null;
            for (int i = 0; i < menu.childCount; i++)
            {
                var f = menu.GetChild(i);
                if (usados.Contains(f.name) || f.GetComponent<Button>() == null) continue;
                if (rotuloOutros == null) { rotuloOutros = RotuloGrupo(s.corpo, "Outros"); outros = new List<Kit.Botao>(); }
                outros.Add(Botao(s.corpo, caminhoMenu + "/" + f.name, null, Estilo.Fantasma, f.name, "", caminhoMenu, altura: 38));
            }
            if (rotuloOutros != null) EsconderRotuloSemItens(rotuloOutros, outros);
        }

        void SecaoFuncoes(Transform pai)
        {
            var s = NovaSecao(pai, "Funções do veículo", Ico.Ferramenta);
            foreach (var (grupo, itens) in Funcoes)
            {
                var rotulo = RotuloGrupo(s.corpo, grupo);
                var botoes = new List<Kit.Botao>();
                foreach (var (caminho, icone, texto) in itens) botoes.Add(Item(s.corpo, caminho, icone, texto, null));
                EsconderRotuloSemItens(rotulo, botoes);
            }
        }

        // Animações do mod do veículo (o jogo mostra só as que o veículo tem), em grade de 5.
        void SecaoAnimacoes(Transform pai)
        {
            var s = NovaSecao(pai, "Animações", Ico.Play);
            RectTransform linha = null;
            for (int i = 0; i < Animacoes.Length; i++)
            {
                if (i % 5 == 0)
                {
                    linha = Kit.Novo("Animacoes", s.corpo);
                    var hl = Kit.Linha(linha, 6);
                    Kit.Pad(hl, 12, 4, 4, 4);
                    Kit.Tam(linha, -1, 52);
                }
                var b = Botao(linha, Animacoes[i], null, Estilo.Secundario, (i + 1).ToString(), null, altura: 44, tamFonte: 16, alin: TextAnchor.MiddleCenter);
                Kit.Tam(b.btn, 52, 44);
            }
            // A seção some quando o veículo não tem animações.
            Sync(() =>
            {
                bool alguma = false;
                foreach (var a in Animacoes) { if (Orig.AtivoProprio(O(a))) { alguma = true; break; } }
                if (s.cabeca.gameObject.activeSelf != alguma) s.cabeca.gameObject.SetActive(alguma);
                if (!alguma && s.corpo.gameObject.activeSelf) s.corpo.gameObject.SetActive(false);
                if (alguma) Atualizar(s);
            });
        }

        void SecaoAmbiente(Transform pai)
        {
            var s = NovaSecao(pai, "Ambiente e interface", Ico.Brilho);
            RotuloGrupo(s.corpo, "Clima e céu");
            Item(s.corpo, "btHoraEClima", Ico.Relogio, "Hora e clima", null);
            Item(s.corpo, "btFogClima", Ico.Nuvem, "Neblina rápida", null);

            RotuloGrupo(s.corpo, "Painéis e tela");
            var btF4 = Kit.NovoBotao(s.corpo, "Menu rápido (F4)", Ico.Config, Estilo.Fantasma, AbrirMenuF4, 38);
            Kit.Pad(btF4.go.GetComponent<HorizontalLayoutGroup>(), 12, 12, 0, 0);

            var btEsp = Kit.NovoBotao(s.corpo, "Espelhos virtuais", Ico.Camera, Estilo.Fantasma, () => AbrirPainelCanvas("botoesAjusteEspelhoVirtual"), 38);
            Kit.Pad(btEsp.go.GetComponent<HorizontalLayoutGroup>(), 12, 12, 0, 0);

            var btGps = Kit.NovoBotao(s.corpo, "Radar / GPS", Ico.Globo, Estilo.Fantasma, HudRadar.AlternarGps, 38);
            Kit.Pad(btGps.go.GetComponent<HorizontalLayoutGroup>(), 12, 12, 0, 0);
            Sync(() => btGps.Selecionado(HudRadar.GpsVisivel));

            var btHud = Kit.NovoBotao(s.corpo, "Painel de condução (HUD)", Ico.Onibus, Estilo.Fantasma, HudPainel.Alternar, 38);
            Kit.Pad(btHud.go.GetComponent<HorizontalLayoutGroup>(), 12, 12, 0, 0);
            Sync(() => btHud.Selecionado(HudPainel.Pref == null || HudPainel.Pref.Value));

            RotuloGrupo(s.corpo, "Sistema");
            Item(s.corpo, "btConsole", Ico.Console, "Console", null);
        }

        void AcessoRapido(Transform pai)
        {
            var box = Kit.Novo("AcessoRapido", pai);
            var col = Kit.Coluna(box, 6);
            Kit.Pad(col, 12, 12, 10, 10);

            var l1 = Kit.Novo("L1", box);
            var hl1 = Kit.Linha(l1, 6);
            hl1.childForceExpandWidth = true;
            Kit.Tam(l1, -1, 34);
            var btClima = Botao(l1, "btHoraEClima", Ico.Relogio, Estilo.Secundario, "Clima", null, null, altura: 34, tamFonte: 12, alin: TextAnchor.MiddleCenter);
            btClima.btn.onClick.AddListener((UnityEngine.Events.UnityAction)(Action)(() => Abrir(false)));
            Kit.Tam(btClima.btn, -1, 34, 1);

            var btF4 = Kit.NovoBotao(l1, "Menu F4", Ico.Config, Estilo.Secundario, AbrirMenuF4, 34, 12, TextAnchor.MiddleCenter);
            Kit.Tam(btF4.btn, -1, 34, 1);

            var l2 = Kit.Novo("L2", box);
            var hl2 = Kit.Linha(l2, 6);
            hl2.childForceExpandWidth = true;
            Kit.Tam(l2, -1, 34);
            var btGps = Kit.NovoBotao(l2, "Radar", Ico.Globo, Estilo.Secundario, HudRadar.AlternarGps, 34, 12, TextAnchor.MiddleCenter);
            Kit.Tam(btGps.btn, -1, 34, 1);
            Sync(() => btGps.Selecionado(HudRadar.GpsVisivel));

            var btHud = Kit.NovoBotao(l2, "Painel HUD", Ico.Onibus, Estilo.Secundario, HudPainel.Alternar, 34, 12, TextAnchor.MiddleCenter);
            Kit.Tam(btHud.btn, -1, 34, 1);
            Sync(() => btHud.Selecionado(HudPainel.Pref == null || HudPainel.Pref.Value));
        }

        void AbrirMenuF4() => AbrirPainelCanvas("botoesControlesExtras");

        void AbrirPainelCanvas(string nome)
        {
            var p = Orig.Raiz("Canvas", nome)?.Find(nome)?.gameObject;
            if (p == null) return;
            Abrir(false);
            p.SetActive(!p.activeSelf);
        }

        // Mods: as ações que cada mod registrou (PainelMods.Acao), agrupadas por mod, e o painel de opções.
        void SecaoMods(Transform pai)
        {
            var s = NovaSecao(pai, "Mods", Ico.Config);
            foreach (var kv in PainelMods.Mods)
            {
                if (kv.Value.acoes.Count == 0) continue;
                RotuloGrupo(s.corpo, TelaMods.NomeDe(kv.Key));
                foreach (var (rotulo, _, acao) in kv.Value.acoes)
                {
                    var a = acao;
                    var r = rotulo;
                    var b = Kit.NovoBotao(s.corpo, rotulo, null, Estilo.Fantasma, () =>
                    {
                        Abrir(false); // o painel do mod aparece sem a sidebar por cima
                        try { a(); } catch (Exception e) { MelonLoader.MelonLogger.Warning($"[Mods] ação '{r}' falhou: {e.Message}"); }
                    }, 38);
                    Kit.Pad(b.go.GetComponent<HorizontalLayoutGroup>(), 12, 12, 0, 0);
                }
            }
            RotuloGrupo(s.corpo, "Ajustes");
            var op = Kit.NovoBotao(s.corpo, "Opções dos mods", Ico.Config, Estilo.Fantasma, () => { Abrir(false); TelaMods.Abrir(); }, 38);
            Kit.Pad(op.go.GetComponent<HorizontalLayoutGroup>(), 12, 12, 0, 0);
        }

        Kit.Botao Item(Transform pai, string caminho, string icone, string rotulo, string ate)
        {
            var b = Botao(pai, caminho, icone, Estilo.Fantasma, rotulo, null, ate, altura: 38);
            Kit.Pad(b.go.GetComponent<HorizontalLayoutGroup>(), 12, 12, 0, 0);
            return b;
        }

        // Rótulo de grupo com o mesmo recuo do texto dos itens (12 px).
        GameObject RotuloGrupo(Transform pai, string texto)
        {
            var g = Kit.Novo("Grupo", pai);
            var hl = Kit.Linha(g, 0, 0, TextAnchor.LowerLeft);
            Kit.Pad(hl, 12, 0, 0, 4);
            Kit.Tam(g, -1, 28);
            Kit.Rotulo(g, texto);
            return g.gameObject;
        }

        // O rótulo do grupo some quando nenhum item dele está visível (ex.: ferramentas de mod desligadas).
        void EsconderRotuloSemItens(GameObject rotulo, List<Kit.Botao> botoes)
        {
            Sync(() =>
            {
                bool algum = false;
                foreach (var b in botoes) if (b.go.activeSelf) { algum = true; break; }
                if (rotulo.activeSelf != algum) rotulo.SetActive(algum);
            });
        }

        // Percentuais de resolução lado a lado, logo abaixo do item "Resolução".
        void LinhaResolucao(Transform pai, Transform menu, string caminhoMenu, HashSet<string> usados)
        {
            var linha = Kit.Novo("Resolucao", pai);
            var hl = Kit.Linha(linha, 4);
            Kit.Pad(hl, 12, 4, 2, 6);
            hl.childForceExpandWidth = true;
            Kit.Tam(linha, -1, 42);
            for (int i = 0; i < menu.childCount; i++)
            {
                var f = menu.GetChild(i);
                if (!f.name.StartsWith("btResolucao ", StringComparison.Ordinal) || f.name.Contains("FULLSCREEN")) continue;
                usados.Add(f.name);
                var b = Botao(linha, caminhoMenu + "/" + f.name, null, Estilo.Secundario, f.name, "", caminhoMenu, altura: 34, alin: TextAnchor.MiddleCenter);
                Kit.Tam(b.btn, -1, 34, 1);
            }
        }

        void Volume(Transform pai)
        {
            var grupo = Kit.Novo("Volume", pai);
            var hl = Kit.Linha(grupo, 10);
            Kit.Pad(hl, 12, 4, 0, 0);
            Kit.Tam(grupo, -1, 40);
            Kit.Icone(grupo, Ico.Som, 16, Theme.TextoDim);
            bool sincronizando = false;
            var nosso = Kit.NovoSlider(grupo, 200, v =>
            {
                if (sincronizando) return;
                var o = O("sliderVolume")?.GetComponent<Slider>();
                if (o != null) o.value = Mathf.Lerp(o.minValue, o.maxValue, v); // dispara o onValueChanged do jogo
            });
            Kit.Tam(nosso, -1, 32, 1);
            Sync(() =>
            {
                var o = O("sliderVolume")?.GetComponent<Slider>();
                bool vis = o != null && o.gameObject.activeSelf;
                if (grupo.gameObject.activeSelf != vis) grupo.gameObject.SetActive(vis);
                if (!vis) return;
                float v = o.normalizedValue;
                if (Mathf.Abs(nosso.value - v) > 0.001f) { sincronizando = true; nosso.value = v; sincronizando = false; }
            });
        }

        // ---------- chevron (sidebar fechada) ----------

        // Botão discreto no canto superior esquerdo: semi-opaco em repouso, opaco com o mouse em cima.
        void Chevron()
        {
            var b = Kit.NovoBotao(raiz, null, Ico.SetaDir, Estilo.Icone, () => Abrir(true), 44);
            b.visual.som = Som.Efeito.Lista;
            _chevron = b.go.GetComponent<RectTransform>();
            Kit.Ancorar(_chevron, new Vector2(0, 1), new Vector2(Margem, -Margem), new Vector2(44, 44));
            b.go.GetComponent<LayoutElement>().ignoreLayout = true;
            b.visual.dica = Kit.Dica(_chevron, "Menu da viagem (" + NomeTecla + ")", direita: true);
            var grupo = b.go.AddComponent<CanvasGroup>();
            Kit.AoQuadro(b.go, () => grupo.alpha = Mathf.Lerp(0.45f, 1f, b.visual.h));
        }

        internal void Abrir(bool aberta)
        {
            _aberta = aberta;
            Aplicar();
            if (!aberta) return;
            Anim.Deslizar(_sidebar);
            // Cabeçalhos e itens visíveis entram em cascata logo atrás do painel.
            var itens = new List<GameObject>();
            var c = _scroll.content;
            for (int i = 0; i < c.childCount && itens.Count < 24; i++) if (c.GetChild(i).gameObject.activeSelf) itens.Add(c.GetChild(i).gameObject);
            Anim.Cascata(itens, 0.025f, 0.45f, 24, -40f);
        }

        void Aplicar()
        {
            _sidebar.gameObject.SetActive(_aberta);
            _chevron.gameObject.SetActive(!_aberta);
        }

        // ---------- cursor ----------

        // Chamado a cada frame: com a sidebar aberta e visível, a tela de mods ou algum painel do mod (clima,
        // banco, configurações...) aberto, o cursor fica solto. Quem decide o cursor é o PBSLoaderCommonUtils; ao parar de
        // pedir, ele volta ao jogo (sem restaurar estados guardados, que travavam o mouse).
        internal static void ManterCursor(bool painel = false)
        {
            bool usando = TelaMods.Aberta || painel
                || ((_aberta || _carroceriaAberta) && _raizAtual != null && !_raizAtual.WasCollected && _raizAtual.gameObject.activeInHierarchy);
            Mouse.Soltar("PBSLoaderCommonInterface", usando);
        }

        internal static bool MouseSobreSidebar()
        {
            var pos = Input.mousePosition;
            return Contem(_sidebarAtual, _aberta, pos) || Contem(_carroceriaAtual, _carroceriaAberta, pos);
        }

        static bool Contem(RectTransform rt, bool aberta, Vector3 pos) =>
            aberta && rt != null && !rt.WasCollected && rt.gameObject.activeInHierarchy
            && RectTransformUtility.RectangleContainsScreenPoint(rt, pos, null);
    }

    // Impede que o scroll do mouse sobre as sidebars ou painéis laterais dê zoom na câmera do jogo,
    // sem bloquear o Input.mouseScrollDelta usado pelos ScrollRects do uGUI.
    internal static class BloqueioScrollCamera
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate float LerEixo(IntPtr nome);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate void LerScroll(out Vector2 ret);

        static readonly LerEixo DesvioAxis = nome =>
        {
            try { return BloquearEixo(nome) ? 0f : _axis.Trampoline(nome); }
            catch { try { return _axis.Trampoline(nome); } catch { return 0f; } }
        };
        static readonly LerEixo DesvioAxisRaw = nome =>
        {
            try { return BloquearEixo(nome) ? 0f : _axisRaw.Trampoline(nome); }
            catch { try { return _axisRaw.Trampoline(nome); } catch { return 0f; } }
        };
        static readonly LerScroll DesvioScroll = (out Vector2 ret) =>
        {
            try
            {
                if (_profundidadeCamera > 0 && Environment.CurrentManagedThreadId == _mainThreadId) { ret = Vector2.zero; return; }
                _scrollDelta.Trampoline(out ret);
            }
            catch { ret = Vector2.zero; }
        };

        static NativeHook<LerEixo> _axis, _axisRaw;
        static NativeHook<LerScroll> _scrollDelta;
        static bool _instalado;
        static int _mainThreadId;
        static int _profundidadeCamera;
        static volatile bool _sobreMenu;

        // Chamado uma vez por quadro na thread principal (AtualizarQuadro) para não chamar APIs Unity de dentro do detour nativo.
        internal static void AtualizarCache()
        {
            _sobreMenu = !Sdk.ModoSeguro && !Vista.Assumida && (TelaAlt.MouseSobreSidebar() || Paineis.MouseSobrePainel());
        }

        static bool BloquearEixo(IntPtr nome)
        {
            if (!_sobreMenu || nome == IntPtr.Zero || Environment.CurrentManagedThreadId != _mainThreadId) return false;
            try
            {
                string s = IL2CPP.Il2CppStringToManaged(nome);
                return s != null && s.IndexOf("Scroll", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }

        internal static void Instalar()
        {
            if (_instalado) return;
            _instalado = true;
            _mainThreadId = Environment.CurrentManagedThreadId;
            try
            {
                Ganchar("UnityEngine.Input::GetAxis(System.String)", DesvioAxis, out _axis);
                Ganchar("UnityEngine.Input::GetAxisRaw(System.String)", DesvioAxisRaw, out _axisRaw);
                Ganchar("UnityEngine.Input::get_mouseScrollDelta_Injected(UnityEngine.Vector2&)", DesvioScroll, out _scrollDelta);
            }
            catch (Exception e)
            {
                MelonLoader.MelonLogger.Warning("[TelaAlt] gancho de scroll da câmera indisponível: " + e.Message);
            }
        }

        static void Ganchar<T>(string icall, T desvio, out NativeHook<T> destino) where T : Delegate
        {
            IntPtr alvo = IL2CPP.il2cpp_resolve_icall(icall);
            if (alvo == IntPtr.Zero) throw new InvalidOperationException("icall não encontrado: " + icall);
            destino = new NativeHook<T>(alvo, Marshal.GetFunctionPointerForDelegate(desvio));
            destino.Attach();
        }

        static void Entrar(out bool entrou)
        {
            entrou = _sobreMenu;
            if (entrou) _profundidadeCamera++;
        }

        static void Sair(bool entrou)
        {
            if (entrou && _profundidadeCamera > 0) _profundidadeCamera--;
        }

        [HarmonyPatch(typeof(Il2Cpp.MouseOrbitCSHARP), nameof(Il2Cpp.MouseOrbitCSHARP.ZoomExterno))]
        static class PatchZoomExterno { static bool Prefix() => _profundidadeCamera == 0; }

        [HarmonyPatch(typeof(Il2Cpp.MouseOrbitCSHARP), nameof(Il2Cpp.MouseOrbitCSHARP.ZoomInterno))]
        static class PatchZoomInterno { static bool Prefix() => _profundidadeCamera == 0; }

        [HarmonyPatch(typeof(Il2Cpp.MouseOrbitCSHARP), nameof(Il2Cpp.MouseOrbitCSHARP.Update))]
        static class PatchUpdate
        {
            static void Prefix(out bool __state) => Entrar(out __state);
            static void Finalizer(bool __state) => Sair(__state);
        }

        [HarmonyPatch(typeof(Il2Cpp.MouseOrbitCSHARP), nameof(Il2Cpp.MouseOrbitCSHARP.LateUpdate))]
        static class PatchLateUpdate
        {
            static void Prefix(out bool __state) => Entrar(out __state);
            static void Finalizer(bool __state) => Sair(__state);
        }
    }

    // Quando o atalho da carroceria usa Alt, oculta LeftAlt/RightAlt das leituras nativas do jogo
    // usando o gancho compartilhado Teclado.OcultarAlt (PBSLoaderCommonUtils >= 2.6.0) apenas durante
    // MepCanvasPC.Update, MepMobileControls.Update e VPStandardInputMep.UpdateVehicle/FixedUpdateVehicle.
    internal static class BloqueioAltDirecao
    {
        static readonly bool _suportaOcultarAlt = Sdk.Atende(Sdk.Versao, "2.6.0");
        static int _ocultarProfundidade;

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void DefinirOcultarAlt(bool ocultar) => Teclado.OcultarAlt(ocultar);

        static bool UsaAlt()
        {
            if (Sdk.ModoSeguro || !_suportaOcultarAlt || !TelaAlt.AtivoNaPartida || TelaAlt.TeclaCarroceria == null) return false;
            var tecla = TelaAlt.TeclaCarroceria.Combinacao.Tecla;
            return tecla == KeyCode.LeftAlt || tecla == KeyCode.RightAlt;
        }

        static void Entrar(out bool entrou)
        {
            entrou = UsaAlt();
            if (!entrou) return;
            if (_ocultarProfundidade == 0) DefinirOcultarAlt(true);
            _ocultarProfundidade++;
            Il2Cpp.MepMobileControls.apertandoAlt = false;
        }

        static void Sair(bool entrou)
        {
            if (!entrou) return;
            if (_ocultarProfundidade > 0 && --_ocultarProfundidade == 0) DefinirOcultarAlt(false);
            Il2Cpp.MepMobileControls.apertandoAlt = false;
        }

        [HarmonyPatch(typeof(Il2Cpp.MepCanvasPC), nameof(Il2Cpp.MepCanvasPC.Update))]
        static class PatchCanvasPC
        {
            static void Prefix(out bool __state) => Entrar(out __state);
            static void Finalizer(bool __state) => Sair(__state);
        }

        [HarmonyPatch(typeof(Il2Cpp.MepMobileControls), nameof(Il2Cpp.MepMobileControls.Update))]
        static class PatchMobileControls
        {
            static void Prefix(out bool __state) => Entrar(out __state);
            static void Finalizer(bool __state) => Sair(__state);
        }

        [HarmonyPatch(typeof(Il2Cpp.VPStandardInputMep), nameof(Il2Cpp.VPStandardInputMep.UpdateVehicle))]
        static class PatchVppUpdate
        {
            static void Prefix(out bool __state) => Entrar(out __state);
            static void Finalizer(bool __state) => Sair(__state);
        }

        [HarmonyPatch(typeof(Il2Cpp.VPStandardInputMep), nameof(Il2Cpp.VPStandardInputMep.FixedUpdateVehicle))]
        static class PatchVppFixedUpdate
        {
            static void Prefix(out bool __state) => Entrar(out __state);
            static void Finalizer(bool __state) => Sair(__state);
        }
    }

    // Com "Rodar fora de foco" ativo (Alt+Tab), o Unity continua atualizando Input.mousePosition fora da janela,
    // fazendo o controle por mouse/VPP esterçar o volante sozinho. Fora de foco, pausa o mouse-steering e
    // preserva apenas o esterçamento (deixando acelerador/freio soltarem normalmente ao perder o foco).
    internal static class BloqueioDirecaoForaDeFoco
    {
        static bool Bloquear() => !Sdk.ModoSeguro && !Application.isFocused;

        [HarmonyPatch(typeof(Il2Cpp.MepMobileControls), "PegaMouseMep")]
        static class PatchPegaMouseMep { static bool Prefix() => !Bloquear(); }

        [HarmonyPatch(typeof(Il2Cpp.MepMobileControls), "PegaMouseMep2")]
        static class PatchPegaMouseMep2 { static bool Prefix() => !Bloquear(); }

        struct EstadoVpp
        {
            public bool ativo;
            public float steer, input, ext;
        }

        static void SalvarVpp(Il2Cpp.VPStandardInputMep inst, out EstadoVpp estado)
        {
            if (!Bloquear() || inst == null || inst.WasCollected) { estado = default; return; }
            estado = new EstadoVpp { ativo = true, steer = inst.m_steerValue, input = inst.steerInput, ext = inst.externalSteer };
        }

        static void RestaurarVpp(Il2Cpp.VPStandardInputMep inst, EstadoVpp estado)
        {
            if (!estado.ativo || inst == null || inst.WasCollected) return;
            inst.m_steerValue = estado.steer;
            inst.steerInput = estado.input;
            inst.externalSteer = estado.ext;
        }

        [HarmonyPatch(typeof(Il2Cpp.VPStandardInputMep), nameof(Il2Cpp.VPStandardInputMep.UpdateVehicle))]
        static class PatchVppUpdate
        {
            static void Prefix(Il2Cpp.VPStandardInputMep __instance, out EstadoVpp __state) => SalvarVpp(__instance, out __state);
            static void Finalizer(Il2Cpp.VPStandardInputMep __instance, EstadoVpp __state) => RestaurarVpp(__instance, __state);
        }

        [HarmonyPatch(typeof(Il2Cpp.VPStandardInputMep), nameof(Il2Cpp.VPStandardInputMep.FixedUpdateVehicle))]
        static class PatchVppFixedUpdate
        {
            static void Prefix(Il2Cpp.VPStandardInputMep __instance, out EstadoVpp __state) => SalvarVpp(__instance, out __state);
            static void Finalizer(Il2Cpp.VPStandardInputMep __instance, EstadoVpp __state) => RestaurarVpp(__instance, __state);
        }

        struct EstadoMobile
        {
            public bool ativo;
            public float steer, inputVolante, inputVolanteTemp, xSetas, alvoMouse, rawVolante;
        }

        [HarmonyPatch(typeof(Il2Cpp.MepMobileControls), nameof(Il2Cpp.MepMobileControls.Update))]
        static class PatchMobileUpdate
        {
            static void Prefix(Il2Cpp.MepMobileControls __instance, out EstadoMobile __state)
            {
                if (!Bloquear() || __instance == null || __instance.WasCollected) { __state = default; return; }
                __state = new EstadoMobile
                {
                    ativo = true,
                    steer = __instance.m_steerValue,
                    inputVolante = Il2Cpp.MepMobileControls.inputVolante,
                    inputVolanteTemp = Il2Cpp.MepMobileControls.inputVolanteTemp,
                    xSetas = __instance.xVolanteSetasTemp,
                    alvoMouse = __instance.alvoMouse,
                    rawVolante = __instance.rawInputVolante,
                };
            }

            static void Finalizer(Il2Cpp.MepMobileControls __instance, EstadoMobile __state)
            {
                if (!__state.ativo || __instance == null || __instance.WasCollected) return;
                __instance.m_steerValue = __state.steer;
                Il2Cpp.MepMobileControls.inputVolante = __state.inputVolante;
                Il2Cpp.MepMobileControls.inputVolanteTemp = __state.inputVolanteTemp;
                __instance.xVolanteSetasTemp = __state.xSetas;
                __instance.alvoMouse = __state.alvoMouse;
                __instance.rawInputVolante = __state.rawVolante;
            }
        }
    }
}
