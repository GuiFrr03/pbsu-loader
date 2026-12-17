using UnityEngine;
using UnityEngine.UI;

namespace PBSLoaderCommonInterface
{
    // Aviso de projeto da comunidade, em tela cheia, quando o menu principal aparece pela primeira vez na sessão
    // (logo depois da abertura do jogo). Mostra de novo a cada vez que o jogo abre, de propósito: quem chega por um
    // clone ou um vídeo precisa ver que o PBSLoader não é da MEP e não tem versão para celular.
    internal static class CommunityNoticeScreen
    {
        internal const string DiscordUrl = "https://discord.gg/ZwFQaFtxYv";
        internal const string FacebookUrl = "https://web.facebook.com/groups/1424036196559314";

        internal const string Title = "Aviso";
        internal const string AffiliationText =
            "O PBSLoader é um projeto da comunidade, feito por fãs. Não tem qualquer ligação ou afiliação com a MEP.";
        internal const string MobileText =
            "Não existe versão do PBSLoader para celular. Ele roda só no PC; um aplicativo para celular com esse nome não é nosso.";

        static GameObject _canvas;
        static bool _shownThisSession;
        static int _closedAtFrame = -1;

        internal static bool IsOpen => _canvas != null && !_canvas.WasCollected && _canvas.activeSelf;

        // A tecla que fecha o aviso não pode chegar, no mesmo quadro, à janela de atualização que pode estar por baixo.
        internal static bool Busy => IsOpen || _closedAtFrame == Time.frameCount;

        internal static void ShowOnce()
        {
            // O tour de inspeção fotografa e clica no menu: o aviso por cima estragaria as duas coisas.
            if (_shownThisSession || Inspecao.Ativa) return;
            _shownThisSession = true;
            Build();
            MelonLoader.MelonLogger.Msg("[Aviso] aviso da comunidade aberto");
        }

        internal static void Update()
        {
            PBSLoaderCommonUtils.Entrada.Mouse.Soltar("AvisoComunidade", IsOpen);
            if (!IsOpen) return;
            if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) || Input.GetKeyDown(KeyCode.Escape))
                Close("tecla");
        }

        internal static void Close(string reason)
        {
            if (!IsOpen) return;
            MelonLoader.MelonLogger.Msg("[Aviso] aviso da comunidade fechado (" + reason + ")");
            if (_canvas != null && !_canvas.WasCollected) Object.Destroy(_canvas);
            _canvas = null;
            _closedAtFrame = Time.frameCount;
        }

        static void OpenLink(string url)
        {
            MelonLoader.MelonLogger.Msg("[Aviso] abrindo " + url);
            Application.OpenURL(url);
        }

        static void Build()
        {
            Theme.Carregar();
            _canvas = new GameObject("PBSLoaderCommonInterface_AvisoComunidade") { layer = 5 };
            Object.DontDestroyOnLoad(_canvas);
            var cv = _canvas.AddComponent<Canvas>();
            cv.renderMode = RenderMode.ScreenSpaceOverlay;
            cv.sortingOrder = 940; // acima do menu Mods (900); abaixo da transição (950) e do carregamento (1000)
            var sc = _canvas.AddComponent<CanvasScaler>();
            sc.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            sc.referenceResolution = new Vector2(1920, 1080);
            sc.matchWidthOrHeight = 0.5f;
            _canvas.AddComponent<GraphicRaycaster>();

            var root = Kit.Encher(Kit.Novo("Aviso", _canvas.transform));
            Kit.Atmosfera(root);

            var column = Kit.Ancorar(Kit.Novo("Conteudo", root), new Vector2(0.5f, 0.5f), new Vector2(0, 40), new Vector2(880, 0));
            Kit.Coluna(column, 22, 0, TextAnchor.MiddleCenter);
            column.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            Kit.Tam(Kit.Icone(column, Ico.Alerta, 56, Theme.AcentoVivo), -1, 64);
            var title = Kit.Texto(column, Title, Theme.TamDisplay + 14, Theme.Texto, true, TextAnchor.MiddleCenter);
            Kit.Tam(title, -1, 64);
            Kit.Paragrafo(column, AffiliationText, 22, Theme.Texto).alignment = TextAnchor.MiddleCenter;
            Kit.Paragrafo(column, MobileText, 18).alignment = TextAnchor.MiddleCenter;
            Kit.Espaco(column, 8);
            var actions = Kit.Novo("Acoes", column);
            Kit.Linha(actions, 0, 0, TextAnchor.MiddleCenter);
            Kit.Tam(actions, -1, 48);
            Kit.Tam(Kit.NovoBotao(actions, "Continuar", Ico.Avancar, Estilo.Primario, () => Close("botão"), 48, 16, TextAnchor.MiddleCenter).btn, 260, 48);

            var support = Kit.Ancorar(Kit.Novo("Suporte", root), new Vector2(0.5f, 0f), new Vector2(0, 56), new Vector2(880, 0));
            Kit.Coluna(support, 12, 0, TextAnchor.LowerCenter);
            support.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var label = Kit.Rotulo(support, "Grupos de suporte", 13);
            label.alignment = TextAnchor.MiddleCenter;
            Kit.Tam(label, -1, 18);
            var links = Kit.Novo("Links", support);
            Kit.Linha(links, 12, 0, TextAnchor.MiddleCenter);
            Kit.Tam(links, -1, 40);
            Kit.Tam(Kit.NovoBotao(links, "Discord", Ico.Link, Estilo.Secundario, () => OpenLink(DiscordUrl), 40, 13, TextAnchor.MiddleCenter).btn, 200, 40);
            Kit.Tam(Kit.NovoBotao(links, "Facebook", Ico.Link, Estilo.Secundario, () => OpenLink(FacebookUrl), 40, 13, TextAnchor.MiddleCenter).btn, 200, 40);

            Anim.EntrarTela(root, 0f, 0.4f);
        }
    }
}
