using System;
using System.Collections.Generic;
using PBSLoaderCommonInterface;
using PBSLoaderCommonMultiplayer.Protocol;
using PBSLoaderCommonMultiplayer.Protocol.Messages;
using PBSLoaderCommonMultiplayer.Protocol.Validation;
using PBSLoaderCommonUtils;
using PBSLoaderCommonUtils.Entrada;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Chat multiplayer posicionado ao lado direito do radar (canto inferior esquerdo, 272..692 x 24..286 em 1080p).
    /// Em repouso mostra apenas mensagens recentes sem roubar cliques; ao apertar o atalho (padrão T), abre o histórico
    /// rolável e o campo de texto já com foco, com os comandos do ônibus (Rewired e teclas lidas direto) cortados até
    /// enviar (Enter) ou fechar (Esc).
    /// </summary>
    internal sealed class ChatHud : IDisposable
    {
        const string InputOwner = "MultiplayerChat";
        const int MaxHistory = 60;
        const float IdleMessageDuration = 12f;
        const float IdleFadeDuration = 2.5f;

        // Alinhado exatamente ao lado direito do Radar (x=24..260, y=24..286 em 1080p).
        const float PosX = 272f;
        const float PosY = 24f;
        const float Width = 420f;
        const float Height = 262f;

        static readonly Color PanelBg = new(0.063f, 0.067f, 0.086f, 0.90f);
        static readonly Color HeaderBg = new(0.118f, 0.125f, 0.153f, 0.95f);
        static readonly Color IdleRowBg = new(0.063f, 0.067f, 0.086f, 0.72f);
        static readonly Color InputBg = new(0.055f, 0.059f, 0.075f, 0.98f);
        static readonly Color BorderColor = new(0.169f, 0.176f, 0.204f, 1f);
        static readonly Color AccentRed = new(0.839f, 0.000f, 0.184f, 1f);
        static readonly Color SelfColor = new(1.000f, 0.722f, 0.110f, 1f);
        static readonly Color PeerColor = new(0.950f, 0.955f, 0.970f, 1f);
        static readonly Color SystemColor = new(1.000f, 0.502f, 0.502f, 1f);
        static readonly Color MutedText = new(0.620f, 0.640f, 0.680f, 1f);

        sealed class Entry
        {
            public Entry(string formattedText, Color accent, float receivedAt)
            {
                FormattedText = formattedText;
                Accent = accent;
                ReceivedAt = receivedAt;
            }

            public string FormattedText { get; }
            public Color Accent { get; }
            public float ReceivedAt { get; }
            public GameObject? RowGo;
            public CanvasGroup? RowGroup;
            public Image? RowBg;
        }

        readonly Func<bool> _isInMatch;
        readonly Func<bool> _isEnabled;
        readonly Action<string> _onSend;
        readonly List<Entry> _entries = new();

        GameObject? _canvas;
        Font? _displayFont;
        Font? _bodyFont;
        CanvasGroup? _rootGroup;
        Image? _frameBg;
        Outline? _frameOutline;
        GameObject? _headerGo;
        GameObject? _inputBarGo;
        ScrollRect? _scroll;
        RectTransform? _contentRt;
        InputField? _input;
        Text? _placeholderText;

        bool _composing;
        // A tecla que abriu o chat (T) pode cair no campo no mesmo quadro em que ele ganha foco; ela é apagada no seguinte.
        int _openedFrame = -1;
        bool _scrollToBottom;
        GameObject? _ownEventSystem;
        // Ao recuperar o foco o InputField seleciona todo o texto; o cursor volta para o fim no quadro seguinte.
        bool _restoreCaret;

        internal ChatHud(Func<bool> isInMatch, Func<bool> isEnabled, Action<string> onSend)
        {
            _isInMatch = isInMatch;
            _isEnabled = isEnabled;
            _onSend = onSend;
            Shortcut = Atalhos.Registrar(
                PBSLoaderCommonMultiplayerMod.ModName,
                "Chat",
                "Chat multiplayer",
                "T",
                OnShortcutPressed,
                "Abre o chat para enviar mensagens durante uma partida multiplayer");
        }

        internal Atalho Shortcut { get; }

        internal bool IsComposing => _composing;

        internal void Clear()
        {
            CloseComposer();
            foreach (Entry entry in _entries)
            {
                if (entry.RowGo != null && !entry.RowGo.WasCollected)
                    UnityEngine.Object.Destroy(entry.RowGo);
            }
            _entries.Clear();
        }

        internal void AddMessage(ChatMessage msg, ushort ownPlayerId)
        {
            string safeText = EscapeRichText(msg.Text);
            string formatted;
            Color accent;
            if (msg.Kind == ChatKind.System)
            {
                formatted = $"<color=#FF8080><i>{safeText}</i></color>";
                accent = SystemColor;
            }
            else
            {
                bool isSelf = msg.SenderId != 0 && msg.SenderId == ownPlayerId;
                string safeName = EscapeRichText(string.IsNullOrWhiteSpace(msg.SenderName) ? "Jogador" : msg.SenderName);
                string nameHex = isSelf ? "#FFB81C" : "#FFFFFF";
                formatted = $"<color={nameHex}><b>{safeName}:</b></color> {safeText}";
                accent = isSelf ? SelfColor : PeerColor;
            }

            var entry = new Entry(formatted, accent, Time.unscaledTime);
            _entries.Add(entry);
            while (_entries.Count > MaxHistory)
            {
                Entry oldest = _entries[0];
                _entries.RemoveAt(0);
                if (oldest.RowGo != null && !oldest.RowGo.WasCollected)
                    UnityEngine.Object.Destroy(oldest.RowGo);
            }

            if (_contentRt != null && !_contentRt.WasCollected)
                AttachRow(entry);
            _scrollToBottom = true;
        }

        internal void Tick()
        {
            bool canShow = Sdk.Fase == Fase.Dirigindo && _isInMatch() && _isEnabled() && !Telas.AlgumaAberta;
            if (!canShow)
            {
                if (_composing) CloseComposer();
                if (_canvas != null && !_canvas.WasCollected && _canvas.activeSelf) _canvas.SetActive(false);
                ReleaseInput();
                return;
            }

            EnsureBuilt();
            if (!_canvas!.activeSelf) _canvas.SetActive(true);

            if (_composing)
            {
                Teclado.BloquearTeclasDiretas(InputOwner, true);
                Mouse.Soltar(InputOwner, true);
                HandleComposerKeys();
            }
            else
            {
                ReleaseInput();
            }

            UpdateVisualState();

            if (_scrollToBottom && _scroll != null && !_scroll.WasCollected)
            {
                _scrollToBottom = false;
                if (_contentRt != null && !_contentRt.WasCollected)
                    LayoutRebuilder.ForceRebuildLayoutImmediate(_contentRt);
                _scroll.verticalNormalizedPosition = 0f;
            }
        }

        void OnShortcutPressed()
        {
            if (_composing) return;
            if (Sdk.Fase != Fase.Dirigindo || !_isInMatch() || !_isEnabled() || Telas.AlgumaAberta) return;
            OpenComposer();
        }

        void OpenComposer()
        {
            EnsureBuilt();
            _composing = true;
            _openedFrame = Time.frameCount;
            _scrollToBottom = true;
            if (_input != null && !_input.WasCollected) _input.text = "";
            ApplyComposerChrome(true);
            Teclado.BloquearTeclasDiretas(InputOwner, true);
            Mouse.Soltar(InputOwner, true);
            Focus();
        }

        // Sem EventSystem na cena o InputField não ganha foco e as letras iam para o ônibus.
        void Focus()
        {
            if (_input == null || _input.WasCollected) return;
            // Só cria um se a cena não tiver nenhum, nem desligado; ele some ao fechar o chat, para não sobrar no menu.
            if (EventSystem.current == null && UnityEngine.Object.FindObjectOfType<EventSystem>(true) == null)
            {
                _ownEventSystem = new GameObject("PBSLoaderCommonMultiplayer_EventSystem");
                _ownEventSystem.AddComponent<EventSystem>();
                _ownEventSystem.AddComponent<StandaloneInputModule>();
                EventSystem.current = _ownEventSystem.GetComponent<EventSystem>();
            }
            EventSystem.current?.SetSelectedGameObject(_input.gameObject);
            _input.Select();
            _input.ActivateInputField();
        }

        void CloseComposer()
        {
            if (!_composing) return;
            _composing = false;
            _openedFrame = -1;
            _restoreCaret = false;
            if (_input != null && !_input.WasCollected)
            {
                _input.text = "";
                _input.DeactivateInputField();
            }
            if (EventSystem.current != null && _input != null && !_input.WasCollected
                && EventSystem.current.currentSelectedGameObject == _input.gameObject)
            {
                EventSystem.current.SetSelectedGameObject(null);
            }
            ApplyComposerChrome(false);
            ReleaseInput();
            DestroyOwnEventSystem();
        }

        void DestroyOwnEventSystem()
        {
            if (_ownEventSystem != null && !_ownEventSystem.WasCollected) UnityEngine.Object.Destroy(_ownEventSystem);
            _ownEventSystem = null;
        }

        void HandleComposerKeys()
        {
            if (Teclado.TeclaDesceu(KeyCode.Escape))
            {
                CloseComposer();
                return;
            }
            if (_input == null || _input.WasCollected) return;

            if (_openedFrame >= 0 && Time.frameCount > _openedFrame)
            {
                if (Time.frameCount - _openedFrame <= 2) _input.text = "";
                else _openedFrame = -1;
            }
            // Um clique em outro lugar ou um script do jogo pode tirar o foco; quem está digitando não deve perder o campo.
            if (_restoreCaret && _input.isFocused)
            {
                _restoreCaret = false;
                int end = _input.text.Length;
                _input.caretPosition = end;
                _input.selectionAnchorPosition = end;
                _input.selectionFocusPosition = end;
            }
            if (!_input.isFocused)
            {
                Focus();
                _restoreCaret = _input.text.Length > 0;
            }

            if (Teclado.TeclaDesceu(KeyCode.Return) || Teclado.TeclaDesceu(KeyCode.KeypadEnter))
            {
                string raw = _input != null && !_input.WasCollected ? _input.text : "";
                string? normalized = TextRules.NormalizeChatMessage(raw);
                CloseComposer();
                if (normalized != null) _onSend(normalized);
            }
        }

        void UpdateVisualState()
        {
            float now = Time.unscaledTime;
            bool anyVisible = _composing;

            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                if (e.RowGo == null || e.RowGo.WasCollected) continue;

                if (_composing)
                {
                    if (!e.RowGo.activeSelf) e.RowGo.SetActive(true);
                    if (e.RowGroup != null) e.RowGroup.alpha = 1f;
                    if (e.RowBg != null) e.RowBg.color = new Color(0f, 0f, 0f, 0f);
                }
                else
                {
                    float age = now - e.ReceivedAt;
                    bool show = age < IdleMessageDuration;
                    if (e.RowGo.activeSelf != show) e.RowGo.SetActive(show);
                    if (!show) continue;
                    anyVisible = true;
                    float fadeStart = IdleMessageDuration - IdleFadeDuration;
                    float alpha = age <= fadeStart ? 1f : Mathf.Clamp01(1f - (age - fadeStart) / IdleFadeDuration);
                    if (e.RowGroup != null) e.RowGroup.alpha = alpha;
                    if (e.RowBg != null) e.RowBg.color = IdleRowBg;
                }
            }

            if (_rootGroup != null && !_rootGroup.WasCollected)
            {
                _rootGroup.alpha = anyVisible ? 1f : 0f;
                _rootGroup.blocksRaycasts = _composing;
                _rootGroup.interactable = _composing;
            }
        }

        void ApplyComposerChrome(bool open)
        {
            if (_frameBg != null && !_frameBg.WasCollected)
                _frameBg.color = open ? PanelBg : new Color(0f, 0f, 0f, 0f);
            if (_frameOutline != null && !_frameOutline.WasCollected)
                _frameOutline.enabled = open;
            if (_headerGo != null && !_headerGo.WasCollected)
                _headerGo.SetActive(open);
            if (_inputBarGo != null && !_inputBarGo.WasCollected)
                _inputBarGo.SetActive(open);
            if (_scroll != null && !_scroll.WasCollected)
                _scroll.enabled = open;
        }

        void ReleaseInput()
        {
            Teclado.BloquearTeclasDiretas(InputOwner, false);
            Mouse.Soltar(InputOwner, false);
        }

        void EnsureBuilt()
        {
            bool fontsAlive = _bodyFont != null && !_bodyFont.WasCollected;
            if (_canvas != null && !_canvas.WasCollected && fontsAlive) return;
            if (_canvas != null && !_canvas.WasCollected)
            {
                UnityEngine.Object.Destroy(_canvas);
                _canvas = null;
            }

            _displayFont = UiFonts.CreateOsFont(new[] { "Bahnschrift SemiBold Condensed", "Bahnschrift", "Segoe UI", "Arial" }, 20)
                ?? Resources.GetBuiltinResource<Font>("Arial.ttf");
            _bodyFont = UiFonts.CreateOsFont(new[] { "Bahnschrift", "Segoe UI", "Arial" }, 18)
                ?? _displayFont;

            _canvas = new GameObject("PBSLoaderCommonMultiplayer_Chat") { layer = 5 };
            UnityEngine.Object.DontDestroyOnLoad(_canvas);
            var canvas = _canvas.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 485;
            var scaler = _canvas.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            _canvas.AddComponent<GraphicRaycaster>();

            // Caixa principal alinhada à direita do Radar.
            var boxGo = new GameObject("ChatBox");
            boxGo.transform.SetParent(_canvas.transform, false);
            var boxRt = boxGo.AddComponent<RectTransform>();
            boxRt.anchorMin = Vector2.zero;
            boxRt.anchorMax = Vector2.zero;
            boxRt.pivot = Vector2.zero;
            boxRt.anchoredPosition = new Vector2(PosX, PosY);
            boxRt.sizeDelta = new Vector2(Width, Height);

            _rootGroup = boxGo.AddComponent<CanvasGroup>();
            _frameBg = boxGo.AddComponent<Image>();
            _frameBg.color = new Color(0f, 0f, 0f, 0f);
            _frameBg.raycastTarget = true;
            _frameOutline = boxGo.AddComponent<Outline>();
            _frameOutline.effectColor = BorderColor;
            _frameOutline.effectDistance = new Vector2(1f, -1f);
            _frameOutline.enabled = false;

            // Cabeçalho (visível só quando aberto).
            _headerGo = new GameObject("Cabecalho");
            _headerGo.transform.SetParent(boxRt, false);
            var headerRt = _headerGo.AddComponent<RectTransform>();
            headerRt.anchorMin = new Vector2(0f, 1f);
            headerRt.anchorMax = new Vector2(1f, 1f);
            headerRt.pivot = new Vector2(0.5f, 1f);
            headerRt.anchoredPosition = Vector2.zero;
            headerRt.sizeDelta = new Vector2(0f, 26f);
            var headerBg = _headerGo.AddComponent<Image>();
            headerBg.color = HeaderBg;
            headerBg.raycastTarget = false;

            var accentGo = new GameObject("Marca");
            accentGo.transform.SetParent(headerRt, false);
            var accentRt = accentGo.AddComponent<RectTransform>();
            accentRt.anchorMin = Vector2.zero;
            accentRt.anchorMax = new Vector2(0f, 1f);
            accentRt.pivot = new Vector2(0f, 0.5f);
            accentRt.sizeDelta = new Vector2(3f, 0f);
            accentGo.AddComponent<Image>().color = AccentRed;

            var titleGo = new GameObject("Titulo");
            titleGo.transform.SetParent(headerRt, false);
            var titleRt = titleGo.AddComponent<RectTransform>();
            titleRt.anchorMin = Vector2.zero;
            titleRt.anchorMax = Vector2.one;
            titleRt.offsetMin = new Vector2(10f, 0f);
            titleRt.offsetMax = new Vector2(-10f, 0f);
            var titleTxt = titleGo.AddComponent<Text>();
            titleTxt.font = _displayFont;
            titleTxt.fontSize = 12;
            titleTxt.fontStyle = FontStyle.Bold;
            titleTxt.alignment = TextAnchor.MiddleLeft;
            titleTxt.color = Color.white;
            titleTxt.text = "CHAT MULTIPLAYER";
            titleTxt.raycastTarget = false;

            var hintGo = new GameObject("Dica");
            hintGo.transform.SetParent(headerRt, false);
            var hintRt = hintGo.AddComponent<RectTransform>();
            hintRt.anchorMin = Vector2.zero;
            hintRt.anchorMax = Vector2.one;
            hintRt.offsetMin = new Vector2(10f, 0f);
            hintRt.offsetMax = new Vector2(-10f, 0f);
            var hintTxt = hintGo.AddComponent<Text>();
            hintTxt.font = _bodyFont;
            hintTxt.fontSize = 11;
            hintTxt.alignment = TextAnchor.MiddleRight;
            hintTxt.color = MutedText;
            hintTxt.text = "Enter enviar · Esc fechar";
            hintTxt.raycastTarget = false;

            // Área de rolagem das mensagens (entre o cabeçalho e o campo de texto).
            var scrollGo = new GameObject("Mensagens");
            scrollGo.transform.SetParent(boxRt, false);
            var scrollRt = scrollGo.AddComponent<RectTransform>();
            scrollRt.anchorMin = Vector2.zero;
            scrollRt.anchorMax = Vector2.one;
            scrollRt.offsetMin = new Vector2(6f, 44f);
            scrollRt.offsetMax = new Vector2(-6f, -30f);
            scrollGo.AddComponent<RectMask2D>();
            var scrollBg = scrollGo.AddComponent<Image>();
            scrollBg.color = new Color(0f, 0f, 0f, 0.001f);

            _scroll = scrollGo.AddComponent<ScrollRect>();
            _scroll.horizontal = false;
            _scroll.vertical = true;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _scroll.scrollSensitivity = 24f;
            _scroll.viewport = scrollRt;

            var contentGo = new GameObject("Conteudo");
            contentGo.transform.SetParent(scrollRt, false);
            _contentRt = contentGo.AddComponent<RectTransform>();
            _contentRt.anchorMin = new Vector2(0f, 0f);
            _contentRt.anchorMax = new Vector2(1f, 0f);
            _contentRt.pivot = new Vector2(0.5f, 0f);
            _contentRt.anchoredPosition = Vector2.zero;
            _contentRt.sizeDelta = Vector2.zero;

            var vlg = contentGo.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 4f;
            vlg.childAlignment = TextAnchor.LowerLeft;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var fitter = contentGo.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _scroll.content = _contentRt;

            // Barra de digitação no rodapé do chat.
            _inputBarGo = new GameObject("Entrada");
            _inputBarGo.transform.SetParent(boxRt, false);
            var inputBarRt = _inputBarGo.AddComponent<RectTransform>();
            inputBarRt.anchorMin = new Vector2(0f, 0f);
            inputBarRt.anchorMax = new Vector2(1f, 0f);
            inputBarRt.pivot = new Vector2(0.5f, 0f);
            inputBarRt.anchoredPosition = new Vector2(0f, 6f);
            inputBarRt.sizeDelta = new Vector2(-12f, 34f);

            var inputBgImg = _inputBarGo.AddComponent<Image>();
            inputBgImg.color = InputBg;
            var inputOutline = _inputBarGo.AddComponent<Outline>();
            inputOutline.effectColor = new Color(0.275f, 0.286f, 0.318f, 1f);
            inputOutline.effectDistance = new Vector2(1f, -1f);

            var textGo = new GameObject("Texto");
            textGo.transform.SetParent(inputBarRt, false);
            var textRt = textGo.AddComponent<RectTransform>();
            textRt.anchorMin = Vector2.zero;
            textRt.anchorMax = Vector2.one;
            textRt.offsetMin = new Vector2(10f, 4f);
            textRt.offsetMax = new Vector2(-10f, -4f);
            var inputText = textGo.AddComponent<Text>();
            inputText.font = _bodyFont;
            inputText.fontSize = 13;
            inputText.alignment = TextAnchor.MiddleLeft;
            inputText.color = Color.white;
            inputText.supportRichText = false;

            var phGo = new GameObject("Placeholder");
            phGo.transform.SetParent(inputBarRt, false);
            var phRt = phGo.AddComponent<RectTransform>();
            phRt.anchorMin = Vector2.zero;
            phRt.anchorMax = Vector2.one;
            phRt.offsetMin = new Vector2(10f, 4f);
            phRt.offsetMax = new Vector2(-10f, -4f);
            _placeholderText = phGo.AddComponent<Text>();
            _placeholderText.font = _bodyFont;
            _placeholderText.fontSize = 13;
            _placeholderText.fontStyle = FontStyle.Italic;
            _placeholderText.alignment = TextAnchor.MiddleLeft;
            _placeholderText.color = MutedText;
            _placeholderText.text = "Digite uma mensagem…";
            _placeholderText.raycastTarget = false;

            _input = _inputBarGo.AddComponent<InputField>();
            _input.targetGraphic = inputBgImg;
            _input.textComponent = inputText;
            _input.placeholder = _placeholderText;
            _input.characterLimit = ProtocolLimits.MaxChatChars;
            _input.lineType = InputField.LineType.SingleLine;
            _input.selectionColor = new Color(0.839f, 0.000f, 0.184f, 0.38f);
            _input.caretColor = Color.white;

            // Reconstrói linhas já existentes no histórico se o Canvas foi recriado.
            foreach (Entry entry in _entries)
                AttachRow(entry);

            ApplyComposerChrome(_composing);
        }

        void AttachRow(Entry entry)
        {
            if (_contentRt == null || _contentRt.WasCollected) return;
            var rowGo = new GameObject("Msg");
            rowGo.transform.SetParent(_contentRt, false);
            var rowBg = rowGo.AddComponent<Image>();
            rowBg.color = _composing ? new Color(0f, 0f, 0f, 0f) : IdleRowBg;
            rowBg.raycastTarget = false;
            var rowGroup = rowGo.AddComponent<CanvasGroup>();

            var barGo = new GameObject("Barra");
            barGo.transform.SetParent(rowGo.transform, false);
            var barRt = barGo.AddComponent<RectTransform>();
            barRt.anchorMin = Vector2.zero;
            barRt.anchorMax = new Vector2(0f, 1f);
            barRt.pivot = new Vector2(0f, 0.5f);
            barRt.sizeDelta = new Vector2(2f, 0f);
            barGo.AddComponent<LayoutElement>().ignoreLayout = true;
            var barImg = barGo.AddComponent<Image>();
            barImg.color = entry.Accent;
            barImg.raycastTarget = false;

            var layout = rowGo.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset { left = 8, top = 3, bottom = 3 };
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            var txtGo = new GameObject("Texto");
            txtGo.transform.SetParent(rowGo.transform, false);
            var txt = txtGo.AddComponent<Text>();
            txt.font = _bodyFont;
            txt.fontSize = 13;
            txt.alignment = TextAnchor.MiddleLeft;
            txt.horizontalOverflow = HorizontalWrapMode.Wrap;
            txt.verticalOverflow = VerticalWrapMode.Overflow;
            txt.supportRichText = true;
            txt.color = new Color(0.92f, 0.93f, 0.95f, 1f);
            txt.text = entry.FormattedText;
            txt.raycastTarget = false;

            entry.RowGo = rowGo;
            entry.RowGroup = rowGroup;
            entry.RowBg = rowBg;
        }

        static string EscapeRichText(string value) =>
            string.IsNullOrEmpty(value) ? "" : value.Replace("<", "<\u200B");

        public void Dispose()
        {
            Clear();
            ReleaseInput();
            if (_canvas != null && !_canvas.WasCollected)
                UnityEngine.Object.Destroy(_canvas);
            _canvas = null;
            DestroyOwnEventSystem();
        }
    }
}
