using System;
using System.Collections.Generic;
using PBSLoaderCommonInterface;
using PBSLoaderCommonUtils;
using UnityEngine;
using UnityEngine.UI;

namespace PBSLoaderCommonMultiplayer.Client
{
    /// <summary>
    /// Nomes dos outros jogadores flutuando acima do teto dos ônibus remotos em overlay 2D projetado pela câmera principal.
    /// Só a thread principal acessa.
    /// </summary>
    internal sealed class PuppetNameplates : IDisposable
    {
        const float MaxDistanceMetres = 220f;
        const float FadeStartMetres = 160f;
        const float DistanceLabelThresholdMetres = 30f;
        const float RoofMarginMetres = 0.9f;

        sealed class Entry
        {
            public Entry(GameObject root, RectTransform rect, CanvasGroup group, Text label)
            {
                Root = root;
                Rect = rect;
                Group = group;
                Label = label;
            }

            public GameObject Root { get; }
            public RectTransform Rect { get; }
            public CanvasGroup Group { get; }
            public Text Label { get; }
            public string LastText = "";
        }

        GameObject? _canvas;
        Font? _font;
        readonly Dictionary<ushort, Entry> _entries = new();
        readonly List<ushort> _stale = new();

        internal void Update(IReadOnlyCollection<RemotePuppet> puppets)
        {
            Camera? camera = ActiveScreenCamera();
            bool active = Sdk.Fase == Fase.Dirigindo && camera != null && !camera.WasCollected && !Telas.AlgumaAberta && puppets.Count > 0;
            if (!active)
            {
                if (_canvas != null && !_canvas.WasCollected && _canvas.activeSelf) _canvas.SetActive(false);
                return;
            }

            EnsureCanvas();
            if (!_canvas!.activeSelf) _canvas.SetActive(true);

            var present = new HashSet<ushort>();
            float uiScale = Mathf.Clamp(Screen.height / 1080f, 0.65f, 2f);
            float screenW = Screen.width, screenH = Screen.height;

            foreach (RemotePuppet puppet in puppets)
            {
                ushort id = puppet.Player.Id;
                present.Add(id);
                Entry entry = GetOrCreate(puppet);

                Transform? root = puppet.Root;
                if (root == null)
                {
                    SetActive(entry.Root, false);
                    continue;
                }

                Vector3 worldPos = root.TransformPoint(new Vector3(0f, puppet.RoofHeight + RoofMarginMetres, 0f));
                float dist = Vector3.Distance(camera!.transform.position, worldPos);
                if (dist > MaxDistanceMetres)
                {
                    SetActive(entry.Root, false);
                    continue;
                }

                Vector3 screenPos = camera.WorldToScreenPoint(worldPos);
                if (screenPos.z <= 0.5f || screenPos.x < -120f || screenPos.x > screenW + 120f || screenPos.y < -60f || screenPos.y > screenH + 60f)
                {
                    SetActive(entry.Root, false);
                    continue;
                }

                SetActive(entry.Root, true);
                entry.Rect.position = new Vector3(Mathf.Round(screenPos.x), Mathf.Round(screenPos.y), 0f);

                float distScale = Mathf.Lerp(1f, 0.72f, Mathf.InverseLerp(25f, MaxDistanceMetres, dist));
                float scale = distScale * uiScale;
                entry.Rect.localScale = new Vector3(scale, scale, 1f);
                entry.Group.alpha = dist <= FadeStartMetres
                    ? 1f
                    : Mathf.Clamp01(1f - (dist - FadeStartMetres) / (MaxDistanceMetres - FadeStartMetres));

                string ghostTag = !puppet.CollidersEnabled && dist < 80f ? "  ·  sem colisão" : "";
                string text = dist >= DistanceLabelThresholdMetres
                    ? $"{puppet.Player.Name}  ·  {Mathf.RoundToInt(dist)} m{ghostTag}"
                    : puppet.Player.Name + ghostTag;
                if (entry.LastText != text)
                {
                    entry.LastText = text;
                    entry.Label.text = text;
                }
            }

            _stale.Clear();
            foreach (ushort id in _entries.Keys)
                if (!present.Contains(id)) _stale.Add(id);
            foreach (ushort id in _stale)
            {
                if (_entries.Remove(id, out Entry? entry) && entry.Root != null && !entry.Root.WasCollected)
                    UnityEngine.Object.Destroy(entry.Root);
            }
        }

