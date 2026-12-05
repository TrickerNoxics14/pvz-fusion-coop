using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Session;
using FusionMP.Level;
using FusionMP.Ui;
using Il2Cpp;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace FusionMP.Play
{
    /// <summary>
    /// Seeing each other (design 2026-12-03 cursors): sends this player's pointer 15 times a second while a level runs
    /// together, and draws the others' as a dot and name in their colour, with what they hold as a see-through picture
    /// from the game. Drawing only: nothing here touches the game's logic. Main thread.
    /// </summary>
    public static class CursorView
    {
        const float SendEvery = 1f / 15f, GhostAlpha = 0.55f;

        sealed class Shown
        {
            public GameObject Dot = null!;
            public UiLabel Name = null!;
            public GameObject? Ghost;
            public (CursorItem, int) Held;
            public CursorPos At = null!;
            public byte Colour;
            public Vector2 Pos;
        }

        static readonly Dictionary<byte, Shown> _shown = new Dictionary<byte, Shown>();
        static readonly Dictionary<Color, Sprite> _dots = new Dictionary<Color, Sprite>();
        static float _nextSend;
        static bool _broken;

        /// <summary>Bot listing: the others' pointers drawn now.</summary>
        public static List<object?> Listing() => _shown.Select(kv => (object?)new Dictionary<string, object?>
        {
            ["player"] = kv.Key, ["name"] = kv.Value.Name.T.text, ["x"] = Math.Round(kv.Value.Pos.x, 2), ["y"] = Math.Round(kv.Value.Pos.y, 2),
            ["item"] = kv.Value.At.Item.ToString(), ["type"] = kv.Value.At.Type, ["ghost"] = kv.Value.Ghost != null,
        }).ToList();

        public static void Frame()
        {
            try { Inner(); _broken = false; }
            catch (Exception ex)
            {
                if (!_broken) MpLog.I.Warn(LogCat.STATE, "cursors: " + ex);
                _broken = true;
                Clear();
            }
        }

        static void Inner()
        {
            var h = Net.Host; var j = Net.Join;
            bool hosting = h != null && h.LevelStarted && h.Level != null && GameCalls.BoardAlive();
            bool joined = j != null && FriendPlay.Active;
            if (!hosting && !joined) { Clear(); return; }

            if (Time.unscaledTime >= _nextSend)
            {
                _nextSend = Time.unscaledTime + SendEvery;
                var own = Own();
                if (hosting) h!.SendCursors(own);
                else if (own != null) j!.SendCursor(own);
            }

            IReadOnlyList<CursorPos> others = hosting ? h!.FriendCursors()
                : j!.Cursors != null && Net.NowMs() - j.CursorsAtMs < HostSession.CursorLifeMs ? j.Cursors.All : Array.Empty<CursorPos>();
            var roster = h?.Players ?? j!.Players;
            var seen = new HashSet<byte>();
            foreach (var c in others)
            {
                if (!Draw(c, roster.FirstOrDefault(p => p.Id == c.Player)?.Name ?? ("player " + c.Player))) continue;
                seen.Add(c.Player);
            }
            foreach (var id in _shown.Keys.Where(k => !seen.Contains(k)).ToList()) Remove(id);
        }

        /// <summary>This player's pointer, or null when it is outside the window.</summary>
        static CursorPos? Own()
        {
            var cam = Camera.main; var m = Mouse.Instance;
            if (cam == null || m == null) return null;
            var s = Input.mousePosition;
            if (s.x < 0 || s.y < 0 || s.x > Screen.width || s.y > Screen.height) return null;
            var w = cam.ScreenToWorldPoint(s);
            if (!float.IsFinite(w.x) || !float.IsFinite(w.y) || Math.Abs(w.x) > 99f || Math.Abs(w.y) > 99f) return null;
            var item = CursorItem.None; int type = 0;
            var card = m.theCardOnMouse;
            var held = m.theItemOnMouse;
            if (m.thePlantOnGlove != null) { item = CursorItem.Glove; type = (int)m.thePlantOnGlove.thePlantType; }
            else if (card != null) { item = CursorItem.Plant; type = HostPlay.KeyOf(card); }
            else if (held != null)
            {
                if (held.GetComponent<Shovel>() != null) item = CursorItem.Shovel;
                else if (held.GetComponent<Glove>() != null) item = CursorItem.Glove;
                else if (held.GetComponent<Hammer>() != null) item = CursorItem.Hammer;
            }
            return new CursorPos(0, w.x, w.y, item, type, (byte)CursorColors.Valid(Prefs.CursorColour));
        }

        /// <summary>The colour each other player chose in their settings, as their cursor last carried it.</summary>
        internal static readonly System.Collections.Generic.Dictionary<byte, byte> Choices = new System.Collections.Generic.Dictionary<byte, byte>();

        static bool Draw(CursorPos c, string name)
        {
            Choices[c.Player] = c.Colour;
            var cam = Camera.main;
            var ui = InGameUI.Instance;
            var tpl = UiKit.LoadTemplates();
            if (cam == null || ui == null || tpl == null) return false;
            if (!_shown.TryGetValue(c.Player, out var s) || s.Dot == null || s.Name.T == null || s.Colour != c.Colour)
            {
                if (s != null) Remove(c.Player);
                var (r, g, b) = CursorColors.Get(c.Colour, c.Player);
                var colour = (Color)new Color32(r, g, b, 255);
                s = new Shown { Pos = new Vector2(c.X, c.Y), Held = (CursorItem.None, 0), Colour = c.Colour };
                s.Dot = UiKit.NewRect("FusionMP_Cursor" + c.Player, ui.transform, ui.gameObject.layer);
                s.Dot.transform.SetParent(ui.transform, false);
                var img = s.Dot.AddComponent<Image>(); img.sprite = DotSprite(colour); img.raycastTarget = false;
                s.Dot.GetComponent<RectTransform>().sizeDelta = new Vector2(44, 44);
                s.Name = UiKit.Label(tpl, s.Dot.transform, "Name", name, 0, 0, 340, 44, 33, TextAlignmentOptions.Left);
                var rt = s.Name.T.GetComponent<RectTransform>();
                rt.anchorMin = rt.anchorMax = new Vector2(1f, 0f); rt.pivot = new Vector2(0f, 0.5f); rt.anchoredPosition = new Vector2(7, -21);   // just below and right of the dot
                s.Name.T.raycastTarget = false;
                s.Name.T.enableVertexGradient = false;
                s.Name.T.color = Color.Lerp(colour, Color.white, 0.55f);
                try { s.Name.T.outlineWidth = 0.28f; s.Name.T.outlineColor = new Color32(0, 0, 0, 255); } catch { }
                // Its own canvas on the topmost layer: lawn pieces (mowers) are drawn over the game's UI canvas.
                var top = s.Dot.AddComponent<Canvas>();
                top.overrideSorting = true;
                top.sortingLayerID = TopLayer();
                top.sortingOrder = DotOrder;
                // A canvas of its own must pass on what the outlined text needs.
                top.additionalShaderChannels = AdditionalCanvasShaderChannels.TexCoord1 | AdditionalCanvasShaderChannels.Normal | AdditionalCanvasShaderChannels.Tangent;
                _shown[c.Player] = s;
                MpLog.I.Info(LogCat.STATE, $"cursors: showing player {c.Player} ({name})");
            }
            s.At = c;
            s.Pos = Vector2.Lerp(s.Pos, new Vector2(c.X, c.Y), Math.Min(1f, Time.unscaledDeltaTime * 18f));   // smooth the 15 a second

            // The UI canvas may be an overlay or drawn by a camera.
            var screen = cam.WorldToScreenPoint(new Vector3(s.Pos.x, s.Pos.y, 0));
            var canvas = ui.GetComponentInParent<Canvas>().rootCanvas;
            var rect = s.Dot.GetComponent<RectTransform>();
            if (canvas.renderMode == RenderMode.ScreenSpaceOverlay) rect.position = new Vector3(screen.x, screen.y, 0);
            else if (RectTransformUtility.ScreenPointToWorldPointInRectangle(rect.parent.Cast<RectTransform>(), new Vector2(screen.x, screen.y), canvas.worldCamera, out var wp)) rect.position = wp;
            s.Dot.transform.SetAsLastSibling();

            if (s.Held != (c.Item, c.Type))
            {
                if (s.Ghost != null) UnityEngine.Object.Destroy(s.Ghost);
                s.Ghost = Ghost(c);
                s.Held = (c.Item, c.Type);
            }
            if (s.Ghost != null) s.Ghost.transform.position = new Vector3(s.Pos.x, s.Pos.y, s.Ghost.transform.position.z);
            return true;
        }

        /// <summary>A see-through picture of the held thing, from the game's own previews and tool art; null for none.</summary>
        static GameObject? Ghost(CursorPos c)
        {
            GameObject? g = null;
            if (c.Item == CursorItem.Plant || c.Item == CursorItem.Glove && c.Type > 0)
            {
                var previews = GameAPP.resourcesManager?.plantPreviews;
                var type = (PlantType)c.Type;
                if (previews != null && previews.ContainsKey(type)) g = UnityEngine.Object.Instantiate(previews[type]);
            }
            else
            {
                Component? tool = c.Item == CursorItem.Shovel ? UnityEngine.Object.FindObjectOfType<Shovel>()
                    : c.Item == CursorItem.Glove ? UnityEngine.Object.FindObjectOfType<Glove>()
                    : c.Item == CursorItem.Hammer ? UnityEngine.Object.FindObjectOfType<Hammer>() : (Component?)null;
                if (tool == null) return null;
                var art = tool.GetComponentInChildren<SpriteRenderer>();
                var sprite = art != null ? art.sprite : tool.GetComponentInChildren<Image>()?.sprite;
                if (sprite == null) return null;
                g = new GameObject("tool");
                g.AddComponent<SpriteRenderer>().sprite = sprite;
                if (art != null) g.transform.localScale = art.transform.lossyScale;
            }
            if (g == null) return null;
            g.name = "FusionMP_CursorGhost";
            foreach (var col in g.GetComponentsInChildren<Collider2D>(true)) col.enabled = false;
            // Over the lawn, under the dot and name.
            foreach (var r in g.GetComponentsInChildren<SpriteRenderer>(true))
            {
                r.sortingLayerID = TopLayer();
                r.sortingOrder = DotOrder - 100 + Math.Clamp(r.sortingOrder, -80, 80);
                var col = r.color; col.a *= GhostAlpha; r.color = col;
            }
            return g;
        }

        const int DotOrder = 32000;

        static int TopLayer()
        {
            var layers = SortingLayer.layers;
            return layers.Length > 0 ? layers[layers.Length - 1].id : 0;
        }

        /// <summary>The player's colour inside a black outline (owner 2026-12-04: black, not white).</summary>
        internal static Sprite DotSprite(Color colour)
        {
            if (_dots.TryGetValue(colour, out var made) && made != null) return made;
            const int n = 64;
            var tex = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            var dark = Color.black;
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = Mathf.Sqrt((x - 31.5f) * (x - 31.5f) + (y - 31.5f) * (y - 31.5f));
                    tex.SetPixel(x, y, d < 23f ? colour : d < 31f ? dark : new Color(0, 0, 0, 0));
                }
            tex.Apply();
            var sprite = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f));
            sprite.hideFlags = HideFlags.HideAndDontSave;
            _dots[colour] = sprite;
            return sprite;
        }

        static void Remove(byte id)
        {
            if (!_shown.TryGetValue(id, out var s)) return;
            if (s.Ghost != null) UnityEngine.Object.Destroy(s.Ghost);
            if (s.Dot != null) UnityEngine.Object.Destroy(s.Dot);
            _shown.Remove(id);
        }

        static void Clear()
        {
            foreach (var id in _shown.Keys.ToList()) Remove(id);
        }
    }
}
