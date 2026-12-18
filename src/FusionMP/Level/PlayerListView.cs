using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Logging;
using FusionMP.Core.Session;
using FusionMP.Core.Ui;
using FusionMP.Ui;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace FusionMP.Level
{
    /// <summary>
    /// During a level: one row per player on the left, in the style the owner showed (2026-12-05): a brown rounded plank, a
    /// round green badge with the player's first plant, the name in slanted pale pink, and a square in the colour that
    /// player picked in settings (faded until they are in the level). The mouse over a row shows that player's plants.
    /// Shapes are drawn here; the plant picture is the game's own. Nothing in it takes clicks.
    /// </summary>
    internal static class PlayerListView
    {
        /// <summary>Test copies: show this row's plants as if the mouse were on it (the mouse cannot be moved); -1 = off.</summary>
        internal static int BotHover = -1;

        const float RowW = 248, RowH = 54, Gap = 8, Badge = 66;
        const float Size = 0.84f;   // owner 2026-12-05: a little smaller
        static readonly Color Back = new Color(0.30f, 0.17f, 0.08f, 0.82f);
        static readonly Color32 NamePink = new Color32(255, 214, 224, 255);

        static GameObject? _root;
        static readonly List<(RectTransform row, GameObject? strip)> _rows = new List<(RectTransform, GameObject?)>();
        static string _key = "";
        static float _next, _retryAt;
        static Dictionary<byte, (byte r, byte g, byte b)> _colours = new Dictionary<byte, (byte r, byte g, byte b)>();
        static int _retries;

        public static void Hide()
        {
            if (_root != null) { try { UnityEngine.Object.Destroy(_root); } catch { } _root = null; }
            _rows.Clear(); _key = ""; _retries = 0; _retryAt = 0f;
        }

        /// <summary>Every frame while a level runs (not on the card screen).</summary>
        public static void Frame(Core.Net.PickState? state, IReadOnlyList<PlayerEntry> roster, Transform parent)
        {
            // The host's end screens close the lawn and its list with it (GoBack's Board.Die, the lose menu over the lawn): a
            // friend shows the same screen without the list on top of it.
            if (EndingShow.OnScreen != null) { Hide(); return; }
            if (Time.unscaledTime >= _next)
            {
                _next = Time.unscaledTime + 0.25f;
                var rows = PlayerPanel.Rows(roster, state);
                if (rows.Count == 0) { Hide(); return; }
                byte me = Net.Host != null ? (byte)0 : Net.Join?.MyId ?? 255;
                int Choice(byte id) => id == me ? Prefs.CursorColour : Play.CursorView.Choices.TryGetValue(id, out var c) ? c : 0;
                _colours = rows.ToDictionary(r => r.Id, r => CursorColors.Get(Choice(r.Id), r.Id));
                string key = string.Join(";", rows.Select(r => $"{r.Id}:{r.Name}:{r.Here}:{_colours[r.Id]}:{string.Join(",", r.Plants.Select(p => p.Plant + (p.IsExtra ? "x" : "")))}"));
                bool retry = _retryAt > 0f && Time.unscaledTime >= _retryAt;
                if (_root == null || key != _key || retry)
                {
                    if (key != _key) _retries = 0;
                    _key = key;
                    Build(rows, parent);
                }
            }
            Hover();
        }

        static void Hover()
        {
            if (_root == null) return;
            var canvas = _root.GetComponentInParent<Canvas>();
            var cam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            var mouse = new Vector2(Input.mousePosition.x, Input.mousePosition.y);
            for (int i = 0; i < _rows.Count; i++)
            {
                var (row, strip) = _rows[i];
                if (strip == null || row == null) continue;
                bool over = i == BotHover || RectTransformUtility.RectangleContainsScreenPoint(row, mouse, cam);
                if (strip.activeSelf != over) strip.SetActive(over);
            }
        }

        static void Build(IReadOnlyList<PanelRow> rows, Transform parent)
        {
            var tpl = UiKit.LoadTemplates();
            if (tpl == null) return;
            if (_root != null) UnityEngine.Object.Destroy(_root);
            _rows.Clear();
            _retryAt = 0f;
            _root = UiKit.NewRect("FusionMP_PlayerList", parent, parent.gameObject.layer);
            UiKit.Stretch(_root, parent, 0, 0, 0, 0);
            // Over the lawn's mowers and plants, which otherwise draw on top of the game's interface.
            var top = _root.AddComponent<Canvas>();
            top.overrideSorting = true;
            var layers = SortingLayer.layers;
            if (layers.Length > 0) top.sortingLayerID = layers[layers.Length - 1].id;
            top.sortingOrder = 31000;   // under the other players' cursors
            bool missing = false;
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                // The plank starts under the middle of the badge.
                var row = Box("Row" + r.Id, _root.transform, new Vector2(0f, 0.66f), 8 + Badge / 2, -i * (RowH + Gap) * Size, RowW - Badge / 2, RowH, Color.white);
                row.transform.localScale = new Vector3(Size, Size, 1f);
                row.GetComponent<Image>().sprite = _plank ??= Plank((int)(RowW - Badge / 2), (int)RowH);

                var badge = Box("Badge", row.transform, new Vector2(0f, 0.5f), -Badge / 2, Badge / 2, Badge, Badge, Color.white);
                badge.GetComponent<Image>().sprite = _badge ??= BadgeSprite();
                if (r.Plants.Count > 0)
                {
                    var icon = Box("Plant", badge.transform, new Vector2(0.5f, 0.5f), 0, 0, 50, 50, Color.white);
                    try
                    {
                        var img = icon.GetComponent<Image>();
                        Il2Cpp.UIExtend.SetIcon(img, (Il2Cpp.PlantType)r.Plants[0].Plant);   // the game's own card picture
                        var rt = icon.GetComponent<RectTransform>();
                        rt.pivot = new Vector2(0.5f, 0.5f); rt.anchoredPosition = Vector2.zero; rt.sizeDelta = new Vector2(50, 50);
                        rt.localScale = Vector3.one;
                        img.preserveAspect = true;
                    }
                    catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, $"ui: player list picture of plant {r.Plants[0].Plant}: {ex.Message}"); UnityEngine.Object.Destroy(icon); }
                }

                var name = UiKit.Label(tpl, row.transform, "Name", r.Name, 0, 0, 150, 46, 30, TextAlignmentOptions.Center);
                Left(name.T.gameObject, row, Badge / 2 + 4);
                name.T.GetComponent<RectTransform>().sizeDelta = new Vector2(RowW - Badge - 44, 46);
                name.T.enableVertexGradient = false;
                name.T.color = NamePink;
                name.T.fontStyle = FontStyles.Italic | FontStyles.Bold;
                try { name.T.outlineWidth = 0.15f; name.T.outlineColor = new Color32(60, 25, 15, 255); } catch { }
                UiKit.KeepInside(name.T, 16, 1);

                // The player's own colour (the one picked in settings); faded until that player is in the level.
                var (mr, mg, mb) = _colours[r.Id];
                Color own = new Color32(mr, mg, mb, 255);
                if (!r.Here) own.a = 0.3f;
                var mark = Box("Mark", row.transform, new Vector2(1f, 0.5f), -36, 13, 26, 26, own);
                mark.GetComponent<Image>().sprite = _square ??= Outlined(26);

                GameObject? strip = null;
                if (r.Plants.Count > 0)
                {
                    int n = Math.Min(r.Plants.Count, 14);
                    strip = Box("Plants", row.transform, new Vector2(1f, 0.5f), 6, RowH / 2, n * 46 + 8, RowH, Back);
                    for (int k = 0; k < n; k++)
                    {
                        var card = Picture(r.Plants[k].Plant, r.Plants[k].IsExtra, 42, 56);
                        if (card != null) Left(card, strip, 6 + k * 46); else missing = true;
                    }
                    strip.SetActive(false);
                }
                _rows.Add((row.GetComponent<RectTransform>(), strip));
            }
            // The cards the pictures are drawn from can appear a moment after the level starts.
            if (missing && ++_retries <= 5) _retryAt = Time.unscaledTime + 2f;
            MpLog.I.Info(LogCat.LEVEL, "ui: player list: " + string.Join(", ", rows.Select(r => $"{r.Name}{(r.IsHost ? " (host)" : "")} {(r.Here ? "here" : "not yet")} {r.Plants.Count} plant(s)"))
                + (missing ? " [a picture is missing]" : ""));
        }

        /// <summary>A small card without the recharge shade or grey look of the bank card it may be copied from.</summary>
        static GameObject? Picture(int plant, bool extra, float w, float h)
        {
            var g = LevelUi.SmallCard(plant, extra, w, h);
            if (g == null) return null;
            foreach (var s in g.GetComponentsInChildren<Slider>(true)) s.gameObject.SetActive(false);
            foreach (var img in g.GetComponentsInChildren<Image>(true)) { var c = img.color; img.color = new Color(1f, 1f, 1f, c.a); }
            return g;
        }

        /// <summary>A flat coloured box, its top-left corner at (x, y) from the anchor.</summary>
        static GameObject Box(string name, Transform parent, Vector2 anchor, float x, float y, float w, float h, Color colour)
        {
            var g = UiKit.NewRect(name, parent, parent.gameObject.layer);
            var rt = g.GetComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = anchor;
            rt.pivot = new Vector2(0f, 1f);
            rt.sizeDelta = new Vector2(w, h);
            rt.anchoredPosition = new Vector2(x, y);
            var img = g.AddComponent<Image>();
            img.color = colour;
            img.raycastTarget = false;
            return g;
        }

        static void Left(GameObject g, GameObject parent, float x)
        {
            g.transform.SetParent(parent.transform, false);
            var rt = g.GetComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = new Vector2(0f, 0.5f);
            rt.pivot = new Vector2(0f, 0.5f);
            rt.anchoredPosition = new Vector2(x, 0f);
        }

        static Sprite? _plank, _badge, _square;
        static readonly Color PlankFill = new Color32(138, 70, 42, 255), PlankEdge = new Color32(74, 34, 20, 255);

        /// <summary>The brown plank: rounded corners, a dark edge and a slightly lighter top half.</summary>
        static Sprite Plank(int w, int h)
        {
            const float radius = 10f, edge = 3f;
            return Draw(w, h, (x, y) =>
            {
                float dx = Math.Max(Math.Max(radius - x, x - (w - radius)), 0f), dy = Math.Max(Math.Max(radius - y, y - (h - radius)), 0f);
                if (dx * dx + dy * dy > radius * radius) return Color.clear;
                bool rim = x < edge || x > w - edge || y < edge || y > h - edge || Math.Sqrt(dx * dx + dy * dy) > radius - edge;
                return rim ? PlankEdge : y > h / 2f ? Color.Lerp(PlankFill, Color.white, 0.06f) : PlankFill;
            });
        }

        /// <summary>The round green badge with a rim of pale beads.</summary>
        static Sprite BadgeSprite()
        {
            const int n = 66;
            return Draw(n, n, (x, y) =>
            {
                float dx = x - n / 2f, dy = y - n / 2f, d = (float)Math.Sqrt(dx * dx + dy * dy);
                if (d > 33f) return Color.clear;
                if (d <= 26f) return new Color32(66, 140, 52, 255);
                bool bead = Math.Cos(Math.Atan2(dy, dx) * 22) > -0.2;
                return bead ? new Color32(206, 222, 190, 255) : new Color32(48, 96, 40, 255);
            });
        }

        /// <summary>A white square with a black edge; the Image's colour tints the middle.</summary>
        static Sprite Outlined(int n) => Draw(n, n, (x, y) => x < 3 || x > n - 3 || y < 3 || y > n - 3 ? Color.black : Color.white);

        static Sprite Draw(int w, int h, Func<float, float, Color> at)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    tex.SetPixel(x, y, at(x + 0.5f, y + 0.5f));
            tex.Apply();
            var sprite = Sprite.Create(tex, new Rect(0, 0, w, h), new Vector2(0.5f, 0.5f), 100f);
            sprite.hideFlags = HideFlags.HideAndDontSave;
            return sprite;
        }
    }
}
