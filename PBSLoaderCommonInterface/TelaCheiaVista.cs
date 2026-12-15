using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace PBSLoaderCommonInterface
{
    // Criada ao abrir e destruída ao fechar: tudo o que muda vem das funções da tela, lidas a cada quadro.
    internal sealed class TelaCheiaVista
    {
        const float M = 28, G = 16, Topo = 72 + 16, Base = Kit.AlturaRodape + 16;
        const float LarguraLista = 440, LarguraDetalhes = 420;

        readonly TelaCheia _tela;
        internal readonly RectTransform Raiz;
        RectTransform _conteudoLista, _detalhes;
        ScrollRect _scroll;
        readonly List<Kit.ItemLista> _linhas = new();
        readonly List<Painel.LinhaDaLista> _ultimas = new();
        readonly List<int> _visiveis = new();
        IReadOnlyList<Painel.LinhaDaLista> _todas = Array.Empty<Painel.LinhaDaLista>();
        float _proximaLeitura;

        internal TelaCheiaVista(TelaCheia tela, Transform canvas)
        {
            _tela = tela;
            Raiz = Kit.Encher(Kit.Novo("Tela_" + tela.Mod + "_" + tela.Id, canvas));
            Kit.Atmosfera(Raiz);
            Cabecalho();
            float esquerda = M;
            if (tela.Linhas != null)
            {
                ColunaLista();
                esquerda = M + LarguraLista + G;
            }
            ColunaDetalhes();
            Visor(esquerda);
            Kit.Rodape(Raiz, () => _tela.Ler(_tela.TextoStatus) ?? "");
        }

        void Cabecalho()
        {
            var cab = Kit.Cabecalho(Raiz, "Proton Bus", _tela.Trilha, out _, out var acoes);
            if (_tela.AoVoltar != null)
                Kit.NovoBotao(acoes, _tela.RotuloVoltar, Ico.Voltar, Estilo.Secundario, _tela.ApertarVoltar, 40);
            if (_tela.Etapas == null || _tela.Etapas.Length == 0) return;
            int i = cab.Find("Identidade").GetSiblingIndex();
            Kit.Espaco(cab, -1, -1, true).SetSiblingIndex(i + 1);
            Kit.Etapas(cab, _tela.Etapas, Mathf.Clamp(_tela.Etapa, 0, _tela.Etapas.Length - 1)).SetSiblingIndex(i + 2);
        }

        RectTransform Coluna(string nome, float largura, bool daDireita)
        {
            var rt = Kit.Novo(nome, Raiz);
            rt.anchorMin = new Vector2(daDireita ? 1 : 0, 0); rt.anchorMax = new Vector2(daDireita ? 1 : 0, 1);
            rt.pivot = new Vector2(daDireita ? 1 : 0, 0.5f);
            rt.offsetMin = new Vector2(daDireita ? -M - largura : M, Base);
            rt.offsetMax = new Vector2(daDireita ? -M : M + largura, -Topo);
            Kit.Fundo(rt, Theme.Solido, Theme.Painel);
            return rt;
        }

        void ColunaLista()
        {
            var col = Coluna("Lista", LarguraLista, false);
            Kit.Pad(Kit.Coluna(col, 10), 18, 12, 18, 14);

            var cab = Kit.Novo("Titulo", col);
            Kit.Coluna(cab, 2);
            if (!string.IsNullOrEmpty(_tela.Trilha)) Kit.Tam(Kit.Trilha(cab, _tela.Trilha, 12), -1, 16);
            var titulo = Kit.Texto(cab, _tela.Titulo ?? _tela.Id, 34, Theme.Texto, true);
            Kit.Tam(titulo, -1, 40);

            if (_tela.ComBusca)
            {
                var busca = Kit.Campo(col, "Buscar", s => { _tela.Busca = s ?? ""; _proximaLeitura = 0f; }, null);
                busca.text = _tela.Busca;
                Kit.Tam(busca, -1, 40);
            }
            if (_tela.RotulosFiltro != null && _tela.RotulosFiltro.Length > 0)
            {
                var fb = Kit.Novo("Filtros", col);
                var fl = Kit.Linha(fb, 6);
                fl.childForceExpandWidth = true;
                Kit.Tam(fb, -1, 32);
                var rotulos = _tela.RotulosFiltro;
                var chips = new List<Kit.Botao>(rotulos.Length);
                for (int i = 0; i < rotulos.Length; i++)
                {
                    int k = i;
                    var ch = Kit.NovoChip(fb, _tela.Ler(rotulos[k]) ?? "", () =>
                    {
                        _tela.Rodar(() => _tela.EscolherFiltro?.Invoke(k));
                        _proximaLeitura = 0f;
                    }, altura: 32);
                    Kit.Tam(ch.btn, -1, 32, 1);
                    chips.Add(ch);
                }
                Kit.AoQuadro(fb.gameObject, () =>
                {
                    int ativa = -1;
                    if (_tela.FiltroAtivo != null) { try { ativa = _tela.FiltroAtivo(); } catch { } }
                    for (int k = 0; k < chips.Count; k++)
                    {
                        chips[k].Selecionado(k == ativa);
                        chips[k].Rotulo(_tela.Ler(rotulos[k]) ?? "");
                    }
                });
            }
            var contagem = Kit.Rotulo(col, "");
            Kit.Tam(contagem, -1, 16);

            var caixa = Kit.Novo("CaixaDaLista", col);
            Kit.Tam(caixa, -1, -1, 1, 1);
            Kit.Coluna(caixa, 0);
            _conteudoLista = Kit.Lista(caixa, out _scroll);
            var estado = Estado(caixa, out var textoEstado, out var tentar);

            if (_tela.AcoesDaLista.Count > 0)
            {
                var barra = Kit.Novo("AcoesDaLista", col);
                Kit.Linha(barra, 8, 0, TextAnchor.MiddleCenter);
                Kit.Tam(barra, -1, 42);
                foreach (var (rotulo, icone, acao, destaque) in _tela.AcoesDaLista)
                {
                    var a = acao;
                    var btn = Kit.NovoBotao(barra, rotulo, icone, destaque ? Estilo.Primario : Estilo.Secundario, () => _tela.Rodar(a), 42, 13, TextAnchor.MiddleCenter);
                    Kit.Tam(btn.btn, -1, 42, 1);
                }
            }

            Kit.AoQuadro(caixa.gameObject, () => AtualizarLista(contagem, estado, textoEstado, tentar));
        }

        RectTransform Estado(Transform caixa, out Text texto, out Kit.Botao tentar)
        {
            var estado = Kit.Novo("Estado", caixa);
            estado.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            Kit.Encher(estado);
            Kit.Pad(Kit.Coluna(estado, 12, 0, TextAnchor.MiddleCenter), 24, 24, 0, 0);
            texto = Kit.Texto(estado, "", 14, Theme.TextoMudo, false, TextAnchor.MiddleCenter);
            texto.font = Theme.TextoCorrido;
            texto.horizontalOverflow = HorizontalWrapMode.Wrap;
            texto.verticalOverflow = VerticalWrapMode.Overflow;
            Kit.Tam(texto, -1, 60);
            tentar = Kit.NovoBotao(estado, "Tentar de novo", Ico.Atualizar, Estilo.Secundario, () => _tela.Rodar(_tela.TentarDeNovo), 40);
            Kit.Tam(tentar.btn, 220, 40);
            estado.gameObject.SetActive(false);
            return estado;
        }

        void AtualizarLista(Text contagem, RectTransform estado, Text textoEstado, Kit.Botao tentar)
        {
            if (Time.unscaledTime < _proximaLeitura) return;
            _proximaLeitura = Time.unscaledTime + 0.1f;

            string carregando = _tela.Ler(_tela.Carregando);
            string erro = carregando == null ? _tela.Ler(_tela.Erro) : null;
            if (carregando == null && erro == null) LerLinhas();
            else _visiveis.Clear();

            string textoVazio = (_tela.VazioDinamico != null ? _tela.Ler(_tela.VazioDinamico) : null) ?? _tela.Vazio;
            string aviso = carregando ?? erro ?? (_visiveis.Count == 0 ? (_todas.Count == 0 ? textoVazio : "Nada encontrado na busca.") : null);
            bool mostrar = aviso != null;
            if (estado.gameObject.activeSelf != mostrar) estado.gameObject.SetActive(mostrar);
            if (mostrar && textoEstado.text != aviso) textoEstado.text = aviso;
            tentar.Visivel(erro != null && _tela.TentarDeNovo != null);
            _conteudoLista.gameObject.SetActive(!mostrar);

            string c = carregando != null || erro != null ? "" : _visiveis.Count == 1 ? "1 item" : _visiveis.Count + " itens";
            if (contagem.text != c) contagem.text = c;
            if (_visiveis.Count != _linhas.Count) RefazerLinhas();
            else AtualizarLinhas();
        }

        void LerLinhas()
        {
            try { _todas = _tela.Linhas() ?? Array.Empty<Painel.LinhaDaLista>(); }
            catch (Exception e) { PBSLoaderCommonUtils.Sdk.Registrar(e, $"Tela {_tela.Mod}.{_tela.Id}"); _todas = Array.Empty<Painel.LinhaDaLista>(); }
            _visiveis.Clear();
            string busca = _tela.Busca.Trim();
            for (int i = 0; i < _todas.Count; i++)
                if (busca.Length == 0
                    || _todas[i].Nome.IndexOf(busca, StringComparison.OrdinalIgnoreCase) >= 0
                    || _todas[i].Detalhe.IndexOf(busca, StringComparison.OrdinalIgnoreCase) >= 0) _visiveis.Add(i);
        }

        void RefazerLinhas()
        {
            foreach (var l in _linhas)
            {
                if (l.b.go != null && !l.b.go.WasCollected)
                {
                    l.b.go.transform.SetParent(null, false);
                    UnityEngine.Object.Destroy(l.b.go);
                }
            }
            _linhas.Clear();
            _ultimas.Clear();
            for (int posicao = 0; posicao < _visiveis.Count; posicao++)
            {
                int p = posicao;
                var a = _todas[_visiveis[p]];
                var l = Kit.NovoItemLista(_conteudoLista, p + 1, a.Nome, a.Detalhe, () => EscolherPosicao(p));
                l.Selecionado(a.Selecionada);
                _linhas.Add(l);
                _ultimas.Add(a);
            }
        }

        void AtualizarLinhas()
        {
            for (int p = 0; p < _visiveis.Count; p++)
            {
                var a = _todas[_visiveis[p]];
                var u = _ultimas[p];
                if (a.Nome == u.Nome && a.Detalhe == u.Detalhe && a.Selecionada == u.Selecionada) continue;
                _linhas[p].nome.text = a.Nome;
                _linhas[p].meta.text = a.Detalhe;
                _linhas[p].Selecionado(a.Selecionada);
                _ultimas[p] = a;
            }
        }

        void EscolherPosicao(int posicao)
        {
            if (posicao < 0 || posicao >= _visiveis.Count) return;
            int indice = _visiveis[posicao];
            _tela.Rodar(() => _tela.Escolher(indice));
            _proximaLeitura = 0f;
            if (_visiveis.Count > 1) _scroll.verticalNormalizedPosition = Mathf.Clamp01(1f - posicao / (float)(_visiveis.Count - 1));
        }

        internal void Mover(int passo)
        {
            if (_tela.Escolher == null || _visiveis.Count == 0) return;
            int atual = _ultimas.FindIndex(l => l.Selecionada);
            int alvo = atual < 0 ? (passo > 0 ? 0 : _visiveis.Count - 1) : Mathf.Clamp(atual + passo, 0, _visiveis.Count - 1);
            if (alvo != atual) EscolherPosicao(alvo);
        }

        void ColunaDetalhes()
        {
            var col = Coluna("Detalhes", LarguraDetalhes, true);
            Kit.Pad(Kit.Coluna(col, 12), 20, 20, 20, 18);
            _detalhes = Kit.Lista(col, out _, 0);
            MontarDetalhes();

            var cta = Kit.NovoBotao(col, "Continuar", Ico.Avancar, Estilo.Primario, _tela.ApertarAvancar, 52, 15);
            Kit.Tam(cta.btn, -1, 52);
            Kit.AoQuadro(col.gameObject, () =>
            {
                cta.Visivel(_tela.AoAvancar != null);
                if (_tela.AoAvancar == null) return;
                cta.Rotulo(_tela.Ler(_tela.RotuloAvancar) ?? "Continuar");
                cta.Interagivel(_tela.LerBool(_tela.PodeAvancar, true));
            });
        }

        // Os itens seguidos com a mesma condição dividem um grupo ligado e desligado a cada quadro, como no Paineis.
        internal void MontarDetalhes()
        {
            if (_detalhes == null || _detalhes.WasCollected) return;
            for (int i = _detalhes.childCount - 1; i >= 0; i--) UnityEngine.Object.Destroy(_detalhes.GetChild(i).gameObject);
            var painel = _tela.Detalhes;
            RectTransform grupo = null;
            Func<bool> condicaoDoGrupo = null;
            foreach (var it in painel.Itens)
            {
                if (it.Visivel == null)
                {
                    grupo = null;
                    condicaoDoGrupo = null;
                    Paineis.Item(_detalhes, painel, it);
                    continue;
                }
                if (grupo == null || it.Visivel != condicaoDoGrupo) grupo = GrupoCondicional(painel, it.Visivel, out condicaoDoGrupo);
                Paineis.Item(grupo, painel, it);
            }
        }

        RectTransform GrupoCondicional(Painel painel, Func<bool> condicao, out Func<bool> condicaoDoGrupo)
        {
            var grupo = Kit.Novo("Grupo", _detalhes);
            Kit.Coluna(grupo, 0);
            condicaoDoGrupo = condicao;
            var g = grupo.gameObject;
            g.SetActive(Paineis.LerCondicao(painel, condicao));
            // O dono da atualização é um marcador sempre ativo, que some na próxima montagem junto com o grupo.
            var marcador = Kit.Novo("Condicao", _detalhes);
            marcador.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            Kit.AoQuadro(marcador.gameObject, () =>
            {
                bool v = Paineis.LerCondicao(painel, condicao);
                if (g.activeSelf != v) g.SetActive(v);
            });
            return grupo;
        }

        ResumoCentral _ultimoResumo;
        RectTransform _cartaoResumo;

        void Visor(float esquerda)
        {
            var v = Kit.Novo("Visor", Raiz);
            v.anchorMin = Vector2.zero; v.anchorMax = Vector2.one;
            v.offsetMin = new Vector2(esquerda, Base);
            v.offsetMax = new Vector2(-(M + LarguraDetalhes + G), -Topo);
            Kit.Visor(v, _tela.TituloVisor, null);

            var imagemRt = Kit.Ancorar(Kit.Novo("Imagem", v), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(100, 100));
            var imagem = imagemRt.gameObject.AddComponent<RawImage>();
            imagem.raycastTarget = false;
            Kit.Contorno(imagemRt, Theme.TextoDim);

            _cartaoResumo = Kit.Ancorar(Kit.Novo("Resumo", v), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(760, 0));
            Kit.Fundo(_cartaoResumo, Theme.Solido, Theme.Elevado);
            Kit.Contorno(_cartaoResumo, Theme.Linha);
            Kit.FaixaTopo(_cartaoResumo, Theme.Acento, 4);
            var colResumo = Kit.Coluna(_cartaoResumo, 18);
            Kit.Pad(colResumo, 32, 32, 28, 28);
            _cartaoResumo.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _cartaoResumo.gameObject.SetActive(false);

            var nota = Kit.Texto(v, "", 14, Theme.TextoMudo, false, TextAnchor.MiddleCenter);
            nota.font = Theme.TextoCorrido;
            nota.horizontalOverflow = HorizontalWrapMode.Wrap;
            Kit.Encher(nota.rectTransform, 40);

            Kit.AoQuadro(v.gameObject, () => AtualizarPrevia(v, imagemRt, imagem, nota));
        }

        void AtualizarPrevia(RectTransform visor, RectTransform imagemRt, RawImage imagem, Text nota)
        {
            Texture tex = null;
            if (_tela.Imagem != null)
            {
                try { tex = _tela.Imagem(); }
                catch (Exception e) { PBSLoaderCommonUtils.Sdk.Registrar(e, $"Tela {_tela.Mod}.{_tela.Id}"); }
            }
            bool temImagem = tex != null && !tex.WasCollected && tex.width > 0 && tex.height > 0;
            if (imagemRt.gameObject.activeSelf != temImagem) imagemRt.gameObject.SetActive(temImagem);

            ResumoCentral resumo = null;
            if (!temImagem && _tela.ResumoCentro != null)
            {
                try { resumo = _tela.ResumoCentro(); }
                catch (Exception e) { PBSLoaderCommonUtils.Sdk.Registrar(e, $"Tela {_tela.Mod}.{_tela.Id}"); }
            }
            bool temResumo = !temImagem && resumo != null;
            if (_cartaoResumo.gameObject.activeSelf != temResumo) _cartaoResumo.gameObject.SetActive(temResumo);
            if (temResumo) AtualizarResumo(resumo, visor.rect.width);

            string s = temImagem || temResumo ? "" : _tela.Ler(_tela.NotaDaPrevia) ?? "";
            if (nota.text != s) nota.text = s;
            if (!temImagem) return;
            if (imagem.texture != tex) imagem.texture = tex;
            var area = visor.rect;
            float largura = Mathf.Max(1f, area.width - 80f), altura = Mathf.Max(1f, area.height - 100f);
            float escala = Mathf.Min(largura / tex.width, altura / tex.height);
            var tam = new Vector2(tex.width * escala, tex.height * escala);
            if (imagemRt.sizeDelta != tam) imagemRt.sizeDelta = tam;
        }

        void AtualizarResumo(ResumoCentral r, float larguraVisor)
        {
            float alvoLargura = Mathf.Clamp(larguraVisor - 96f, 440f, 780f);
            if (Mathf.Abs(_cartaoResumo.sizeDelta.x - alvoLargura) > 2f)
                _cartaoResumo.sizeDelta = new Vector2(alvoLargura, _cartaoResumo.sizeDelta.y);
            if (MesmoResumo(_ultimoResumo, r)) return;
            _ultimoResumo = r;

            for (int i = _cartaoResumo.childCount - 1; i >= 0; i--)
            {
                var child = _cartaoResumo.GetChild(i);
                if (child.name == "FaixaTopo") continue;
                child.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(child.gameObject);
            }

            var cab = Kit.Novo("CabecalhoResumo", _cartaoResumo);
            Kit.Coluna(cab, 6);
            if (!string.IsNullOrEmpty(r.Trilha))
                Kit.Tam(Kit.Trilha(cab, r.Trilha, 12), -1, 16);
            var tit = Kit.Texto(cab, r.Titulo ?? "", 32, Theme.Texto, true);
            tit.horizontalOverflow = HorizontalWrapMode.Wrap;
            tit.verticalOverflow = VerticalWrapMode.Overflow;
            if (!string.IsNullOrEmpty(r.Subtitulo))
            {
                var sub = Kit.Texto(cab, r.Subtitulo, 14, Theme.TextoDim);
                sub.font = Theme.TextoCorrido;
                sub.horizontalOverflow = HorizontalWrapMode.Wrap;
                sub.verticalOverflow = VerticalWrapMode.Overflow;
            }

            if (r.Indicadores != null && r.Indicadores.Count > 0)
            {
                var grade = Kit.Novo("Indicadores", _cartaoResumo);
                Kit.Linha(grade, 12);
                Kit.Tam(grade, -1, 78);
                foreach (var (rotulo, valor) in r.Indicadores)
                {
                    var bloco = Kit.Novo("Indicador", grade);
                    Kit.Fundo(bloco, Theme.Solido, Theme.Cartao);
                    Kit.Contorno(bloco, Theme.Linha);
                    Kit.Pad(Kit.Coluna(bloco, 6), 14, 14, 12, 12);
                    Kit.Tam(bloco, -1, 78, 1);
                    Kit.Tam(Kit.Rotulo(bloco, rotulo ?? ""), -1, 16);
                    var val = Kit.Texto(bloco, valor ?? "—", 18, Theme.Texto, true);
                    val.horizontalOverflow = HorizontalWrapMode.Wrap;
                    val.verticalOverflow = VerticalWrapMode.Overflow;
                }
            }

            if (!string.IsNullOrEmpty(r.Destaque))
            {
                var faixa = Kit.Novo("Destaque", _cartaoResumo);
                Kit.Fundo(faixa, Theme.Solido, r.Alerta ? new Color(0.24f, 0.08f, 0.10f, 0.95f) : Theme.Cartao);
                Kit.Contorno(faixa, r.Alerta ? Theme.Acento : Theme.Linha);
                Kit.Pad(Kit.Coluna(faixa, 4), 16, 16, 12, 12);
                var txt = Kit.Texto(faixa, r.Destaque, 13, r.Alerta ? Theme.Texto : Theme.TextoDim);
                txt.font = Theme.TextoCorrido;
                txt.horizontalOverflow = HorizontalWrapMode.Wrap;
                txt.verticalOverflow = VerticalWrapMode.Overflow;
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate(_cartaoResumo);
        }

        static bool MesmoResumo(ResumoCentral a, ResumoCentral b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a.Trilha != b.Trilha || a.Titulo != b.Titulo || a.Subtitulo != b.Subtitulo
                || a.Destaque != b.Destaque || a.Alerta != b.Alerta) return false;
            int na = a.Indicadores?.Count ?? 0, nb = b.Indicadores?.Count ?? 0;
            if (na != nb) return false;
            for (int i = 0; i < na; i++)
                if (a.Indicadores[i] != b.Indicadores[i]) return false;
            return true;
        }
    }
}
