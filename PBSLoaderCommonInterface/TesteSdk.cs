using System;
using System.IO;
using System.Linq;
using System.Text;
using MelonLoader;
using MelonLoader.Utils;
using PBSLoaderCommonUtils.Conteudo;
using UnityEngine;

namespace PBSLoaderCommonInterface
{
    // Teste automático da API de interface (--pbsloadercommoninterface-teste-sdk): painéis, cartões de HUD, a pergunta de
    // permissão dos scripts de conteúdo e a página de scripts no menu Mods. Grava UserData/PBSLoaderCommonInterface/
    // teste_sdk.txt e prints sdk_*.png; com --pbsloadercommoninterface-sair fecha o jogo no fim. Para a parte dos scripts,
    // o ônibus precisa ter o ScriptDeOnibusExemplo em scripts/ (Exemplos, -p:PastaDeTeste=...).
    internal static class TesteSdk
    {
        static bool _ativo;
        static int _etapa = -1, _frames, _falhas, _geracao = -1;
        static readonly StringBuilder _r = new();
        static Painel _painel;
        static Widget _widget;
        static float _valor;
        static bool _chave;
        static string _texto = "abc", _escolhido = "a";
        static float _numero = 1.5f;
        static string _busca;
        static int _botoes;
        static readonly System.Collections.Generic.List<string> _itens = new() { "a", "b", "c" };
        static Pacote _pacote;

        static string Dir => Path.Combine(MelonEnvironment.UserDataDirectory, "PBSLoaderCommonInterface");

        internal static void Iniciar() => _ativo = Environment.CommandLine.Contains("--pbsloadercommoninterface-teste-sdk");

        static void Checar(string o, bool ok)
        {
            if (!ok) _falhas++;
            _r.Append(ok ? "ok     " : "FALHOU ").Append(o).Append('\n');
        }

        static void Print(string nome)
        {
            var arq = Path.Combine(Dir, "sdk_" + nome + ".png");
            try { File.Delete(arq); } catch { }
            ScreenCapture.CaptureScreenshot(arq);
            _r.Append("print ").Append(arq).Append('\n');
        }

        static void Proxima() { _etapa++; _frames = 0; }

        static int Linhas()
        {
            var j = _painel?.Janela;
            if (j == null) return -1;
            int n = 0;
            foreach (var t in j.GetComponentsInChildren<RectTransform>(false)) if (t.name == "Item") n++;
            return n;
        }

        static bool GrupoAtivo()
        {
            var j = _painel?.Janela;
            if (j == null) return false;
            foreach (var t in j.GetComponentsInChildren<RectTransform>(true)) if (t.name == "Grupo") return t.gameObject.activeSelf;
            return false;
        }

        static UnityEngine.UI.InputField Campo(int i)
        {
            var c = _painel?.Janela?.GetComponentsInChildren<UnityEngine.UI.InputField>(true);
            return c != null && i < c.Length ? c[i] : null;
        }

        static bool ErroVisivel()
        {
            var j = _painel?.Janela;
            if (j == null) return false;
            foreach (var t in j.GetComponentsInChildren<UnityEngine.UI.Text>(false)) if (t.text == "Digite um número") return true;
            return false;
        }


        static TelaCheia _tela;
        static string _telaCarregando = "Procurando servidores…", _telaErro, _telaEscolhido;
        static int _telaAvancos, _telaVoltas;
        static bool _confirmado, _naPrincipal;
        static Texture2D _telaImagem;

        static int LinhasDaTela()
        {
            var raiz = _tela?.Vista?.Raiz;
            if (raiz == null) return -1;
            int n = 0;
            foreach (var t in raiz.GetComponentsInChildren<RectTransform>(false)) if (t.name == "Item") n++;
            return n;
        }