        // O jogo pode alternar para câmeras secundárias sem a tag MainCamera (externa, livre, observador); escolhe a de maior depth na tela.
        static Camera? ActiveScreenCamera()
        {
            Camera? best = null;
            float bestDepth = float.NegativeInfinity;
            foreach (Camera? cam in Camera.allCameras)
            {
                if (cam == null || cam.WasCollected || !cam.enabled || !cam.gameObject.activeInHierarchy) continue;
                if (cam.targetTexture != null || cam.orthographic) continue;
                if (cam.depth >= bestDepth)
                {
                    bestDepth = cam.depth;
                    best = cam;
                }
            }
            return best ?? Camera.main;
        }

        internal void WarmUp() => EnsureCanvas();

        void EnsureCanvas()
        {
            if (_canvas != null && !_canvas.WasCollected) return;
            _canvas = new GameObject("PBSLoaderCommonMultiplayer_Nicks") { layer = 5 };
            UnityEngine.Object.DontDestroyOnLoad(_canvas);
            var canvas = _canvas.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            // Abaixo do radar/HUD/painéis (290+) para nunca cobrir menus nem a interface do jogo.
            canvas.sortingOrder = 10;
            _font = CreateFont();
        }

        static Font CreateFont()
        {
            foreach (string name in new[] { "Segoe UI", "Bahnschrift", "Arial" })
            {
                try
                {
                    Font? font = Font.CreateDynamicFontFromOSFont(name, 16);
                    if (font != null)
                    {
                        font.hideFlags = HideFlags.DontUnloadUnusedAsset;
                        return font;
                    }
                }
                catch
                {
                    // Fonte ausente no sistema; tenta a próxima.
                }
            }
            return Resources.GetBuiltinResource<Font>("Arial.ttf");
        }

        Entry GetOrCreate(RemotePuppet puppet)
        {
            if (_entries.TryGetValue(puppet.Player.Id, out Entry? existing) && existing.Root != null && !existing.Root.WasCollected)
                return existing;

            var go = new GameObject($"Nick_{puppet.Player.Id}");
            go.transform.SetParent(_canvas!.transform, false);
            var rect = go.AddComponent<RectTransform>();
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.zero;
            rect.pivot = new Vector2(0.5f, 0f);

            var group = go.AddComponent<CanvasGroup>();
            group.interactable = false;
            group.blocksRaycasts = false;

            var bg = go.AddComponent<Image>();
            bg.color = new Color(0.06f, 0.07f, 0.10f, 0.80f);
            bg.raycastTarget = false;

            var layout = go.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = 8f;
            layout.childAlignment = TextAnchor.MiddleLeft;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;
            layout.padding = new RectOffset { left = 8, top = 4, bottom = 4 };

            var fitter = go.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.PreferredSize;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var barGo = new GameObject("Cor");
            barGo.transform.SetParent(go.transform, false);
            var barImg = barGo.AddComponent<Image>();
            barImg.color = RemotePuppet.ColorOf(puppet.Player.Id);
            barImg.raycastTarget = false;
            var barLe = barGo.AddComponent<LayoutElement>();
            barLe.preferredWidth = 4f;
            barLe.minWidth = 4f;
            barLe.preferredHeight = 18f;
            barLe.minHeight = 18f;

            var txtGo = new GameObject("Texto");
            txtGo.transform.SetParent(go.transform, false);
            var label = txtGo.AddComponent<Text>();
            label.font = _font;
            label.fontSize = 15;
            label.fontStyle = FontStyle.Bold;
            label.color = Color.white;
            label.alignment = TextAnchor.MiddleLeft;
            label.horizontalOverflow = HorizontalWrapMode.Overflow;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.supportRichText = false;
            label.raycastTarget = false;

            // Espaçador à direita (RectOffset.right sofre stripping no IL2CPP do jogo 307).
            var padRight = new GameObject("MargemDir");
            padRight.transform.SetParent(go.transform, false);
            var padLe = padRight.AddComponent<LayoutElement>();
            padLe.preferredWidth = 4f;
            padLe.minWidth = 4f;

            var entry = new Entry(go, rect, group, label);
            _entries[puppet.Player.Id] = entry;
            return entry;
        }

        static void SetActive(GameObject go, bool active)
        {
            if (go.activeSelf != active) go.SetActive(active);
        }

        public void Dispose()
        {
            _entries.Clear();
            if (_canvas != null && !_canvas.WasCollected) UnityEngine.Object.Destroy(_canvas);
            _canvas = null;
            if (_font != null && !_font.WasCollected) UnityEngine.Object.Destroy(_font);
            _font = null;
        }
    }
}
