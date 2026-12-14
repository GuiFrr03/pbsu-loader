using System;
using System.Collections.Generic;
using PBSLoaderCommonInterface;
using PBSLoaderCommonUtils;
using UnityEngine;
using UnityEngine.UI;

namespace PBSLoaderCommonMultiplayer.Client
{
    internal enum FeedEventKind : byte
    {
        Join,
        Leave,
        Vehicle,
        System,
    }

    /// <summary>
    /// Feed discreto de eventos do multiplayer no canto superior direito (entradas, saídas, trocas de ônibus e avisos
    /// da sessão). Totalmente passivo (não recebe cliques) e com entrada/saída animadas.
    /// </summary>
    internal sealed class EventFeedHud : IDisposable
    {
        const int MaxVisible = 5;
        const float Width = 340f;
        const float MarginX = 24f;
        const float MarginY = 24f;
        const float FadeInSeconds = 0.22f;
        const float HoldSeconds = 6.5f;
        const float FadeOutSeconds = 0.40f;

        static readonly Color CardBg = new(0.086f, 0.090f, 0.110f, 0.86f);
        static readonly Color BorderColor = new(0.169f, 0.176f, 0.204f, 1f);
        static readonly Color JoinColor = new(0.239f, 0.863f, 0.518f, 1f);
        static readonly Color LeaveColor = new(1.000f, 0.271f, 0.396f, 1f);
        static readonly Color VehicleColor = new(1.000f, 0.722f, 0.110f, 1f);
        static readonly Color SystemColor = new(0.725f, 0.733f, 0.757f, 1f);

        sealed class Item
        {
            public Item(string text, FeedEventKind kind, float createdAt)
            {
                Text = text;
                Kind = kind;
                CreatedAt = createdAt;
            }

            public string Text { get; }
            public FeedEventKind Kind { get; }
            public float CreatedAt { get; }
            public GameObject? Go;
            public CanvasGroup? Group;
        }

        readonly Func<bool> _isInMatch;
        readonly Func<bool> _isEnabled;
        readonly List<Item> _items = new();

        GameObject? _canvas;
        RectTransform? _stack;
        Font? _bodyFont;

        internal EventFeedHud(Func<bool> isInMatch, Func<bool> isEnabled)
        {
            _isInMatch = isInMatch;
            _isEnabled = isEnabled;
        }

        internal void Push(string text, FeedEventKind kind)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var item = new Item(text.Trim(), kind, Time.unscaledTime);
            _items.Add(item);
            while (_items.Count > MaxVisible)
            {
                Item oldest = _items[0];
                _items.RemoveAt(0);
                if (oldest.Go != null && !oldest.Go.WasCollected)
                    UnityEngine.Object.Destroy(oldest.Go);
            }
            if (_stack != null && !_stack.WasCollected)
                AttachItem(item);
        }

        internal void Clear()
        {
            foreach (Item item in _items)
            {
                if (item.Go != null && !item.Go.WasCollected)
                    UnityEngine.Object.Destroy(item.Go);
            }
            _items.Clear();
        }

        internal void Tick()
        {
            float now = Time.unscaledTime;
            float totalLife = FadeInSeconds + HoldSeconds + FadeOutSeconds;
            for (int i = _items.Count - 1; i >= 0; i--)
            {
                if (now - _items[i].CreatedAt >= totalLife)
                {
                    GameObject? go = _items[i].Go;
                    if (go != null && !go.WasCollected)
                        UnityEngine.Object.Destroy(go);
                    _items.RemoveAt(i);
                }
            }

            bool visible = Sdk.Fase == Fase.Dirigindo && _isInMatch() && _isEnabled() && !Telas.AlgumaAberta && _items.Count > 0;
            if (!visible)
            {
                if (_canvas != null && !_canvas.WasCollected && _canvas.activeSelf) _canvas.SetActive(false);
                return;
            }

            EnsureBuilt();
            if (!_canvas!.activeSelf) _canvas.SetActive(true);

            for (int i = 0; i < _items.Count; i++)
            {
                Item item = _items[i];
                if (item.Go == null || item.Go.WasCollected)
                {
                    AttachItem(item);
                    if (item.Go == null) continue;
                }
                float age = now - item.CreatedAt;
                float alpha;
                if (age < FadeInSeconds)
                    alpha = Mathf.Clamp01(age / FadeInSeconds);
                else if (age < FadeInSeconds + HoldSeconds)
                    alpha = 1f;
                else
                    alpha = Mathf.Clamp01(1f - (age - FadeInSeconds - HoldSeconds) / FadeOutSeconds);

                if (item.Group != null) item.Group.alpha = alpha;
            }
        }

