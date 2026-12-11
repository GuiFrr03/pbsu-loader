using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace PBSLoaderCommonInterface
{
    // Layout comum das telas de escolha (ônibus, pintura, mapa, linha, carga):
    // cabeçalho com etapas; coluna esquerda com busca, filtros por categoria e lista navegável por teclado;
    // prévia ao centro (3D, imagem ou ficha do pacote); coluna direita com metadados reais, opções
    // explicadas e a ação principal; faixa de status no rodapé.
    // Escolher um item define dropdown.value diretamente, mantendo 100% da lógica original do jogo.
    internal abstract class TelaSelecao : Tela
    {
        protected abstract string Titulo { get; }
        protected override bool TransicaoCheia => true;
        protected virtual bool AvancarTrocaDeTela => true;
        protected virtual string[] Fluxo => new[] { "Veículo", "Pintura", "Mapa", "Linha" };
        protected abstract int Passo { get; }
        protected abstract Dropdown Lista();
        protected abstract RawImage Previa();
        protected virtual InputField Filtro() => null;

        protected abstract Kit.Botao CriarVoltar(Transform pai);
        protected abstract Kit.Botao CriarSeta(Transform pai, int direcao);
        protected abstract Kit.Botao CriarAvancar(Transform pai);
        protected virtual void AcoesLista(Transform barra) { }
        protected virtual void Detalhes(Transform pai) { }
        protected virtual void Opcoes(Transform pai) { }
        protected virtual void Sobreposicoes() { }
        protected virtual string TextoStatus() => null;

        // Metadados e filtros opcionais por tela.
        protected virtual CategoriaItem[] CategoriasFiltro => Array.Empty<CategoriaItem>();
        protected virtual InfoSelecao Descrever(string bruto, int total) =>
            new()
            {
                Bruto = bruto,
                Categoria = !string.IsNullOrEmpty(bruto) && bruto.StartsWith("MOD ", StringComparison.OrdinalIgnoreCase)
                    ? CategoriaItem.Mod : CategoriaItem.Padrao,
                Nome = MetaSelecao.LimparNomeArquivo(bruto),
                Subtitulo = !string.IsNullOrEmpty(bruto) && bruto.StartsWith("MOD ", StringComparison.OrdinalIgnoreCase)
                    ? "MOD" : "PADRÃO",
                RotuloBadge = "SELECIONADO",
                M1Rotulo = "Categoria",
                M1Valor = !string.IsNullOrEmpty(bruto) && bruto.StartsWith("MOD ", StringComparison.OrdinalIgnoreCase)
                    ? "Mod" : "Padrão",
                M2Rotulo = "Opções",
                M2Valor = total > 0 ? total.ToString() : "—",
            };
        protected virtual void AoSelecionar(InfoSelecao info) { }
        protected virtual string NotaSemPrevia(InfoSelecao info) => "Prévia 3D indisponível para este item";

        const float M = 28, G = 16, Topo = 72 + 16, Base = Kit.AlturaRodape + 16;
        const float LarguraLista = 440, LarguraDetalhes = 420;

        RectTransform _conteudoLista, _areaPrevia, _previaRt, _previa3DRt;
        ScrollRect _scroll;
        RawImage _previa, _previa3D;
        CanvasGroup _grupoPrevia2D, _grupoFicha;
        Text _carregando3D, _fichaBadge, _fichaTitulo, _fichaResumo, _fichaNota;
        float _mistura3D;

        // Prévia 3D (ônibus girando): qual ônibus (.ini) e skin (arquivo; null = a padrão). null = só imagem.
        protected virtual (string ini, string skin) Alvo3D() => (null, null);

        Text _contagem, _tituloDet, _badgeDet, _m1Rot, _m1Val, _m2Rot, _m2Val, _resumoDet;
        Image _badgeFundo, _badgeBorda;
        GameObject _blocoM2, _divM, _blocoResumo, _barraFiltros;
        InputField _campoBusca;
        Kit.Botao _cta, _voltar;
        string _posicao = "--";

        readonly List<Kit.ItemLista> _itens = new();
        readonly List<InfoSelecao> _dados = new();
        readonly List<int> _visiveis = new();
        readonly Dictionary<CategoriaItem, (Kit.Botao chip, CategoriaItem cat)> _chipsFiltro = new();
        CategoriaItem _filtroCat = CategoriaItem.Todos;

        bool _rolarPendente;
        const int LinhasNaHora = 16;
        string _assinatura;
        int _selecionado = -1;
        float _proxChecagem;
        int _ultimoCliqueIdx = -1;
        float _ultimoCliqueEm = -10f;

        internal void ApertarVoltar() => _voltar?.btn.onClick.Invoke();

        protected override void Construir()
        {
            Kit.Atmosfera(raiz);

            var cab = Kit.Cabecalho(raiz, "Proton Bus", "Nova viagem", out _, out var acoes);
            _voltar = Navega(CriarVoltar(acoes));
            int i = cab.Find("Identidade").GetSiblingIndex();
            Kit.Espaco(cab, -1, -1, true).SetSiblingIndex(i + 1);
            Kit.Etapas(cab, Fluxo, Passo).SetSiblingIndex(i + 2);

            ColunaLista();
            ColunaDetalhes();
            Visor();
            Rodape();

            Sync(AtualizarLista);
            Sobreposicoes();
        }

        // ---------- colunas ----------

        RectTransform Coluna(string nome, float x0, float largura, bool daDireita)
        {
            var rt = Kit.Novo(nome, raiz);
            rt.anchorMin = new Vector2(daDireita ? 1 : 0, 0); rt.anchorMax = new Vector2(daDireita ? 1 : 0, 1);
            rt.pivot = new Vector2(daDireita ? 1 : 0, 0.5f);
            rt.offsetMin = new Vector2(daDireita ? -x0 - largura : x0, Base);
            rt.offsetMax = new Vector2(daDireita ? -x0 : x0 + largura, -Topo);
            return rt;
        }

        void ColunaLista()
        {
            var col = Coluna("Lista", M, LarguraLista, false);
            Kit.Fundo(col, Theme.Solido, Theme.Painel);
            var vl = Kit.Coluna(col, 10);
            Kit.Pad(vl, 18, 12, 18, 14);

            var cab = Kit.Novo("Titulo", col);
            Kit.Coluna(cab, 2);
            Kit.Tam(Kit.Trilha(cab, $"Etapa {Passo + 1} de {Fluxo.Length}", 12), -1, 16);
            Kit.Tam(Kit.Texto(cab, Titulo, 34, Theme.Texto, true), -1, 40);

            if (TemFiltro) Busca(col);

            if (CategoriasFiltro.Length > 1)
            {
                var fb = Kit.Novo("Filtros", col);
                var fl = Kit.Linha(fb, 6);
                fl.childForceExpandWidth = true;
                Kit.Tam(fb, -1, 32);
                _barraFiltros = fb.gameObject;
                foreach (var cat in CategoriasFiltro)
                {
                    var c = cat;
                    var ch = Kit.NovoChip(fb, NomeFiltro(c), () => DefinirFiltroCategoria(c), altura: 32);
                    Kit.Tam(ch.btn, -1, 32, 1);
                    ch.Selecionado(c == _filtroCat);
                    _chipsFiltro[c] = (ch, c);
                }
                _barraFiltros.SetActive(false);
            }

            var info = Kit.Novo("Info", col);
            Kit.Linha(info, 8);
            Kit.Tam(info, -1, 16);
            _contagem = Kit.Rotulo(info, "0 itens");
            Kit.Tam(_contagem, -1, 16, 1);

            _conteudoLista = Kit.Lista(col, out _scroll);

            var barra = Kit.Novo("Acoes", col);
            Kit.Coluna(barra, 6);
            barra.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            AcoesLista(barra);
            Sync(() =>
            {
                bool alguma = false;
                for (int k = 0; k < barra.childCount; k++)
                    if (barra.GetChild(k).gameObject.activeSelf) { alguma = true; break; }
                if (barra.gameObject.activeSelf != alguma) barra.gameObject.SetActive(alguma);
            });
        }

        static string NomeFiltro(CategoriaItem c) => c switch
        {
            CategoriaItem.Todos => "Todos",
            CategoriaItem.Extra => "Extra",
            CategoriaItem.Mod => "Mods",
            CategoriaItem.Padrao => "Padrão",
            _ => c.ToString(),
        };

        void ColunaDetalhes()
        {
            var col = Coluna("Detalhes", M, LarguraDetalhes, true);
            Kit.Fundo(col, Theme.Solido, Theme.Painel);
            var vl = Kit.Coluna(col, 12);
            Kit.Pad(vl, 20, 20, 20, 18);

            // Migalha + Selo de categoria lado a lado
            var topo = Kit.Novo("Topo", col);
            Kit.Linha(topo, 8, 0, TextAnchor.MiddleLeft);
            Kit.Tam(topo, -1, 20);
            Kit.Tam(Kit.Trilha(topo, "Selecionado", 12), -1, 16, 1);
            var seloRt = Kit.Selo(topo, "ITEM");
            _badgeFundo = seloRt.GetComponent<Image>();
            _badgeBorda = seloRt.Find("Contorno")?.GetComponent<Image>();
            _badgeDet = seloRt.Find("Texto")?.GetComponent<Text>();

            _tituloDet = Kit.Texto(col, "—", 24, Theme.Texto, true);
            _tituloDet.gameObject.name = "TituloEspelho";
            _tituloDet.horizontalOverflow = HorizontalWrapMode.Wrap;
            _tituloDet.verticalOverflow = VerticalWrapMode.Overflow;
            _tituloDet.lineSpacing = 1.02f;
            Kit.Divisoria(col);

            var grade = Kit.Novo("Metricas", col);
            Kit.Linha(grade, 14, 0, TextAnchor.UpperLeft);
            Kit.Tam(grade, -1, 52);
            (_m1Rot, _m1Val) = Metrica(grade, "Categoria", "--", larguraFixa: -1);
            _divM = Kit.DivisoriaV(grade, 44).gameObject;
            (_m2Rot, _m2Val) = Metrica(grade, "Estrutura", "--", larguraFixa: 112);
            _blocoM2 = _m2Val.transform.parent.gameObject;

            var res = Kit.Novo("Resumo", col);
            Kit.Fundo(res, Theme.Solido, Theme.Veu(0.04f));
            Kit.Contorno(res, Theme.Linha);
            var rcol = Kit.Coluna(res, 2);
            Kit.Pad(rcol, 12, 12, 8, 8);
            _resumoDet = Kit.Texto(res, "", 12, Theme.TextoDim);
            _resumoDet.horizontalOverflow = HorizontalWrapMode.Wrap;
            _resumoDet.verticalOverflow = VerticalWrapMode.Overflow;
            _blocoResumo = res.gameObject;
            _blocoResumo.SetActive(false);

            Detalhes(col);
            Opcoes(col);
            Kit.Espaco(col, -1, -1, true);

            _cta = CriarAvancar(col);
            if (AvancarTrocaDeTela) Navega(_cta);
            Kit.Tam(_cta.btn, -1, 52);
        }

        static (Text rotulo, Text valor) Metrica(Transform pai, string rotulo, string valor, float larguraFixa = -1)
        {
            var c = Kit.Novo("Metrica", pai);
            Kit.Coluna(c, 2);
            Kit.Tam(c, larguraFixa, 52, larguraFixa < 0 ? 1 : 0);
            var r = Kit.Texto(c, rotulo, 12, Theme.TextoMudo);
            r.horizontalOverflow = HorizontalWrapMode.Wrap;
            r.verticalOverflow = VerticalWrapMode.Overflow;
            Kit.Tam(r, -1, 18);
            var v = Kit.Texto(c, valor, 22, Theme.Texto, true);
            v.fontStyle = FontStyle.Bold;
            v.horizontalOverflow = HorizontalWrapMode.Wrap;
            v.verticalOverflow = VerticalWrapMode.Truncate;
            Kit.Tam(v, -1, 30);
            return (r, v);
        }

        void Visor()
        {
            var v = Kit.Novo("Visor", raiz);
            v.anchorMin = Vector2.zero; v.anchorMax = Vector2.one;
            v.offsetMin = new Vector2(M + LarguraLista + G, Base);
            v.offsetMax = new Vector2(-(M + LarguraDetalhes + G), -Topo);
            Kit.Visor(v, "Prévia", null);
            _areaPrevia = v;

            // Ficha central elegante para pacotes sem imagem/malha 3DS (ex.: ônibus Fase Extra .glb)
            var ficha = Kit.Ancorar(Kit.Novo("FichaCentral", v), new Vector2(0.5f, 0.5f), new Vector2(0, 14), new Vector2(460, 0));
            Kit.Fundo(ficha, Theme.Solido, Theme.Painel);
            Kit.Contorno(ficha, Theme.LinhaForte);
            Kit.FaixaTopo(ficha, Theme.Acento, 3);
            var fcol = Kit.Coluna(ficha, 10);
            Kit.Pad(fcol, 28, 28, 24, 24);
            ficha.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _grupoFicha = ficha.gameObject.AddComponent<CanvasGroup>();
            _grupoFicha.alpha = 0f;
            _grupoFicha.blocksRaycasts = false;

            _fichaBadge = Kit.Trilha(ficha, "FASE EXTRA", 12);
            Kit.Tam(_fichaBadge, -1, 16);
            _fichaTitulo = Kit.Texto(ficha, "—", 28, Theme.Texto, true);
            _fichaTitulo.horizontalOverflow = HorizontalWrapMode.Wrap;
            _fichaTitulo.verticalOverflow = VerticalWrapMode.Overflow;
            _fichaResumo = Kit.Texto(ficha, "", 14, Theme.TextoDim);
            _fichaResumo.horizontalOverflow = HorizontalWrapMode.Wrap;
            _fichaResumo.verticalOverflow = VerticalWrapMode.Overflow;
            Kit.Divisoria(ficha);
            _fichaNota = Kit.Texto(ficha, "", 12, Theme.TextoMudo);
            _fichaNota.horizontalOverflow = HorizontalWrapMode.Wrap;
            _fichaNota.verticalOverflow = VerticalWrapMode.Overflow;

            _previaRt = Kit.Ancorar(Kit.Novo("Imagem", v), new Vector2(0.5f, 0.5f), new Vector2(0, 18), new Vector2(100, 100));
            _previa = _previaRt.gameObject.AddComponent<RawImage>();
            _previa.raycastTarget = false;
            _grupoPrevia2D = _previaRt.gameObject.AddComponent<CanvasGroup>();
            Kit.Contorno(_previaRt, Theme.TextoDim);

            _previa3DRt = Kit.Novo("Previa3D", v);
            _previa3DRt.anchorMin = Vector2.zero; _previa3DRt.anchorMax = Vector2.one;
            _previa3DRt.offsetMin = new Vector2(0, 64); _previa3DRt.offsetMax = new Vector2(0, -36);
            _previa3D = _previa3DRt.gameObject.AddComponent<RawImage>();
            _previa3D.raycastTarget = false;
            _previa3D.enabled = false;
            _carregando3D = Kit.Texto(v, Theme.Rotular("Carregando modelo"), 13, Theme.TextoMudo, true, TextAnchor.MiddleCenter);
            Kit.Encher(_carregando3D.rectTransform);
            _carregando3D.gameObject.SetActive(false);
            Sync(AtualizarPrevia);

            var nav = Kit.Ancorar(Kit.Novo("Navegacao", v), new Vector2(0.5f, 0), new Vector2(0, 20), new Vector2(0, 40));
            Kit.Linha(nav, 14, 0, TextAnchor.MiddleCenter);
            nav.gameObject.AddComponent<ContentSizeFitter>().horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            CriarSeta(nav, -1);
            var pos = Kit.Texto(nav, "--", 16, Theme.Texto, true, TextAnchor.MiddleCenter);
            Kit.Tam(pos, 96, 40);
            CriarSeta(nav, 1);
            Sync(() => { if (pos.text != _posicao) pos.text = _posicao; });
        }

        void Rodape()
        {
            Kit.Rodape(raiz, () =>
            {
                var extra = TextoStatus();
                const string atalhos = "↑/↓ navegar  ·  Enter ou duplo clique para avançar";
                return "Seleção de " + Titulo
                    + (string.IsNullOrWhiteSpace(extra) ? "" : "  ·  " + Orig.Limpo(extra))
                    + "  ·  " + atalhos;
            });
        }

        bool TemFiltro { get { try { return Filtro() != null; } catch { return false; } } }

        void Busca(Transform pai)
        {
            var linha = Kit.Novo("BuscaLinha", pai);
            Kit.Linha(linha, 6);
            Kit.Tam(linha, -1, 40);

            _campoBusca = Kit.Campo(linha, "Buscar...", s =>
            {
                var orig = Filtro();
                if (orig != null && orig.text != s) orig.text = s;
            }, s => Filtro()?.onEndEdit.Invoke(s));
            Kit.Tam(_campoBusca, -1, 40, 1);

            var limpar = Kit.NovoBotao(linha, null, Ico.Fechar, Estilo.Icone, () =>
            {
                _campoBusca.text = "";
                var orig = Filtro();
                if (orig != null) orig.text = "";
            }, 40);
            limpar.visual.dica = Kit.Dica(limpar.go.GetComponent<RectTransform>(), "Limpar busca");

            Sync(() =>
            {
                var orig = Filtro();
                if (orig == null) return;
                var ph = orig.placeholder != null ? orig.placeholder.TryCast<Text>() : null;
                var nosso = _campoBusca.placeholder.TryCast<Text>();
                if (ph != null && nosso != null)
                {
                    var s = ph.text;
                    int corte = s.IndexOf('(');
                    if (corte > 0) s = s.Substring(0, corte).Trim();
                    if (nosso.text != s) nosso.text = s;
                }
                if (!_campoBusca.isFocused && _campoBusca.text != orig.text) _campoBusca.text = orig.text;
                bool temTexto = !string.IsNullOrEmpty(_campoBusca.text);
                limpar.Visivel(temTexto);
            });
        }

        void AtualizarPrevia()
        {
            AtualizarPrevia3D(out bool pronto3D, out bool carregando3D);
            var o = Previa();
            var tex = o != null ? o.texture : null;
            if (_previa.texture != tex) _previa.texture = tex;
            _previa.enabled = tex != null;

            bool semPreviaVisual = tex == null && !pronto3D && !carregando3D && _dados.Count > 0;
            if (_grupoFicha != null)
                _grupoFicha.alpha = Mathf.MoveTowards(_grupoFicha.alpha, semPreviaVisual ? 1f : 0f, Anim.Dt * 6f);

            if (tex == null) { _grupoPrevia2D.alpha = 0f; return; }
            var area = _areaPrevia.rect.size - new Vector2(96, 140);
            if (area.x <= 0 || area.y <= 0) return;
            float ar = tex.height > 0 ? tex.width / (float)tex.height : 2f;
            var tam = area.x / ar <= area.y ? new Vector2(area.x, area.x / ar) : new Vector2(area.y * ar, area.y);
            if ((_previaRt.sizeDelta - tam).sqrMagnitude > 1f) _previaRt.sizeDelta = tam;
        }

        void AtualizarPrevia3D(out bool pronto, out bool carregando)
        {
            (string ini, string skin) alvo;
            try { alvo = Alvo3D(); } catch { alvo = (null, null); }
            if (alvo.ini != null) Garagem.Previa3D.Pedir(alvo.ini, alvo.skin, _previa3DRt);
            pronto = alvo.ini != null && Garagem.Previa3D.Pronto(alvo.ini) && Garagem.Previa3D.Saida != null;
            carregando = Garagem.Previa3D.Carregando(alvo.ini) && (Garagem.Previa3D.Pref == null || Garagem.Previa3D.Pref.Value);
            float ac = carregando && !pronto ? 0.35f + 0.35f * Mathf.Sin(Time.unscaledTime * 4f) : 0f;
            if (_carregando3D.gameObject.activeSelf != (ac > 0f)) _carregando3D.gameObject.SetActive(ac > 0f);
            if (ac > 0f) _carregando3D.color = new Color(Theme.TextoMudo.r, Theme.TextoMudo.g, Theme.TextoMudo.b, ac + 0.3f);
            _mistura3D = Mathf.MoveTowards(_mistura3D, pronto ? 1f : 0f, Anim.Dt / (pronto ? 0.45f : 0.2f));
            float e = Anim.Expo(_mistura3D);
            bool mostra = _mistura3D > 0.001f;
            if (_previa3D.enabled != mostra) _previa3D.enabled = mostra;
            if (mostra)
            {
                if (_previa3D.texture != Garagem.Previa3D.Saida) _previa3D.texture = Garagem.Previa3D.Saida;
                _previa3D.color = new Color(1, 1, 1, e);
                float tp = (Time.unscaledTime - Garagem.Previa3D.SkinTrocadaEm) / 0.4f;
                float pulso = tp >= 0f && tp < 1f ? Mathf.Sin(tp * Mathf.PI) * (1f - tp) : 0f;
                _previa3DRt.localScale = Vector3.one * (Mathf.Lerp(0.94f, 1f, e) + 0.025f * pulso);
            }
            _grupoPrevia2D.alpha = carregando || pronto ? 0f : 1f - e;
        }

        void AtualizarLista()
        {
            var dd = Lista();
            if (dd == null) return;
            if (_itens.Count < _dados.Count)
            {
                Completar(Anim.Cobrindo ? 20f : 3f, null);
                _selecionado = -1;
            }
            else if (_rolarPendente)
            {
                _rolarPendente = false;
                GarantirVisivel(dd.value);
            }

            if (Time.unscaledTime >= _proxChecagem)
            {
                _proxChecagem = Time.unscaledTime + 0.25f;
                var ops = dd.options;
                int n = ops.Count;
                string ass = n + "|" + (n > 0 ? ops[0].text + "|" + ops[n - 1].text : "");
                if (ass != _assinatura)
                {
                    _assinatura = ass;
                    Reconstruir(dd);
                }
            }

            if (dd.value != _selecionado)
            {
                _selecionado = dd.value;
                for (int i = 0; i < _itens.Count; i++) _itens[i].Selecionado(i == _selecionado);
                AtualizarDetalhes(dd);
            }

            int totalVisiveis = _visiveis.Count > 0 ? _visiveis.Count : _dados.Count;
            if (totalVisiveis > 0 && dd.value >= 0)
            {
                int posVis = _visiveis.IndexOf(dd.value);
                var s = posVis >= 0 ? $"{posVis + 1:00} / {totalVisiveis:00}" : $"{dd.value + 1:00} / {_dados.Count:00}";
                if (_posicao != s) _posicao = s;
            }
            else _posicao = "--";

            AtualizarTeclado(dd);
        }

        void AtualizarDetalhes(Dropdown dd)
        {
            if (dd.value < 0 || dd.value >= _dados.Count) return;
            var info = _dados[dd.value];
            AoSelecionar(info);

            var tit = info.Nome.ToUpperInvariant();
            if (_tituloDet.text != tit) _tituloDet.text = tit;
            if (_badgeDet != null && _badgeDet.text != info.RotuloBadge)
            {
                _badgeDet.text = info.RotuloBadge;
                var srt = _badgeDet.transform.parent.GetComponent<RectTransform>();
                Kit.Tam(srt, Mathf.Max(48, info.RotuloBadge.Length * 7 + 18), 20);
                var cor = info.Categoria == CategoriaItem.Extra ? (Color?)Theme.Acento : null;
                if (_badgeFundo != null) _badgeFundo.color = cor.HasValue ? Theme.Tingir(Theme.Cartao, cor.Value, 0.26f) : Theme.Cartao;
                if (_badgeBorda != null) _badgeBorda.color = cor.HasValue ? Theme.Tingir(Theme.LinhaForte, cor.Value, 0.7f) : Theme.LinhaForte;
                _badgeDet.color = cor.HasValue ? Color.white : Theme.TextoDim;
            }

            if (_m1Rot.text != (info.M1Rotulo ?? "Tipo")) _m1Rot.text = info.M1Rotulo ?? "Tipo";
            if (_m1Val.text != (info.M1Valor ?? "—")) _m1Val.text = info.M1Valor ?? "—";

            bool temM2 = !string.IsNullOrEmpty(info.M2Valor);
            if (_blocoM2.activeSelf != temM2) { _blocoM2.SetActive(temM2); _divM.SetActive(temM2); }
            if (temM2)
            {
                if (_m2Rot.text != (info.M2Rotulo ?? "")) _m2Rot.text = info.M2Rotulo ?? "";
                if (_m2Val.text != info.M2Valor) _m2Val.text = info.M2Valor;
            }

            bool temResumo = !string.IsNullOrWhiteSpace(info.Resumo);
            if (_blocoResumo.activeSelf != temResumo) _blocoResumo.SetActive(temResumo);
            if (temResumo && _resumoDet.text != info.Resumo) _resumoDet.text = info.Resumo;

            // Atualiza a ficha central caso este item não tenha prévia visual
            if (_fichaBadge != null)
            {
                _fichaBadge.text = Theme.Rotular(info.RotuloBadge);
                _fichaTitulo.text = info.Nome;
                _fichaResumo.text = !string.IsNullOrEmpty(info.Resumo)
                    ? info.Resumo
                    : $"{info.M1Rotulo}: {info.M1Valor}" + (temM2 ? $"  ·  {info.M2Rotulo}: {info.M2Valor}" : "");
                _fichaResumo.gameObject.SetActive(!string.IsNullOrWhiteSpace(_fichaResumo.text));
                _fichaNota.text = NotaSemPrevia(info);
            }
        }

        void Reconstruir(Dropdown dd)
        {
            var ops = dd.options;
            _dados.Clear();
            var contCat = new Dictionary<CategoriaItem, int>();
            for (int i = 0; i < ops.Count; i++)
            {
                var info = Descrever(ops[i].text, ops.Count);
                _dados.Add(info);
                contCat[info.Categoria] = (contCat.TryGetValue(info.Categoria, out var c) ? c : 0) + 1;
            }

            // Atualiza chips de filtro (mostra apenas categorias existentes quando há >1 categoria distinta)
            if (_barraFiltros != null)
            {
                int distintas = 0;
                foreach (var kv in contCat) if (kv.Value > 0) distintas++;
                bool mostrar = distintas >= 2;
                if (_barraFiltros.activeSelf != mostrar) _barraFiltros.SetActive(mostrar);
                if (!mostrar) _filtroCat = CategoriaItem.Todos;
                else
                {
                    foreach (var kv in _chipsFiltro)
                    {
                        if (kv.Key == CategoriaItem.Todos) { kv.Value.chip.Visivel(true); continue; }
                        bool tem = contCat.TryGetValue(kv.Key, out var q) && q > 0;
                        kv.Value.chip.Visivel(tem);
                        if (!tem && _filtroCat == kv.Key) _filtroCat = CategoriaItem.Todos;
                    }
                }
            }

            var gos = new List<GameObject>();
            for (int i = 0; i < _itens.Count; i++)
            {
                bool existe = i < _dados.Count;
                if (!existe) _itens[i].b.Visivel(false);
                else Preencher(_itens[i], i);
            }
            Completar(0f, gos);
            AplicarFiltroCategoria(dd, rolar: true);
            Anim.QuandoRevelar(() => Anim.EntrarLinhas(gos, AtrasoLinhas));
        }

        void DefinirFiltroCategoria(CategoriaItem cat)
        {
            if (_filtroCat == cat) cat = CategoriaItem.Todos;
            _filtroCat = cat;
            AplicarFiltroCategoria(Lista(), rolar: true);
        }

        void AplicarFiltroCategoria(Dropdown dd, bool rolar)
        {
            _visiveis.Clear();
            foreach (var kv in _chipsFiltro) kv.Value.chip.Selecionado(kv.Key == _filtroCat);

            int ordem = 0;
            for (int i = 0; i < _dados.Count; i++)
            {
                bool passa = _filtroCat == CategoriaItem.Todos || _dados[i].Categoria == _filtroCat;
                if (passa) _visiveis.Add(i);
                if (i < _itens.Count)
                {
                    _itens[i].b.Visivel(passa);
                    if (passa)
                    {
                        var num = (++ordem).ToString("00");
                        if (_itens[i].indice.text != num) _itens[i].indice.text = num;
                    }
                }
            }

            var txt = _filtroCat == CategoriaItem.Todos
                ? Theme.Rotular(_dados.Count == 1 ? "1 item" : _dados.Count + " itens")
                : Theme.Rotular($"{_visiveis.Count} de {_dados.Count} itens");
            if (_contagem.text != txt) _contagem.text = txt;

            // Se o item selecionado ficou oculto pelo filtro, pula para o primeiro item visível.
            if (dd != null && _visiveis.Count > 0 && !_visiveis.Contains(dd.value))
                dd.value = _visiveis[0];

            if (rolar && dd != null) _rolarPendente = true;
        }

        void Completar(float orcamentoMs, List<GameObject> gos)
        {
            var ini = System.Diagnostics.Stopwatch.GetTimestamp();
            double porMs = System.Diagnostics.Stopwatch.Frequency / 1000.0;
            while (_itens.Count < _dados.Count)
            {
                bool naHora = _itens.Count < LinhasNaHora;
                if (!naHora && (System.Diagnostics.Stopwatch.GetTimestamp() - ini) / porMs >= orcamentoMs) break;
                int idx = _itens.Count;
                var info = _dados[idx];
                bool passa = _filtroCat == CategoriaItem.Todos || info.Categoria == _filtroCat;
                var it = Kit.NovoItemLista(_conteudoLista, idx + 1, MetaSelecao.Cortar(info.Nome, 30), info.Subtitulo, () =>
                {
                    var d = Lista();
                    if (d == null) return;
                    float agora = Time.unscaledTime;
                    bool duploClique = _ultimoCliqueIdx == idx && (agora - _ultimoCliqueEm) < 0.38f;
                    _ultimoCliqueIdx = idx;
                    _ultimoCliqueEm = agora;
                    if (d.value != idx) d.value = idx;
                    else if (duploClique) _cta?.btn.onClick.Invoke();
                });
                it.b.Visivel(passa);
                _itens.Add(it);
                if (passa && gos != null && gos.Count < LinhasNaHora) gos.Add(it.b.go);
            }
        }

        void Preencher(Kit.ItemLista it, int i)
        {
            var num = (i + 1).ToString("00");
            var info = _dados[i];
            var nomeCurto = MetaSelecao.Cortar(info.Nome, 30);
            if (it.indice.text != num) it.indice.text = num;
            if (it.nome.text != nomeCurto) it.nome.text = nomeCurto;
            if (it.meta.text != info.Subtitulo) it.meta.text = info.Subtitulo;
        }

        void GarantirVisivel(int ddIdx)
        {
            if (_scroll == null || _visiveis.Count <= 1) return;
            int pos = _visiveis.IndexOf(ddIdx);
            if (pos < 0) return;
            _scroll.verticalNormalizedPosition = Mathf.Clamp01(1f - pos / (float)(_visiveis.Count - 1));
        }

        void AtualizarTeclado(Dropdown dd)
        {
            if (Inspecao.Ativa || Anim.Cobrindo || Telas.Ocupando) return;

            // Modal aberto: Esc fecha; bloqueia atalhos da lista por trás.
            for (int i = 0; i < raiz.childCount; i++)
            {
                var f = raiz.GetChild(i);
                if (f.name == "Modal" && f.gameObject.activeSelf)
                {
                    if (Input.GetKeyDown(KeyCode.Escape))
                        f.Find("Janela/Cabecalho/Botao")?.GetComponent<Button>()?.onClick.Invoke();
                    return;
                }
            }

            if (Input.GetKeyDown(KeyCode.Escape)) { ApertarVoltar(); return; }

            if (_visiveis.Count > 0)
            {
                int delta = 0;
                if (Input.GetKeyDown(KeyCode.DownArrow)) delta = 1;
                else if (Input.GetKeyDown(KeyCode.UpArrow)) delta = -1;
                else if (Input.GetKeyDown(KeyCode.PageDown)) delta = 6;
                else if (Input.GetKeyDown(KeyCode.PageUp)) delta = -6;
                if (delta != 0)
                {
                    int pos = _visiveis.IndexOf(dd.value);
                    if (pos < 0) pos = 0;
                    int prox = Mathf.Clamp(pos + delta, 0, _visiveis.Count - 1);
                    dd.value = _visiveis[prox];
                    GarantirVisivel(dd.value);
                    return;
                }
            }

            if ((Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) && _cta != null && _cta.go.activeInHierarchy)
                _cta.btn.onClick.Invoke();
        }

        // ---------- utilidades para as telas ----------

        protected Kit.Botao Icone(Transform pai, Func<Transform> alvo, string icone, string dica, Action direto = null)
        {
            var b = BotaoF(pai, alvo, icone, Estilo.Icone, null, null, null, direto, altura: 40);
            b.visual.dica = Kit.Dica(b.go.GetComponent<RectTransform>(), dica);
            return b;
        }

        // Chip rotulado para a barra de ferramentas da lista (sem depender só de ícone misterioso).
        protected Kit.Botao AcaoCompacta(Transform pai, Func<Transform> alvo, string icone, string rotulo,
            Estilo estilo = Estilo.Secundario, Action direto = null)
        {
            var b = Kit.NovoChip(pai, rotulo, () =>
            {
                var o = alvo?.Invoke();
                if (o != null) Orig.Clicar(o);
                else direto?.Invoke();
            }, icone, 34, estilo);
            Kit.Tam(b.btn, -1, 34, 1);
            Sync(() =>
            {
                var o = alvo?.Invoke();
                bool vis = o != null ? Orig.Ativo(o, null) : direto != null;
                b.Visivel(vis);
                if (vis && o != null)
                {
                    var bt = o.GetComponent<Button>();
                    if (bt != null) b.Interagivel(bt.interactable);
                }
            });
            return b;
        }

        protected void Link(Transform pai, Func<Transform> alvo, Func<Transform> texto)
        {
            var link = BotaoF(pai, alvo, Ico.Link, Estilo.Secundario, "Site do autor", texto, altura: 40, tamFonte: 12);
            link.maiusculas = false;
            link.rotulo.fontStyle = FontStyle.Normal;
            VisivelF(link.go, texto);
        }
    }

    // ---------------- telas por caminho (dump conhecido) ----------------

    // Seleção de ônibus (LOAD1_cenaEscolhaOnibus).
    internal sealed class TelaOnibus : TelaSelecao
    {
        protected override string NomeCanvas => "Canvas CENA ONIBUS";
        protected override string Titulo => "Veículo";
        protected override int Passo => 0;
        protected override Dropdown Lista() => O("Dropdown")?.GetComponent<Dropdown>();
        protected override RawImage Previa() => O("img Bus")?.GetComponent<RawImage>();
        protected override InputField Filtro() => O("campoBusca")?.GetComponent<InputField>();

        static readonly CategoriaItem[] Cats = { CategoriaItem.Todos, CategoriaItem.Extra, CategoriaItem.Mod, CategoriaItem.Padrao };
        protected override CategoriaItem[] CategoriasFiltro => Cats;
        protected override InfoSelecao Descrever(string bruto, int total) => MetaSelecao.Onibus(bruto);
        protected override void AoSelecionar(InfoSelecao info) => MetaSelecao.UltimoOnibusNome = info.Nome;

        protected override string NotaSemPrevia(InfoSelecao info) =>
            info.EhExtra
                ? "Pacote Fase Extra (.glb) — modelo 3D renderizado ao entrar na viagem"
                : "Prévia 3D disponível apenas para veículos mod compatíveis";

        protected override (string ini, string skin) Alvo3D()
        {
            var dd = Lista();
            if (dd == null || dd.value < 0 || dd.value >= dd.options.Count) return (null, null);
            var ini = Garagem.Previa3D.IniDoItem(dd.options[dd.value].text);
            if (ini != null) Garagem.Previa3D.UltimoOnibus = ini;
            return (ini, null);
        }
        protected override string TextoStatus() => Orig.Texto(O("botoes CONFIGS/txtPasta"));
        protected override string[] Cobertos => new[]
        {
            "Image", "btOtimizarMod", "btInstalarMod", "btDesinstalaMod", "campoBusca", "Dropdown", "btNext", "img Bus",
            "btVolta", "btAvanca", "btAtualizaListaDaPasta", "btAjuda", "btVoltar", "link site autor",
            "tgUsarCambioManual", "aviso mods pesados", "btMostraHideConfigs", "botoes CONFIGS",
        };

        protected override Kit.Botao CriarVoltar(Transform pai) => Botao(pai, "btVoltar", Ico.Voltar, Estilo.Secundario, "Voltar", null, altura: 40);
        protected override Kit.Botao CriarSeta(Transform pai, int d) =>
            Botao(pai, d < 0 ? "btVolta" : "btAvanca", d < 0 ? Ico.SetaEsq : Ico.SetaDir, Estilo.Icone, null, null, altura: 40);
        protected override Kit.Botao CriarAvancar(Transform pai) =>
            Botao(pai, "btNext", Ico.Avancar, Estilo.Primario, "Escolher pintura", null, altura: 52);

        protected override void AcoesLista(Transform barra)
        {
            var ferramentas = Kit.Novo("Ferramentas", barra);
            var fl = Kit.Linha(ferramentas, 6);
            fl.childForceExpandWidth = true;
            Kit.Tam(ferramentas, -1, 34);

            AcaoCompacta(ferramentas, P("btAtualizaListaDaPasta"), Ico.Atualizar, "Atualizar");
            AcaoCompacta(ferramentas, P("btInstalarMod"), Ico.Adicionar, "Instalar");
            AcaoCompacta(ferramentas, P("btOtimizarMod"), Ico.Ferramenta, "Otimizar");
            AcaoCompacta(ferramentas, P("btDesinstalaMod"), Ico.Excluir, "Remover", Estilo.Perigo);

            var baixar = Botao(barra, "btAjuda", Ico.Download, Estilo.Secundario, "Baixar mais veículos", null, altura: 36);
            Kit.Tam(baixar.btn, -1, 36);
        }

        protected override void Detalhes(Transform pai)
        {
            Link(pai, P("link site autor"), P("link site autor"));
        }

        protected override void Opcoes(Transform pai)
        {
            const string P_ = "botoes CONFIGS/";

            // Transmissão em segmento direto na coluna da direita (Automático | Manual)
            var bloco = Kit.Novo("Transmissao", pai);
            Kit.Coluna(bloco, 6);
            Kit.Tam(Kit.Rotulo(bloco, "Transmissão e partida"), -1, 16);

            var seg = Kit.Novo("Cambio", bloco);
            var sl = Kit.Linha(seg, 6);
            sl.childForceExpandWidth = true;
            Kit.Tam(seg, -1, 38);

            var bAuto = Kit.NovoBotao(seg, "Automático", null, Estilo.Secundario, () =>
            {
                var tg = O("tgUsarCambioManual")?.GetComponent<Toggle>();
                if (tg != null && tg.interactable) tg.isOn = false;
            }, 38, 13, TextAnchor.MiddleCenter);
            Kit.Tam(bAuto.btn, -1, 38, 1);

            var bMan = Kit.NovoBotao(seg, "Manual", null, Estilo.Secundario, () =>
            {
                var tg = O("tgUsarCambioManual")?.GetComponent<Toggle>();
                if (tg != null && tg.interactable) tg.isOn = true;
            }, 38, 13, TextAnchor.MiddleCenter);
            Kit.Tam(bMan.btn, -1, 38, 1);

            Sync(() =>
            {
                var tg = O("tgUsarCambioManual")?.GetComponent<Toggle>();
                bool vis = tg != null && tg.gameObject.activeSelf;
                if (seg.gameObject.activeSelf != vis) seg.gameObject.SetActive(vis);
                if (!vis) return;
                bAuto.Selecionado(!tg.isOn);
                bMan.Selecionado(tg.isOn);
                bAuto.Interagivel(tg.interactable);
                bMan.Interagivel(tg.interactable);
            });

            // Preferências essenciais de partida direto no painel (sem esconder atrás de modal)
            Chave(bloco, P_ + "tgUsarEmbreagem", "botoes CONFIGS", moldura: true, rotuloFixo: "Pedal de embreagem");
            Chave(bloco, P_ + "tgStartOn", "botoes CONFIGS", moldura: true, rotuloFixo: "Iniciar com motor ligado");
            Chave(bloco, P_ + "tgFreioDeMao", "botoes CONFIGS", moldura: true, rotuloFixo: "Freio de estacionamento acionado");

            var bt = Botao(pai, "btMostraHideConfigs", Ico.Config, Estilo.Secundario, "Opções avançadas do veículo", null, altura: 40);
            Kit.Tam(bt.btn, -1, 40);
        }

        // Modal organizado por propósito, com explicação clara abaixo de cada ajuste.
        protected override void Sobreposicoes()
        {
            const string P_ = "botoes CONFIGS/";
            var card = Kit.Modal(raiz, 680, out var modal);
            Visivel(modal, "botoes CONFIGS");

            var cab = Kit.Novo("Cabecalho", card);
            Kit.Linha(cab, 12);
            Kit.Tam(cab, -1, 40);
            Kit.Tam(Kit.Texto(cab, "Opções avançadas do veículo", 22, Theme.Texto, true), -1, 40, 1);
            var fechar = Botao(cab, P_ + "btFecharTela", Ico.Fechar, Estilo.Icone, null, null, altura: 36);
            modal.AddComponent<Button>().onClick.AddListener((UnityEngine.Events.UnityAction)(System.Action)(() => fechar.btn.onClick.Invoke()));
            Kit.Divisoria(card);

            var col = Kit.Lista(card, out _, 10);
            var listaLe = Kit.Tam(col.parent.parent, -1, 40);
            Sync(() =>
            {
                float h = Mathf.Clamp(col.rect.height, 40f, 480f);
                if (Mathf.Abs(listaLe.preferredHeight - h) > 0.5f) listaLe.preferredHeight = listaLe.minHeight = h;
            });

            var ate = P("botoes CONFIGS");

            void Secao(string titulo, bool espacoAntes, Func<Kit.Chave[]> criarItens)
            {
                var sp = espacoAntes ? Kit.Espaco(col, 4).gameObject : null;
                var rot = Kit.Rotulo(col, titulo);
                Kit.Tam(rot, -1, 18);
                var chaves = criarItens();
                Sync(() =>
                {
                    bool vis = false;
                    foreach (var ch in chaves) if (ch.go.activeSelf) { vis = true; break; }
                    if (rot.gameObject.activeSelf != vis) rot.gameObject.SetActive(vis);
                    if (sp != null && sp.activeSelf != vis) sp.SetActive(vis);
                });
            }

            Secao("Desempenho e gráficos", false, () => new[]
            {
                ChaveExplicadaF(col, P(P_ + "tgUsarVersaoLite"), "Modo Lite",
                    "Desativa animações internas, janelas e passageiros do ônibus para poupar RAM e ganhar FPS.",
                    "DESEMPENHO", Theme.ImpactoLeve, ate),
                ChaveExplicadaF(col, P(P_ + "tgShadersLeves"), "Shaders leves",
                    "Substitui materiais complexos do veículo por versões mais simples e rápidas.",
                    "DESEMPENHO", Theme.ImpactoLeve, ate),
                ChaveExplicadaF(col, P(P_ + "tgLimitarMetalico"), "Limitar reflexos metálicos",
                    "Reduz o brilho metálico exagerado na lataria em placas de vídeo mais simples.",
                    null, null, ate),
            });

            Secao("Simulação e visual do mod", true, () => new[]
            {
                ChaveExplicadaF(col, P(P_ + "tgUsarCobrador"), "Exibir cobrador",
                    "Mostra o cobrador na catraca dentro do ônibus (quando o mod possui o modelo).",
                    null, null, ate),
                ChaveExplicadaF(col, P(P_ + "tgUsarPlacas"), "Placas personalizadas",
                    "Exibe as placas configuradas pelo mod ou pela pintura.",
                    null, null, ate),
            });

            Secao("Depuração", true, () => new[]
            {
                ChaveExplicadaF(col, P(P_ + "tgCarregarConsoleDebug"), "Console de depuração do mod",
                    "Abre uma janela técnica de diagnóstico durante o carregamento para criadores de mods.",
                    "AVANÇADO", Theme.Dado, ate),
            });
        }
    }

    // Seleção de pintura (LOAD2_cenaEscolhaSkinMod).
    internal sealed class TelaPintura : TelaSelecao
    {
        protected override string NomeCanvas => "Canvas CENA SKIN PASTA";
        protected override string Titulo => "Pintura";
        protected override int Passo => 1;
        protected override Dropdown Lista() => O("Dropdown")?.GetComponent<Dropdown>();
        protected override RawImage Previa() => O("img skin fundo")?.GetComponent<RawImage>();
        protected override string TextoStatus() => Orig.Texto(O("txtPasta"));
        protected override InfoSelecao Descrever(string bruto, int total) => MetaSelecao.Pintura(bruto, total);
        protected override string NotaSemPrevia(InfoSelecao info) => "Pintura aplicada diretamente no veículo durante a viagem";

        protected override string[] Cobertos => new[]
        {
            "Image", "Dropdown", "Button", "img skin fundo", "btAvanca", "btVolta", "btAtualizaListaDaPasta",
            "txtPasta", "btVoltar", "btAjuda", "txtAnuncio",
        };

        protected override Kit.Botao CriarVoltar(Transform pai) => Botao(pai, "btVoltar", Ico.Voltar, Estilo.Secundario, "Voltar", null, altura: 40);
        protected override Kit.Botao CriarSeta(Transform pai, int d) =>
            Botao(pai, d < 0 ? "btVolta" : "btAvanca", d < 0 ? Ico.SetaEsq : Ico.SetaDir, Estilo.Icone, null, null, altura: 40);
        protected override Kit.Botao CriarAvancar(Transform pai) =>
            Botao(pai, "Button", Ico.Avancar, Estilo.Primario, "Escolher o mapa", null, altura: 52);

        Il2Cpp.cenaEscolhaSkinPastaMod _ctrl;

        protected override (string ini, string skin) Alvo3D()
        {
            if (_ctrl == null || _ctrl.WasCollected) _ctrl = UnityEngine.Object.FindObjectOfType<Il2Cpp.cenaEscolhaSkinPastaMod>();
            string ini = Garagem.Previa3D.UltimoOnibus;
            if (_ctrl != null)
            {
                var bf = _ctrl.busFile;
                if (!string.IsNullOrEmpty(bf))
                {
                    var c = Garagem.Previa3D.IniDoArquivo(bf);
                    if (c != null) ini = c;
                }
            }
            if (ini == null) return (null, null);
            var dd = Lista();
            string skin = null;
            if (dd != null && dd.value >= 0 && dd.value < dd.options.Count && _ctrl != null)
            {
                var pasta = _ctrl.pastaDaSkinNoAparelho;
                string Arq(int i)
                {
                    if (string.IsNullOrEmpty(pasta) || i < 0 || i >= dd.options.Count) return null;
                    var nome = dd.options[i].text;
                    if (string.IsNullOrEmpty(nome)) return null;
                    var c = System.IO.Path.Combine(pasta, nome);
                    return System.IO.File.Exists(c) ? c : null;
                }
                skin = Arq(dd.value);
                Garagem.Previa3D.PreCarregarSkin(Arq(dd.value + 1));
                Garagem.Previa3D.PreCarregarSkin(Arq(dd.value - 1));
            }
            return (ini, skin);
        }

        protected override void AcoesLista(Transform barra) =>
            AcaoCompacta(barra, P("btAtualizaListaDaPasta"), Ico.Atualizar, "Atualizar lista");
    }

    // ---------------- telas pelo controlador da cena ----------------

    internal abstract class TelaControlada<T> : TelaSelecao where T : MonoBehaviour
    {
        protected T ctrl;
        protected abstract Dropdown ListaDe(T c);
        protected abstract RawImage PreviaDe(T c);
        protected abstract string MetodoAvancar { get; }
        protected abstract string RotuloAvancar { get; }
        protected abstract void Avancar(T c);

        protected bool Vivo => ctrl != null && !ctrl.WasCollected;
        static float _proximaBusca;

        protected override Transform AcharRaiz()
        {
            if (Orig.SegundosDesdeCena > 30f && Time.unscaledTime < _proximaBusca) return null;
            _proximaBusca = Time.unscaledTime + 10f;
            var c = UnityEngine.Object.FindObjectOfType<T>();
            if (c == null) return null;
            var dd = ListaDe(c);
            var cv = dd != null ? dd.GetComponentInParent<Canvas>() : null;
            if (cv == null) return null;
            ctrl = c;
            return cv.rootCanvas.transform;
        }

        protected override Dropdown Lista() => Vivo ? ListaDe(ctrl) : null;
        protected override RawImage Previa() => Vivo ? PreviaDe(ctrl) : null;

        protected Kit.Botao Metodo(Transform pai, string metodo, int? arg, Action direto, string icone, Estilo estilo,
            string rotuloPadrao, bool espelharRotulo = true, float altura = 40, int tamFonte = 12) =>
            BotaoF(pai, Chama(metodo, arg), icone, estilo, rotuloPadrao, espelharRotulo ? Chama(metodo, arg) : null,
                null, () => { if (Vivo) direto(); }, altura, tamFonte);

        protected override Kit.Botao CriarVoltar(Transform pai) =>
            Metodo(pai, "clicouVoltar", null, () => Invocar("clicouVoltar"), Ico.Voltar, Estilo.Secundario, "Voltar", false, 40);

        protected override Kit.Botao CriarSeta(Transform pai, int d) =>
            Metodo(pai, "SetasVoltarAvancar", d, () => Invocar("SetasVoltarAvancar", d), d < 0 ? Ico.SetaEsq : Ico.SetaDir,
                Estilo.Icone, null, false, 40);

        protected override Kit.Botao CriarAvancar(Transform pai) =>
            Metodo(pai, MetodoAvancar, null, () => Avancar(ctrl), Ico.Avancar, Estilo.Primario, RotuloAvancar, false, 52, 15);

        protected void Invocar(string metodo, params object[] args)
        {
            if (!Vivo) return;
            var m = typeof(T).GetMethod(metodo);
            m?.Invoke(ctrl, args.Length == 0 ? null : args);
        }
    }

    // Seleção de mapa (cenaEscolhaMapa).
    internal sealed class TelaMapa : TelaControlada<Il2Cpp.cenaEscolhaMapa>
    {
        protected override string Titulo => "Mapa";
        protected override int Passo => 2;
        protected override Dropdown ListaDe(Il2Cpp.cenaEscolhaMapa c) => c.listaEscolhaMapa;
        protected override RawImage PreviaDe(Il2Cpp.cenaEscolhaMapa c) => c.imgDemoMapa;
        protected override InputField Filtro() => Vivo ? ctrl.filtroTextoInputField : null;
        protected override string MetodoAvancar => "SalvaMapaEVaiProEntrypoint";
        protected override string RotuloAvancar => "Escolher a linha";
        protected override void Avancar(Il2Cpp.cenaEscolhaMapa c) => c.SalvaMapaEVaiProEntrypoint();
        protected override string TextoStatus() => Vivo && ctrl.txtPasta != null ? ctrl.txtPasta.text : null;

        static readonly CategoriaItem[] Cats = { CategoriaItem.Todos, CategoriaItem.Mod, CategoriaItem.Padrao };
        protected override CategoriaItem[] CategoriasFiltro => Cats;
        protected override InfoSelecao Descrever(string bruto, int total) => MetaSelecao.Mapa(bruto);
        protected override void AoSelecionar(InfoSelecao info) => MetaSelecao.UltimoMapaNome = info.Nome;

        protected override IEnumerable<GameObject> Tratados()
        {
            yield return ctrl.botoesConfig;
            yield return ctrl.objPainelLoading;
            yield return ctrl.objAvisoRAM;
            yield return ctrl.objLinkSiteAutor;
        }

        protected override void AcoesLista(Transform barra)
        {
            var ferramentas = Kit.Novo("Ferramentas", barra);
            var fl = Kit.Linha(ferramentas, 6);
            fl.childForceExpandWidth = true;
            Kit.Tam(ferramentas, -1, 34);

            AcaoCompacta(ferramentas, Chama("AtualizaListaDeMapas"), Ico.Atualizar, "Atualizar", direto: () => ctrl.AtualizaListaDeMapas());
            AcaoCompacta(ferramentas, DeGo(() => ctrl.botaoInstalarMod), Ico.Adicionar, "Instalar");
            AcaoCompacta(ferramentas, DeGo(() => ctrl.botaoOtimizarMod), Ico.Ferramenta, "Otimizar");
            AcaoCompacta(ferramentas, DeGo(() => ctrl.botaoDesinstalarMod), Ico.Excluir, "Remover", Estilo.Perigo);

            var baixar = DeGo(() => ctrl.botaoBaixarMaisMapas);
            var bt = BotaoF(barra, baixar, Ico.Download, Estilo.Secundario, "Baixar mais mapas", null, altura: 36);
            Kit.Tam(bt.btn, -1, 36);
        }

        protected override void Detalhes(Transform pai)
        {
            Link(pai, DeGo(() => ctrl.objLinkSiteAutor), De(() => ctrl.objLinkSiteAutorTxt));
        }

        protected override void Opcoes(Transform pai)
        {
            var opcoes = DeGo(() => ctrl.botaoOpcoes);
            var bt = BotaoF(pai, opcoes, Ico.Config, Estilo.Secundario, "Opções do mapa", null, altura: 40);
            Kit.Tam(bt.btn, -1, 40);
        }

        protected override void Sobreposicoes()
        {
            var cfg = DeGo(() => ctrl.botoesConfig);
            var card = Kit.Modal(raiz, 640, out var modal);
            VisivelF(modal, cfg);

            var cab = Kit.Novo("Cabecalho", card);
            Kit.Linha(cab, 12);
            Kit.Tam(cab, -1, 40);
            Kit.Tam(Kit.Texto(cab, "Opções do mapa", 22, Theme.Texto, true), -1, 40, 1);
            BotaoF(cab, () => Orig.BotaoPorNome(cfg(), "fechar"), Ico.Fechar, Estilo.Icone, null,
                direto: () => { if (Vivo && ctrl.botoesConfig != null) ctrl.botoesConfig.SetActive(false); }, altura: 36);
            Kit.Divisoria(card);

            ChaveExplicadaF(card, De(() => ctrl.usarDetalhesExtras), "Detalhes extras do cenário",
                "Carrega objetos decorativos, postes e placas adicionais do mapa (desative se estiver pesado).",
                "DESEMPENHO", Theme.ImpactoMedio, cfg);
            ChaveExplicadaF(card, De(() => ctrl.usarSkinsDoMapa), "Pinturas próprias do mapa no tráfego",
                "Aplica as pinturas temáticas criadas pelo autor nos ônibus de IA da cidade.",
                null, null, cfg);
            ChaveExplicadaF(card, De(() => ctrl.usarSkinsPersonalizadas), "Suas pinturas no tráfego",
                "Permite que ônibus de tráfego usem skins instaladas na sua pasta de pinturas.",
                "RAM", Theme.ImpactoMedio, cfg);
            ChaveExplicadaF(card, De(() => ctrl.tgDebugMapa), "Diagnóstico do mapa",
                "Exibe log técnico detalhado durante o carregamento (para criadores de mapas).",
                "AVANÇADO", Theme.Dado, cfg);

            var carregando = Kit.Modal(raiz, 460, out var overlay);
            VisivelF(overlay, DeGo(() => ctrl.objPainelLoading));
            Kit.Tam(Kit.Trilha(carregando, "Processando", 12), -1, 16);
            Kit.Tam(Kit.Texto(carregando, "Preparando o mapa", 22, Theme.Texto, true), -1, 30);
            var det = TextoF(carregando, DeGo(() => ctrl.objPainelLoading), 13, Theme.TextoMudo);
            det.verticalOverflow = VerticalWrapMode.Overflow;
        }
    }

    // Seleção de linha (cenaEscolhaLinha).
    internal sealed class TelaLinha : TelaControlada<Il2Cpp.cenaEscolhaLinha>
    {
        protected override string Titulo => "Linha";
        protected override string[] Fluxo => Selecao.Linha?.Etapas ?? base.Fluxo;
        protected override int Passo => Selecao.Linha?.Etapas is { } etapas ? Mathf.Clamp(Selecao.Linha.Etapa, 0, etapas.Length - 1) : 3;
        protected override Dropdown ListaDe(Il2Cpp.cenaEscolhaLinha c) => c.listaEscolhaLinha;
        protected override RawImage PreviaDe(Il2Cpp.cenaEscolhaLinha c) => c.imgDemoLinha;
        protected override string MetodoAvancar => "SalvaLinhaEVaiproMapa";
        protected override string RotuloAvancar => "Iniciar viagem";
        protected override bool AvancarTrocaDeTela => false;
        protected override InfoSelecao Descrever(string bruto, int total) => MetaSelecao.Linha(bruto, total);
        protected override string NotaSemPrevia(InfoSelecao info) => "Pronto para iniciar a viagem nesta linha";

        // Botão próprio (e não o vinculado ao original) para o fluxo de outro mod (Selecao.FluxoDaLinha) poder segurar o
        // avanço até responder.
        protected override Kit.Botao CriarAvancar(Transform pai)
        {
            var original = Chama(MetodoAvancar);
            var b = Kit.NovoBotao(pai, RotuloAvancar, Ico.Avancar, Estilo.Primario, () => ClicarAvancar(original), 52, 15);
            Sync(() =>
            {
                var o = original();
                bool vis = o != null ? Orig.Ativo(o, RaizOriginal) : Vivo;
                b.Visivel(vis);
                if (!vis) return;
                b.Interagivel(!_avancoPendente && (o != null ? Orig.Clicavel(o) : Vivo));
                b.Rotulo(Selecao.Linha?.Rotulo ?? RotuloAvancar);
            });
            return b;
        }

        bool _avancoPendente;

        void ClicarAvancar(Func<Transform> original)
        {
            var fluxo = Selecao.Linha;
            if (fluxo == null)
            {
                SeguirViagem(original);
                return;
            }
            if (_avancoPendente) return;
            _avancoPendente = true;
            int respondido = 0;
            void Responder(bool seguir)
            {
                if (System.Threading.Interlocked.Exchange(ref respondido, 1) != 0) return;
                Telas.NaThreadPrincipal(() =>
                {
                    _avancoPendente = false;
                    if (seguir) SeguirViagem(original);
                });
            }
            try { fluxo.AoAvancar(Responder); }
            catch (Exception e)
            {
                MelonLoader.MelonLogger.Warning($"[Selecao] {fluxo.Mod}: {e.Message}");
                Responder(false);
            }
        }

        void SeguirViagem(Func<Transform> original)
        {
            if (!Vivo) return;
            Carregando.Antecipar();
            var o = original();
            if (o != null) Orig.Clicar(o);
            else Avancar(ctrl);
        }

        protected override Kit.Botao CriarVoltar(Transform pai)
        {
            var original = Chama("clicouVoltar");
            Kit.Botao b = null;
            b = Kit.NovoBotao(pai, "Voltar", Ico.Voltar, Estilo.Secundario, () =>
            {
                var voltar = Selecao.Linha?.AoVoltar;
                if (voltar != null)
                {
                    try { voltar(); }
                    catch (Exception e) { MelonLoader.MelonLogger.Warning($"[Selecao] voltar: {e.Message}"); }
                    return;
                }
                void VoltarNoJogo()
                {
                    var o = original();
                    if (o != null) Orig.Clicar(o);
                    else if (Vivo) Invocar("clicouVoltar");
                }
                if (b.navega) Anim.Cobrir(VoltarNoJogo);
                else VoltarNoJogo();
            }, 40, 12);
            Sync(() =>
            {
                if (Selecao.Linha?.AoVoltar != null) return;
                var o = original();
                if (o == null) return;
                bool vis = Orig.Ativo(o, RaizOriginal);
                b.Visivel(vis);
                if (vis) b.Interagivel(Orig.Clicavel(o));
            });
            return b;
        }

        protected override void Avancar(Il2Cpp.cenaEscolhaLinha c) => c.SalvaLinhaEVaiproMapa();

        protected override void Detalhes(Transform pai)
        {
            var c = Kit.Cartao(pai, "Descrição da rota", 14, 6);
            var t = TextoF(c, De(() => ctrl.textoLinhaEscolhida), 13, Theme.TextoDim, alvoVisivel: c.gameObject,
                formato: s => MetaSelecao.LimparNomeArquivo(s).Equals(MetaSelecao.LimparNomeArquivo(ctrl.listaEscolhaLinha?.captionText?.text), StringComparison.OrdinalIgnoreCase) ? "" : s);
            t.font = Theme.TextoCorrido;
            t.verticalOverflow = VerticalWrapMode.Overflow;
        }

        protected override void Opcoes(Transform pai)
        {
            ChaveExplicadaF(pai, P("tgDicaDoDia"), "Dicas de tela de carregamento",
                "Mostra lembretes rápidos sobre atalhos e comandos enquanto a partida carrega.");
        }
    }

    // Seleção de carga (cenaEscolhaCarga).
    internal sealed class TelaCarga : TelaControlada<Il2Cpp.cenaEscolhaCarga>
    {
        protected override string Titulo => "Carga";
        protected override string[] Fluxo => new[] { "Veículo", "Carga", "Pintura", "Mapa", "Linha" };
        protected override int Passo => 1;
        protected override Dropdown ListaDe(Il2Cpp.cenaEscolhaCarga c) => c.listaEscolhaCarga;
        protected override RawImage PreviaDe(Il2Cpp.cenaEscolhaCarga c) => c.imgDaCarga;
        protected override string MetodoAvancar => "SalvaCargaEVaiPraSkin";
        protected override string RotuloAvancar => "Escolher pintura";
        protected override void Avancar(Il2Cpp.cenaEscolhaCarga c) => c.SalvaCargaEVaiPraSkin();
        protected override InfoSelecao Descrever(string bruto, int total) => MetaSelecao.Carga(bruto);

        protected override IEnumerable<GameObject> Tratados()
        {
            yield return ctrl.objAvisoRAM;
            yield return ctrl.objLinkSiteAutor;
        }

        protected override void AcoesLista(Transform barra) =>
            AcaoCompacta(barra, Chama("AtualizaListaDeCargas"), Ico.Atualizar, "Atualizar lista", direto: () => ctrl.AtualizaListaDeCargas());

        protected override void Detalhes(Transform pai)
        {
            var c = Kit.Cartao(pai, "Descrição", 14, 6);
            var t = TextoF(c, De(() => ctrl.textoDaListaCarga), 13, Theme.TextoDim, alvoVisivel: c.gameObject);
            t.font = Theme.TextoCorrido;
            t.verticalOverflow = VerticalWrapMode.Overflow;
            Link(pai, DeGo(() => ctrl.objLinkSiteAutor), De(() => ctrl.objLinkSiteAutorTxt));
        }

        protected override void Opcoes(Transform pai) =>
            ChaveExplicadaF(pai, De(() => ctrl.engatarCargaNoInicio), "Engatar carga automaticamente",
                "Começa a viagem com o reboque já conectado ao veículo.");
    }
}
