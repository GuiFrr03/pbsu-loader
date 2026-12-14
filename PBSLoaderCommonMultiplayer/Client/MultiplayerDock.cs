using System;
using PBSLoaderCommonInterface;
using PBSLoaderCommonUtils;
using UnityEngine;
using UnityEngine.UI;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Atalhos discretos na borda esquerda (meio da tela, espelhando o chevron da carroceria na direita) durante uma
    /// partida multiplayer: um clique abre a troca de ônibus/pintura ou o painel de jogadores.
    /// Semi-opacos em repouso (45%) e opacos no hover com dica à direita, na mesma paleta da interface.
    /// </summary>
    internal sealed class MultiplayerDock : IDisposable
    {
        static readonly Color PanelColor = new(0.086f, 0.090f, 0.110f, 1f);
        static readonly Color HoverColor = new(0.145f, 0.153f, 0.184f, 1f);
        static readonly Color BorderColor = new(0.169f, 0.176f, 0.204f, 1f);
        static readonly Color AccentColor = new(0.839f, 0.000f, 0.184f, 1f);
        static readonly Color TooltipBg = new(0.067f, 0.071f, 0.086f, 0.96f);

        const float ButtonSize = 44f;
        const float ButtonSpacing = 8f;
        const float EdgeMargin = 24f;

        sealed class DockButton
        {
            public DockButton(RectTransform rect, CanvasGroup group, Image background, Image accentBar, Text iconText,
                GameObject tooltip, RectTransform tooltipRect, Text tooltipLabel)
            {
                Rect = rect;
                Group = group;
                Background = background;
                AccentBar = accentBar;
                IconText = iconText;
                Tooltip = tooltip;
                TooltipRect = tooltipRect;
                TooltipLabel = tooltipLabel;
            }

            public RectTransform Rect { get; }
            public CanvasGroup Group { get; }
            public Image Background { get; }
            public Image AccentBar { get; }
            public Text IconText { get; }
            public GameObject Tooltip { get; }
            public RectTransform TooltipRect { get; }
            public Text TooltipLabel { get; }
            public float Hover;
        }

        readonly Func<bool> _isInMatch;
        readonly Func<bool> _isPlayersOpen;
        readonly Func<string> _playersTooltip;
        readonly Action _onSwitchVehicle;
        readonly Action _onTogglePlayers;

        GameObject? _canvas;
        Font? _iconFont;
        Font? _textFont;
        DockButton? _busButton;
        DockButton? _playersButton;

        internal MultiplayerDock(Func<bool> isInMatch, Func<bool> isPlayersOpen, Action onSwitchVehicle, Action onTogglePlayers, Func<string>? playersTooltip = null)
        {
            _isInMatch = isInMatch;
            _isPlayersOpen = isPlayersOpen;
            _onSwitchVehicle = onSwitchVehicle;
            _onTogglePlayers = onTogglePlayers;
            _playersTooltip = playersTooltip ?? (() => $"Sessão Multiplayer ({PlayersPanel.Shortcut})");
        }

        internal void Tick()
        {
            bool visible = Sdk.Fase == Fase.Dirigindo && _isInMatch() && !Telas.AlgumaAberta;
            if (!visible)
            {
                if (_canvas != null && !_canvas.WasCollected && _canvas.activeSelf) _canvas.SetActive(false);
                return;
            }

            EnsureBuilt();
            bool reopened = !_canvas!.activeSelf;
            if (reopened)
            {
                _canvas.SetActive(true);
                RefreshText(_busButton);
                RefreshText(_playersButton);
            }

            Vector2 mouse = Input.mousePosition;
            float dt = Math.Min(0.1f, Time.unscaledDeltaTime);
            UpdateButton(_busButton, mouse, dt, active: false);
            UpdateButton(_playersButton, mouse, dt, active: _isPlayersOpen(), dynamicTooltip: _playersTooltip());
        }

        static void RefreshText(DockButton? btn)
        {
            if (btn == null) return;
            if (btn.IconText != null && !btn.IconText.WasCollected) btn.IconText.SetAllDirty();
            if (btn.TooltipLabel != null && !btn.TooltipLabel.WasCollected) btn.TooltipLabel.SetAllDirty();
        }

        static void UpdateButton(DockButton? btn, Vector2 mouse, float dt, bool active, string? dynamicTooltip = null)
        {
            if (btn == null || btn.Rect == null || btn.Rect.WasCollected) return;
            bool over = RectTransformUtility.RectangleContainsScreenPoint(btn.Rect, mouse, null);
            btn.Hover = Mathf.MoveTowards(btn.Hover, over ? 1f : 0f, dt * 8f);
            btn.Group.alpha = active ? 1f : Mathf.Lerp(0.45f, 1f, btn.Hover);
            btn.Background.color = Color.Lerp(PanelColor, HoverColor, active ? 1f : btn.Hover);
            if (btn.AccentBar.gameObject.activeSelf != (active || over))
                btn.AccentBar.gameObject.SetActive(active || over);
            if (dynamicTooltip != null && btn.TooltipLabel != null && !btn.TooltipLabel.WasCollected && btn.TooltipLabel.text != dynamicTooltip)
            {
                btn.TooltipLabel.text = dynamicTooltip;
                if (over && btn.TooltipRect != null && !btn.TooltipRect.WasCollected) LayoutRebuilder.ForceRebuildLayoutImmediate(btn.TooltipRect);
            }
            if (btn.Tooltip.activeSelf != over)
            {
                btn.Tooltip.SetActive(over);
                if (over)
                {
                    if (btn.TooltipLabel != null && !btn.TooltipLabel.WasCollected) btn.TooltipLabel.SetAllDirty();
                    if (btn.TooltipRect != null && !btn.TooltipRect.WasCollected) LayoutRebuilder.ForceRebuildLayoutImmediate(btn.TooltipRect);
                }
            }
        }

        void EnsureBuilt()
        {
            bool fontsAlive = (_textFont != null && !_textFont.WasCollected);
            if (_canvas != null && !_canvas.WasCollected && fontsAlive) return;
            if (_canvas != null && !_canvas.WasCollected)
            {
                UnityEngine.Object.Destroy(_canvas);
                _canvas = null;
            }

            _iconFont = UiFonts.CreateOsFont(new[] { "Segoe Fluent Icons", "Segoe MDL2 Assets" }, 24);
            _textFont = UiFonts.CreateOsFont(new[] { "Bahnschrift", "Segoe UI", "Arial" }, 20)
                ?? Resources.GetBuiltinResource<Font>("Arial.ttf");

            _canvas = new GameObject("PBSLoaderCommonMultiplayer_Dock") { layer = 5 };
            UnityEngine.Object.DontDestroyOnLoad(_canvas);
            var canvas = _canvas.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 490;
            var scaler = _canvas.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            _canvas.AddComponent<GraphicRaycaster>();

            var containerGo = new GameObject("Atalhos");
            containerGo.transform.SetParent(_canvas.transform, false);
            var container = containerGo.AddComponent<RectTransform>();
            container.anchorMin = new Vector2(0f, 0.5f);
            container.anchorMax = new Vector2(0f, 0.5f);
            container.pivot = new Vector2(0f, 0.5f);
            container.anchoredPosition = new Vector2(EdgeMargin, 0f);
            container.sizeDelta = new Vector2(ButtonSize, ButtonSize * 2f + ButtonSpacing);

            _busButton = CreateButton(container, "TrocarOnibus", Icones.Onibus, "BUS", "Trocar ônibus / pintura",
                yOffset: (ButtonSize + ButtonSpacing) * 0.5f, _onSwitchVehicle);
            _playersButton = CreateButton(container, "Jogadores", Icones.Pessoas, "MP", _playersTooltip(),
                yOffset: -(ButtonSize + ButtonSpacing) * 0.5f, _onTogglePlayers);
        }

        DockButton CreateButton(RectTransform parent, string name, string glyph, string fallbackLabel, string tooltipText,
            float yOffset, Action onClick)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rect = go.AddComponent<RectTransform>();
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = new Vector2(0f, yOffset);
            rect.sizeDelta = new Vector2(ButtonSize, ButtonSize);

            var group = go.AddComponent<CanvasGroup>();
            group.alpha = 0.45f;

            var bg = go.AddComponent<Image>();
            bg.color = PanelColor;
            var outline = go.AddComponent<Outline>();
            outline.effectColor = BorderColor;
            outline.effectDistance = new Vector2(1f, -1f);

            var btn = go.AddComponent<Button>();
            btn.transition = Selectable.Transition.None;
            btn.onClick.AddListener((UnityEngine.Events.UnityAction)(() =>
            {
                try { onClick(); }
                catch (Exception e) when (e is not OutOfMemoryException) { Sdk.Registrar(e, "MultiplayerDock"); }
            }));

            var accentGo = new GameObject("Acento");
            accentGo.transform.SetParent(go.transform, false);
            var accentRect = accentGo.AddComponent<RectTransform>();
            accentRect.anchorMin = new Vector2(0f, 0f);
            accentRect.anchorMax = new Vector2(0f, 1f);
            accentRect.pivot = new Vector2(0f, 0.5f);
            accentRect.anchoredPosition = Vector2.zero;
            accentRect.sizeDelta = new Vector2(3f, 0f);
            var accentImg = accentGo.AddComponent<Image>();
            accentImg.color = AccentColor;
            accentImg.raycastTarget = false;
            accentGo.SetActive(false);

            var iconGo = new GameObject("Icone");
            iconGo.transform.SetParent(go.transform, false);
            var iconRect = iconGo.AddComponent<RectTransform>();
            iconRect.anchorMin = Vector2.zero;
            iconRect.anchorMax = Vector2.one;
            iconRect.offsetMin = Vector2.zero;
            iconRect.offsetMax = Vector2.zero;
            var iconText = iconGo.AddComponent<Text>();
            bool hasIconFont = _iconFont != null && !_iconFont.WasCollected && glyph.Length > 0 && _iconFont.HasCharacter(glyph[0]);
            iconText.font = hasIconFont ? _iconFont : _textFont;
            iconText.fontSize = hasIconFont ? 19 : 12;
            iconText.fontStyle = hasIconFont ? FontStyle.Normal : FontStyle.Bold;
            iconText.alignment = TextAnchor.MiddleCenter;
            iconText.horizontalOverflow = HorizontalWrapMode.Overflow;
            iconText.verticalOverflow = VerticalWrapMode.Overflow;
            iconText.color = Color.white;
            iconText.text = hasIconFont ? glyph : fallbackLabel;
            iconText.raycastTarget = false;

            (GameObject tooltip, RectTransform tooltipRect, Text tooltipLabel) = CreateTooltip(rect, tooltipText);
            return new DockButton(rect, group, bg, accentImg, iconText, tooltip, tooltipRect, tooltipLabel);
        }

        (GameObject Root, RectTransform Rect, Text Label) CreateTooltip(RectTransform buttonRect, string text)
        {
            var go = new GameObject("Dica");
            go.transform.SetParent(buttonRect, false);
            var rect = go.AddComponent<RectTransform>();
            rect.anchorMin = new Vector2(1f, 0.5f);
            rect.anchorMax = new Vector2(1f, 0.5f);
            rect.pivot = new Vector2(0f, 0.5f);
            rect.anchoredPosition = new Vector2(10f, 0f);

            var bg = go.AddComponent<Image>();
            bg.color = TooltipBg;
            bg.raycastTarget = false;
            var outline = go.AddComponent<Outline>();
            outline.effectColor = BorderColor;
            outline.effectDistance = new Vector2(1f, -1f);

            var layout = go.AddComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset { left = 10, top = 6, bottom = 6 };
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;

            var fitter = go.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var txtGo = new GameObject("Texto");
            txtGo.transform.SetParent(go.transform, false);
            var label = txtGo.AddComponent<Text>();
            label.font = _textFont;
            label.fontSize = 14;
            label.fontStyle = FontStyle.Bold;
            label.color = Color.white;
            label.text = text;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.raycastTarget = false;

            var padRight = new GameObject("MargemDir");
            padRight.transform.SetParent(go.transform, false);
            var padLe = padRight.AddComponent<LayoutElement>();
            padLe.minWidth = 10f;
            padLe.preferredWidth = 10f;

            go.SetActive(false);
            return (go, rect, label);
        }

        public void Dispose()
        {
            _busButton = null;
            _playersButton = null;
            if (_canvas != null && !_canvas.WasCollected) UnityEngine.Object.Destroy(_canvas);
            _canvas = null;
            if (_iconFont != null && !_iconFont.WasCollected) UnityEngine.Object.Destroy(_iconFont);
            _iconFont = null;
            if (_textFont != null && !_textFont.WasCollected) UnityEngine.Object.Destroy(_textFont);
            _textFont = null;
        }
    }
}