        void EnsureBuilt()
        {
            bool fontAlive = _bodyFont != null && !_bodyFont.WasCollected;
            if (_canvas != null && !_canvas.WasCollected && fontAlive) return;
            if (_canvas != null && !_canvas.WasCollected)
            {
                UnityEngine.Object.Destroy(_canvas);
                _canvas = null;
            }

            _bodyFont = UiFonts.CreateOsFont(new[] { "Bahnschrift", "Segoe UI", "Arial" }, 18)
                ?? Resources.GetBuiltinResource<Font>("Arial.ttf");

            _canvas = new GameObject("PBSLoaderCommonMultiplayer_Feed") { layer = 5 };
            UnityEngine.Object.DontDestroyOnLoad(_canvas);
            var canvas = _canvas.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 305;
            var scaler = _canvas.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.matchWidthOrHeight = 0.5f;
            // Sem GraphicRaycaster: o feed nunca intercepta cliques.

            var stackGo = new GameObject("FeedStack");
            stackGo.transform.SetParent(_canvas.transform, false);
            _stack = stackGo.AddComponent<RectTransform>();
            _stack.anchorMin = new Vector2(1f, 1f);
            _stack.anchorMax = new Vector2(1f, 1f);
            _stack.pivot = new Vector2(1f, 1f);
            _stack.anchoredPosition = new Vector2(-MarginX, -MarginY);
            _stack.sizeDelta = new Vector2(Width, 0f);

            var vlg = stackGo.AddComponent<VerticalLayoutGroup>();
            vlg.spacing = 6f;
            vlg.childAlignment = TextAnchor.UpperRight;
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var fitter = stackGo.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            foreach (Item item in _items)
                AttachItem(item);
        }

        void AttachItem(Item item)
        {
            if (_stack == null || _stack.WasCollected) return;
            var go = new GameObject("FeedItem");
            go.transform.SetParent(_stack, false);

            var group = go.AddComponent<CanvasGroup>();
            group.alpha = 0f;
            group.blocksRaycasts = false;
            group.interactable = false;

            var bg = go.AddComponent<Image>();
            bg.color = CardBg;
            bg.raycastTarget = false;
            var outline = go.AddComponent<Outline>();
            outline.effectColor = BorderColor;
            outline.effectDistance = new Vector2(1f, -1f);

            // Faixa colorida à direita (espelhando o alinhamento do canto superior direito).
            var barGo = new GameObject("Barra");
            barGo.transform.SetParent(go.transform, false);
            var barRt = barGo.AddComponent<RectTransform>();
            barRt.anchorMin = new Vector2(1f, 0f);
            barRt.anchorMax = new Vector2(1f, 1f);
            barRt.pivot = new Vector2(1f, 0.5f);
            barRt.sizeDelta = new Vector2(3f, 0f);
            barGo.AddComponent<LayoutElement>().ignoreLayout = true;
            var barImg = barGo.AddComponent<Image>();
            barImg.color = AccentOf(item.Kind);
            barImg.raycastTarget = false;

            var vlg = go.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset { left = 12, top = 7, bottom = 7 };
            vlg.childControlWidth = true;
            vlg.childControlHeight = true;
            vlg.childForceExpandWidth = true;
            vlg.childForceExpandHeight = false;

            var txtGo = new GameObject("Texto");
            txtGo.transform.SetParent(go.transform, false);
            var txt = txtGo.AddComponent<Text>();
            txt.font = _bodyFont;
            txt.fontSize = 13;
            txt.alignment = TextAnchor.MiddleRight;
            txt.horizontalOverflow = HorizontalWrapMode.Wrap;
            txt.verticalOverflow = VerticalWrapMode.Overflow;
            txt.color = new Color(0.94f, 0.95f, 0.97f, 1f);
            txt.text = item.Text + "   "; // respiro visual antes da faixa direita sem depender de RectOffset.right
            txt.raycastTarget = false;

            item.Go = go;
            item.Group = group;
        }

        static Color AccentOf(FeedEventKind kind) => kind switch
        {
            FeedEventKind.Join => JoinColor,
            FeedEventKind.Leave => LeaveColor,
            FeedEventKind.Vehicle => VehicleColor,
            _ => SystemColor,
        };

        public void Dispose()
        {
            Clear();
            if (_canvas != null && !_canvas.WasCollected)
                UnityEngine.Object.Destroy(_canvas);
            _canvas = null;
        }
    }
}