        static bool TextoNaTela(string texto)
        {
            var raiz = _tela?.Vista?.Raiz;
            if (raiz == null) return false;
            foreach (var t in raiz.GetComponentsInChildren<UnityEngine.UI.Text>(false)) if (string.Equals(t.text, texto, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static UnityEngine.UI.Button BotaoComTexto(string texto)
        {
            foreach (var t in UnityEngine.Object.FindObjectsOfType<UnityEngine.UI.Text>())
                if (string.Equals(t.text, texto, StringComparison.OrdinalIgnoreCase) && t.GetComponentInParent<UnityEngine.UI.Button>() is { } b) return b;
            return null;
        }

        static void AbrirTelaDeTeste()
        {
            int versao = Menu.Versao;
            Menu.AcaoPrincipal("PBSLoaderCommonInterface", "Teste do SDK", "Ação de teste", () => { }, 500);
            Checar("ação registrada no menu principal", Menu.Versao == versao + 1 && Menu.Acoes.Any(a => a.Rotulo == "Teste do SDK"));
            _telaImagem = new Texture2D(2, 1);
            _tela = Telas.Criar("PBSLoaderCommonInterface", "TesteSdk", "Servidores");
            _tela.Trilha = "Teste";
            _tela.Etapas = new[] { "Servidor", "Conteúdo", "Veículo", "Linha" };
            _tela.Lista(() => _itens, x => x, x => _telaEscolhido = x, x => x == _telaEscolhido, x => "detalhe " + x, "Nenhum servidor.", busca: true)
                .Situacao(() => _telaCarregando, () => _telaErro, () => _telaErro = null)
                .AcaoDaLista("Adicionar por endereço", () => { })
                .Previa(() => _telaImagem, () => "Sem prévia")
                .Voltar(() => _telaVoltas++)
                .Avancar(() => _telaEscolhido == null ? "Escolha um servidor" : "Continuar", () => _telaEscolhido != null, () => _telaAvancos++)
                .Status(() => "Status de teste");
            _tela.Detalhes.Secao("Servidor").Valor("Jogadores", () => "3/32").Barra("Download", () => 0.4f, () => "40%");
            _tela.Abrir();
        }

        static void TelaCheiaPorQuadro()
        {
            switch (_frames)
            {
                case 1:
                    AbrirTelaDeTeste();
                    break;
                case 30:
                    Checar("tela cheia aberta", _tela.Aberta && _tela.Vista != null && _tela.Vista.Raiz.gameObject.activeInHierarchy);
                    Checar("estado carregando no lugar da lista", TextoNaTela(_telaCarregando) && LinhasDaTela() == 0);
                    Checar("tela cheia solta o cursor", PBSLoaderCommonUtils.Entrada.Mouse.Solto);
                    Print("tela_carregando");
                    _telaCarregando = null;
                    break;
                case 60:
                    Checar($"lista da tela com {_itens.Count} linhas ({LinhasDaTela()})", LinhasDaTela() == _itens.Count);
                    Checar("ação principal desabilitada diz o motivo", TextoNaTela("ESCOLHA UM SERVIDOR"));
                    Checar("detalhes do Painel na coluna direita", TextoNaTela("3/32"));
                    Print("tela_lista");
                    _tela.Vista.Mover(1);
                    break;
                case 75:
                    Checar($"seta para baixo escolhe o primeiro ({_telaEscolhido})", _telaEscolhido == _itens[0]);
                    _tela.ApertarAvancar();
                    _tela.ApertarVoltar();
                    Checar("Enter avança e Esc volta", _telaAvancos == 1 && _telaVoltas == 1);
                    _tela.Busca = "b";
                    break;
                case 90:
                    Checar($"busca filtra ({LinhasDaTela()} linha)", LinhasDaTela() == 1);
                    _tela.Busca = "";
                    _telaErro = "Sem conexão com o servidor.";
                    break;
                case 105:
                    Checar("erro com tentar de novo", TextoNaTela(_telaErro) && BotaoComTexto("TENTAR DE NOVO") != null);
                    Print("tela_erro");
                    _telaErro = null;
                    Telas.Confirmar("Baixar o mapa?", "Faltam 2,7 GB. Livre no disco: 40 GB.", "Baixar 2,7 GB", () => _confirmado = true);
                    break;
                case 120:
                    Print("tela_confirmar");
                    var baixar = BotaoComTexto("BAIXAR 2,7 GB");
                    Checar("confirmação aberta", baixar != null);
                    baixar?.onClick.Invoke();
                    System.Threading.Tasks.Task.Run(() => Telas.NaThreadPrincipal(() => _naPrincipal = true));
                    break;
                case 135:
                    Checar("confirmar chama a ação", _confirmado);
                    Checar("fila da thread principal roda a ação", _naPrincipal);
                    Selecao.FluxoDaLinha("PBSLoaderCommonInterface", "Entrar no servidor", responder => responder(true), null, new[] { "Servidor", "Linha" }, 1);
                    Checar("fluxo da linha ativo", Selecao.Linha?.Rotulo == "Entrar no servidor");
                    Selecao.EncerrarFluxoDaLinha("PBSLoaderCommonInterface");
                    Checar("fluxo da linha encerrado", Selecao.Linha == null);
                    _tela.Fechar();
                    Checar("tela cheia fechada", !_tela.Aberta && Telas.Atual == null);
                    Checar("teclas do quadro em que a tela fechou não passam para trás", Telas.Ocupando);
                    int versao = Menu.Versao;
                    Menu.Remover("PBSLoaderCommonInterface", "Teste do SDK");
                    Checar("ação do menu removida", Menu.Versao != versao && Menu.Acoes.All(x => x.Rotulo != "Teste do SDK"));
                    Proxima();
                    break;
            }
        }

        internal static void Quadro()
        {
            if (!_ativo) return;
            if (_etapa < 0)
            {
                if (!PBSLoaderCommonUtils.Veiculos.Veiculo.Existe) return;
                _etapa = 0; _frames = 0;
                _r.Append("Teste da API de interface (PBSLoaderCommonInterface)\n");
            }
            _frames++;
            switch (_etapa)
            {
                case 0: // o mesmo veículo por 300 quadros
                    if (PBSLoaderCommonUtils.Veiculos.Veiculo.Geracao != _geracao) { _geracao = PBSLoaderCommonUtils.Veiculos.Veiculo.Geracao; _frames = 0; }
                    if (_frames > 300) Proxima();
                    break;

                case 1: // painel declarativo com todos os tipos de item
                    if (_frames == 1)
                    {
                        _painel = Paineis.Criar("PBSLoaderCommonInterface", "TesteSdk", "Teste do SDK", "Ctrl+Alt+Shift+F8")
                            .Secao("Leituras")
                            .Valor("Velocidade", () => $"{PBSLoaderCommonUtils.Veiculos.Veiculo.VelocidadeKmh:0} km/h", "do SDK")
                            .Barra("Rotação", () => PBSLoaderCommonUtils.Veiculos.Veiculo.Motor.Rpm / Mathf.Max(1f, PBSLoaderCommonUtils.Veiculos.Veiculo.Motor.RpmMax))
                            .Texto(() => "Texto corrido recalculado a cada quadro: " + Time.frameCount)
                            .Secao("Controles")
                            .Chave("Chave de teste", () => _chave, v => _chave = v)
                            .Faixa("Faixa de teste", () => _valor, v => _valor = v, 0f, 10f, 0.5f)
                            .Botao("Botão de teste", () => _chave = !_chave, "Alternar")
                            .Secao("Edição")
                            .Campo("Texto", () => _texto, v => _texto = v)
                            .CampoNumero("Número", () => _numero, v => _numero = v, "0.##", null, 0f, 100f)
                            .Lista(() => _itens, x => x, x => _escolhido = x, x => x == _escolhido, x => "detalhe " + x, 180f)
                            .Se(() => _chave).Valor("Só com a chave", () => "visível").FimSe()
                            .Busca("Buscar item", s => _busca = s)
                            .Botoes(("Um", () => _botoes++), ("Dois", () => _botoes += 10));
                        _painel.Abrir();
                    }
                    if (_frames == 60)
                    {
                        var j = _painel.Janela;
                        int linhas = j != null ? j.GetComponentsInChildren<UnityEngine.UI.LayoutElement>(true).Length : 0;
                        Checar($"painel aberto ({_painel.Itens.Count} itens, janela ativa {j != null && j.activeInHierarchy}, {linhas} elementos)",
                            j != null && j.activeInHierarchy && _painel.Itens.Count == 15);
                        Checar("painel solta o cursor", PBSLoaderCommonUtils.Entrada.Mouse.Solto);
                        Checar("painel aparece como ação no menu Mods", PainelMods.Mods.TryGetValue("PBSLoaderCommonInterface", out var i) && i.acoes.Any(a => a.rotulo == "Teste do SDK"));
                        Print("painel");
                        Checar($"lista com 3 linhas ({Linhas()})", Linhas() == 3);
                        Checar("bloco Se escondido com a condição falsa", !GrupoAtivo());
                        Checar($"campo mostra o valor (\"{Campo(0)?.text}\")", Campo(0)?.text == "abc");
                    }
                    if (_frames == 61)
                    {
                        _chave = true;
                        _itens.Add("d");
                        _escolhido = "b";
                        Campo(1).onEndEdit.Invoke("42,5");
                        var busca = Campo(2);
                        if (busca != null) busca.text = "ab";
                        var fileira = _painel.Janela.GetComponentsInChildren<RectTransform>(true).FirstOrDefault(t => t.name == "Botoes");
                        if (fileira != null) foreach (var b in fileira.GetComponentsInChildren<UnityEngine.UI.Button>()) b.onClick.Invoke();
                    }
                    if (_frames == 62) Campo(1).onEndEdit.Invoke("abc");
                    if (_frames == 80)
                    {
                        Checar($"lista ganhou a linha nova ({Linhas()})", Linhas() == 4);
                        Checar("bloco Se aparece com a condição verdadeira", GrupoAtivo());
                        Checar($"número com vírgula aplicado ({_numero})", Mathf.Abs(_numero - 42.5f) < 0.001f);
                        Checar("número inválido recusado com mensagem", Mathf.Abs(_numero - 42.5f) < 0.001f && ErroVisivel());
                        Checar($"busca avisa a cada letra (\"{_busca}\")", _busca == "ab");
                        Checar($"fileira com dois botões que chamam a ação ({_botoes})", _botoes == 11);
                        Print("painel_edicao");
                    }
                    if (_frames == 90)
                    {
                        _painel.Fechar();
                        Proxima();
                    }
                    break;

                case 2: // cartão de HUD
                    if (_frames == 1) _widget = Hud.Adicionar("PBSLoaderCommonInterface", "teste", "Teste do SDK", () => $"{Time.frameCount % 1000}", 0);
                    if (_frames == 60)
                    {
                        Checar($"cartão de HUD na tela (\"{_widget.TextoValor?.text}\")", _widget.Raiz != null && _widget.Raiz.gameObject.activeInHierarchy && (_widget.TextoValor?.text.Length ?? 0) > 0);
                        Print("hud");
                    }
                    if (_frames == 70) { _widget.Remover(); Proxima(); }
                    break;

                case 3: // pergunta de permissão do script do ônibus
                    if (_frames == 1) _pacote = Pacotes.Todos.FirstOrDefault(p => p.Origem == OrigemDoPacote.Onibus);
                    if (_pacote == null)
                    {
                        if (_frames < 300) break;
                        _r.Append("(o ônibus não tem scripts/: permissão não testada)\n");
                        _etapa = 6; _frames = 0;
                        break;
                    }
                    if (_frames < 60) break;
                    if (_frames == 60)
                    {
                        _r.Append($"pacote: {_pacote}, permissão gravada {Pacotes.Permissao(_pacote)}\n");
                        if (_pacote.Estado == EstadoDoPacote.AguardandoPermissao)
                        {
                            Checar("pergunta de permissão no visual da interface", Confirmacao.DesenhadaPorOutroMod && Confirmacao.Atual == _pacote && PermissaoScripts.Diagnostico().Contains(_pacote.Nome));
                            Print("permissao");
                        }
                        else _r.Append("(já havia decisão gravada para este pacote: sem pergunta)\n");
                    }
                    if (_frames == 70)
                    {
                        Pacotes.Permitir(_pacote);
                        Proxima();
                    }
                    break;

                case 4:
                    if (_frames == 60)
                    {
                        Checar($"permitido, o script do ônibus roda ({_pacote}, {_pacote.QuantosScripts} script(s))", _pacote.Ativo);
                        Checar("atalho do pacote registrado", PBSLoaderCommonUtils.Entrada.Atalhos.Achar(_pacote.Id, "Alerta") != null);
                        TelaMods.Abrir("PBSU.Scripts");
                    }
                    if (_frames == 120) { Print("scripts"); }
                    if (_frames == 130) { TelaMods.Fechar(); Proxima(); }
                    break;

                case 5: // bloquear desliga na hora
                    if (_frames == 1) Pacotes.Revogar(_pacote);
                    if (_frames == 30)
                    {
                        Checar($"bloquear desliga o pacote ({_pacote})", !_pacote.Ativo && _pacote.Estado == EstadoDoPacote.Recusado && Pacotes.Permissao(_pacote) == Decisao.SempreRecusar);
                        Pacotes.Permitir(_pacote); // devolve como estava para o próximo teste
                    }
                    if (_frames == 60)
                    {
                        Checar($"permitir de novo reativa ({_pacote})", _pacote.Ativo);
                        Proxima();
                    }
                    break;

                case 6:
                    TelaCheiaPorQuadro();
                    break;

                case 7:
                    _r.Append("\n[painéis]\n").Append(Paineis.Diagnostico());
                    _r.Append("[cartões]\n").Append(Hud.Diagnostico());
                    _r.Append(_falhas == 0 ? "\nRESULTADO: tudo certo\n" : $"\nRESULTADO: {_falhas} falha(s)\n");
                    try
                    {
                        Directory.CreateDirectory(Dir);
                        File.WriteAllText(Path.Combine(Dir, "teste_sdk.txt"), _r.ToString());
                    }
                    catch (Exception e) { MelonLogger.Warning("[TesteSdk] " + e.Message); }
                    MelonLogger.Msg("[TesteSdk] " + (_falhas == 0 ? "tudo certo" : _falhas + " falha(s)"));
                    _ativo = false;
                    if (Environment.CommandLine.Contains("--pbsloadercommoninterface-sair")) Application.Quit();
                    break;
            }
        }
    }
}
