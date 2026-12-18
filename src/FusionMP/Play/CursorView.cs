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
            /// <summary>Replanted's cursor on the grid cell (not legacy): its pieces, and the cell it is on.</summary>
            public GameObject? Frame;
            public Color NameColour;
            public bool Square;
            public Vector2 Cell;
            /// <summary>Replanted's arrow: where it is (its root, bob not included) and its settle timer.</summary>
            public readonly Core.Ui.ArrowMotion Arrow = new Core.Ui.ArrowMotion();
            public Vector2 ArrowAt => new Vector2(Arrow.X, Arrow.Y);
            public float ArrowTimer => Arrow.Timer;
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
            ["square"] = kv.Value.Square, ["cellX"] = Math.Round(kv.Value.Cell.x, 2), ["cellY"] = Math.Round(kv.Value.Cell.y, 2),
            ["arrowX"] = Math.Round(kv.Value.ArrowAt.x, 3), ["arrowY"] = Math.Round(kv.Value.ArrowAt.y, 3), ["arrowTimer"] = Math.Round(kv.Value.ArrowTimer, 3),
        }).ToList();

        /// <summary>Test mode: a frame-by-frame record of each drawn cursor (arrow, name, sizes), while <see cref="TraceLeft"/> &gt; 0.</summary>
        public static readonly List<object?> Trace = new List<object?>();
        public static int TraceLeft;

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

            // A change of the card in hand goes out at once, not at the next tick: the others (and the host, who decides who was
            // first on a belt card) hear of a pick-up as early as possible.
            var inHand = Mouse.Instance != null && Mouse.Instance.theCardOnMouse != null ? Mouse.Instance.theCardOnMouse.Pointer : IntPtr.Zero;
            bool changed = inHand != _lastInHand;
            if (changed || Time.unscaledTime >= _nextSend)
            {
                _lastInHand = inHand;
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

        static IntPtr _lastInHand;
        static bool _heldOut;   // the last pointer sent from outside the window carried a held card

        /// <summary>This player's pointer, or null when it is outside the window.</summary>
        static CursorPos? Own()
        {
            var cam = Camera.main; var m = Mouse.Instance;
            if (cam == null || m == null) return null;
            var s = Input.mousePosition;
            if (s.x < 0 || s.y < 0 || s.x > Screen.width || s.y > Screen.height)
            {
                // Outside the window the pointer is not shown, but a held card stays held: keep saying so at the window's
                // edge, or the others forget the hold after CursorLifeMs and could take the card too.
                // Once more after a card is put down out there, so the others free it at once and not after CursorLifeMs.
                if (m.theCardOnMouse == null && !_heldOut) return null;
                _heldOut = m.theCardOnMouse != null;
                s = new Vector3(Mathf.Clamp(s.x, 0f, Screen.width), Mathf.Clamp(s.y, 0f, Screen.height), 0f);
            }
            else _heldOut = false;
            var w = cam.ScreenToWorldPoint(s);
            if (!float.IsFinite(w.x) || !float.IsFinite(w.y) || Math.Abs(w.x) > 99f || Math.Abs(w.y) > 99f) return null;
            var item = CursorItem.None; int type = 0; uint belt = 0;
            var card = m.theCardOnMouse;
            var held = m.theItemOnMouse;
            if (m.thePlantOnGlove != null) { item = CursorItem.Glove; type = (int)m.thePlantOnGlove.thePlantType; }
            else if (card != null)
            {
                item = CursorItem.Plant; type = HostPlay.KeyOf(card);
                belt = Net.Join != null ? FriendBelt.IdOf(card.Pointer) : HostBelt.IdOf(card.Pointer);   // a belt card: the others see it held
            }
            else if (held != null)
            {
                if (held.GetComponent<Shovel>() != null) item = CursorItem.Shovel;
                else if (held.GetComponent<Glove>() != null) item = CursorItem.Glove;
                else if (held.GetComponent<Hammer>() != null) item = CursorItem.Hammer;
            }
            return new CursorPos(0, w.x, w.y, item, type, (byte)CursorColors.Valid(Prefs.CursorColour), belt);
        }

        /// <summary>The colour each other player chose in their settings, as their cursor last carried it.</summary>
        internal static readonly System.Collections.Generic.Dictionary<byte, byte> Choices = new System.Collections.Generic.Dictionary<byte, byte>();

        /// <summary>The level's own screen the cursors are drawn on: a Puzzle level (I, Zombie and the rest) has InGameUI_IZ
        /// in place of InGameUI.</summary>
        static Component? LevelScreen()
        {
            var ui = InGameUI.Instance;
            if (ui != null) return ui;
            var iz = InGameUI_IZ.Instance;
            return iz != null ? iz : null;
        }

        static bool Draw(CursorPos c, string name)
        {
            Choices[c.Player] = c.Colour;
            var cam = Camera.main;
            var ui = LevelScreen();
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
                s.Name.T.color = s.NameColour = Color.Lerp(colour, Color.white, 0.55f);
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
            // Smooth the 15 a second, the same at any frame rate (the game can run at 1500 frames a second).
            s.Pos = Vector2.Lerp(s.Pos, new Vector2(c.X, c.Y), 1f - (float)Math.Exp(-Core.Ui.ArrowMotion.FollowRate * Time.unscaledDeltaTime));

            // Not legacy: Replanted's co-op cursor on the lawn cell they point at (corner box, bobbing arrow, shadow); the dot elsewhere.
            Vector2 centre = default, size = default;
            bool square = !Prefs.LegacyCursors && Cell(c.X, c.Y, out centre, out size);
            if (square != s.Square) SetMode(s, square);
            var at = s.Pos;   // where the name hangs: beside the dot, or over the arrow
            if (square)
            {
                s.Cell = centre;
                if (s.Frame == null) s.Frame = NewSelector(s.Colour, c.Player);
                // Replanted: the box snaps to the cell under the aim; the arrow follows the aim smoothly while it moves, then
                // settles back over the box (ArrowReturn, 2 s). Game time, as Replanted's Update: it waits while paused.
                var rest = Core.Ui.ReplantedCursor.Rest(size.x, size.y);
                var home = new Vector2(centre.x + rest.x, centre.y + rest.y);
                s.Arrow.Step(c.X, c.Y, s.Pos.x, s.Pos.y, home.x, home.y, rest.x, rest.y, Time.deltaTime);
                Place(s.Frame, centre, size, Time.time, s.ArrowAt);   // Replanted's clips run on game time: they stop when paused
                float sc = size.x / Core.Ui.ReplantedCursor.BoxW, bob = Core.Ui.ReplantedCursor.ArrowBob(Time.time) * size.y / Core.Ui.ReplantedCursor.BoxH;
                at = new Vector2(s.ArrowAt.x, s.ArrowAt.y + bob + ArrowHalfH * sc + NameGap * sc);
            }
            else
            {
                if (s.Frame != null) { UnityEngine.Object.Destroy(s.Frame); s.Frame = null; }
                s.Arrow.Reset();   // back on the lawn it starts over its box
            }

            // The UI canvas may be an overlay or drawn by a camera.
            var screen = cam.WorldToScreenPoint(new Vector3(at.x, at.y, 0));
            var canvas = ui.GetComponentInParent<Canvas>().rootCanvas;
            var rect = s.Dot.GetComponent<RectTransform>();
            if (canvas.renderMode == RenderMode.ScreenSpaceOverlay) rect.position = new Vector3(screen.x, screen.y, 0);
            else if (RectTransformUtility.ScreenPointToWorldPointInRectangle(rect.parent.Cast<RectTransform>(), new Vector2(screen.x, screen.y), canvas.worldCamera, out var wp)) rect.position = wp;
            s.Dot.transform.SetAsLastSibling();
            if (TraceLeft > 0)
            {
                TraceLeft--;
                Trace.Add(new Dictionary<string, object?>
                {
                    ["f"] = Time.frameCount, ["t"] = Math.Round(Time.unscaledTime, 4), ["dt"] = Math.Round(Time.deltaTime, 4), ["sq"] = square,
                    ["ax"] = Math.Round(s.Pos.x, 4), ["ay"] = Math.Round(s.Pos.y, 4), ["netx"] = Math.Round(c.X, 4), ["nety"] = Math.Round(c.Y, 4),
                    ["arx"] = Math.Round(s.ArrowAt.x, 4), ["ary"] = Math.Round(s.ArrowAt.y, 4), ["timer"] = Math.Round(s.ArrowTimer, 3),
                    ["nx"] = Math.Round(rect.position.x, 3), ["ny"] = Math.Round(rect.position.y, 3), ["fs"] = Math.Round(s.Name.T.fontSize, 2),
                    ["sx"] = Math.Round(screen.x, 2), ["sy"] = Math.Round(screen.y, 2), ["nameOn"] = s.Name.T.enabled && s.Name.T.gameObject.activeInHierarchy,
                    ["cam"] = Math.Round(cam.transform.position.x, 4) + "," + Math.Round(cam.transform.position.y, 4) + "," + Math.Round(cam.orthographicSize, 4),
                });
            }
            if (square)
            {
                // The name over the arrow, a 0.3 high line in the world, so it keeps to the cursor's size when the view scales.
                var a = cam.WorldToScreenPoint(new Vector3(at.x, at.y, 0)); var b = cam.WorldToScreenPoint(new Vector3(at.x, at.y + NameH, 0));
                float px = Math.Abs(b.y - a.y) / Math.Max(0.01f, canvas.scaleFactor);
                if (px > 4f && Math.Abs(s.Name.T.fontSize - px) > 0.5f) s.Name.T.fontSize = px;
            }

            if (s.Held != (c.Item, c.Type))
            {
                if (s.Ghost != null) UnityEngine.Object.Destroy(s.Ghost);
                s.Ghost = Ghost(c, GhostAlpha);
                s.Held = (c.Item, c.Type);
            }
            if (s.Ghost != null)
            {
                var g = square ? s.Cell : s.Pos;
                s.Ghost.transform.position = new Vector3(g.x, g.y, s.Ghost.transform.position.z);
            }
            return true;
        }

        /// <summary>The lawn cell under a point: its centre and size in the world; false off the lawn (the dot is used then).</summary>
        static bool Cell(float x, float y, out Vector2 centre, out Vector2 size)
        {
            centre = size = default;
            try
            {
                var gm = GridManager.Instance;
                if (gm == null) return false;
                int col = gm.GetColumnFromX(x), row = gm.GetRowFromY(x, y);
                int cols = gm.columnNum, rows = gm.rowNum;
                if (col < 0 || row < 0 || col >= cols || row >= rows) return false;   // only the lawn's own cells
                var m = gm.GetGridCenter(col, row);
                var right = gm.GetGridCenter(col + 1, row); var left = gm.GetGridCenter(col - 1, row);
                var down = gm.GetGridCenter(col, row + 1); var up = gm.GetGridCenter(col, row - 1);
                float w = Math.Abs((col + 1 < cols && right.x > m.x ? right.x : left.x) - m.x);
                float h = Math.Abs((down.y != m.y ? down.y : up.y) - m.y);
                if (!(w > 0.1f) || !(h > 0.1f) || w > 3f || h > 3f) return false;
                // Outside the lawn the game's own numbers give the nearest edge cell: only a point inside the cell counts.
                if (Math.Abs(m.x - x) > w * 0.75f || Math.Abs(m.y - y) > h * 0.75f) return false;
                centre = new Vector2(m.x, m.y); size = new Vector2(w, h);
                return true;
            }
            catch { return false; }
        }

        /// <summary>Box on the cell: no dot, the name centred over the arrow. Legacy: the dot with the name beside it.</summary>
        static void SetMode(Shown s, bool square)
        {
            s.Square = square;
            var img = s.Dot.GetComponent<Image>(); if (img != null) img.enabled = !square;
            var rt = s.Name.T.GetComponent<RectTransform>();
            if (square)
            {
                rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f); rt.pivot = new Vector2(0.5f, 0f); rt.anchoredPosition = Vector2.zero;   // bottom on the point
                s.Name.T.alignment = TextAlignmentOptions.Bottom;
            }
            else
            {
                rt.anchorMin = rt.anchorMax = new Vector2(1f, 0f); rt.pivot = new Vector2(0f, 0.5f); rt.anchoredPosition = new Vector2(7, -21);
                s.Name.T.alignment = TextAlignmentOptions.Left;
                s.Name.T.fontSize = 33;
            }
        }

        // This mod's own pictures in Replanted's style (white with a black outline, tinted by the renderer): 200 pixels
        // a Replanted unit, so the box is 1.74 x 1.39, the arrow 0.7 x 0.43, the shadow 0.99 x 0.63 as in Replanted.
        const float ArtPpu = 200f, ArrowHalfH = 0.215f, NameGap = 0.06f, NameH = 0.3f;
        static readonly Dictionary<string, Sprite> _art = new Dictionary<string, Sprite>();

        static Sprite? Art(string name, Vector4 border = default)
        {
            if (_art.TryGetValue(name, out var s) && s != null) return s;
            using var stream = typeof(CursorView).Assembly.GetManifestResourceStream("CoopCursor." + name + ".png");
            if (stream == null) return null;
            var ms = new System.IO.MemoryStream(); stream.CopyTo(ms);
            var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            if (!ImageConversion.LoadImage(tex, ms.ToArray())) return null;
            s = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), ArtPpu, 0, SpriteMeshType.FullRect, border);
            s.hideFlags = HideFlags.HideAndDontSave;
            _art[name] = s;
            return s;
        }

        /// <summary>The cursor: child 0 the box (nine-sliced so the corners keep their size), 1 the shadow, 2 the arrow;
        /// box and arrow in the player's colour, the shadow black. Over the held plant's picture, the shadow under it.</summary>
        static GameObject NewSelector(byte colourId, byte player)
        {
            var (r, g, b) = CursorColors.Get(colourId, player);
            var tint = (Color)new Color32(r, g, b, 255);
            var root = new GameObject("FusionMP_CoopCursor");
            string[] names = { "box", "shadow", "arrow" };
            int[] orders = { DotOrder - 10, DotOrder - 190, DotOrder - 9 };
            for (int i = 0; i < 3; i++)
            {
                var piece = new GameObject(names[i]);
                piece.transform.SetParent(root.transform, false);
                var sr = piece.AddComponent<SpriteRenderer>();
                sr.sprite = i == 0 ? Art("box", new Vector4(172, 137, 172, 137)) : Art(names[i]);   // left, bottom, right, top
                if (i == 0) sr.drawMode = SpriteDrawMode.Sliced;
                sr.color = i == 1 ? new Color(1f, 1f, 1f, 0.3f) : tint;
                sr.sortingLayerID = TopLayer();
                sr.sortingOrder = orders[i];
            }
            return root;
        }

        /// <summary>The pieces for a cell of the given size at time t (Replanted's clips, ReplantedCursor), the arrow's root at
        /// <paramref name="arrowAt"/>; its shadow hangs under the arrow as in Replanted (a child of it, fixed against its root).</summary>
        static void Place(GameObject root, Vector2 centre, Vector2 size, float t, Vector2 arrowAt)
        {
            var l = Core.Ui.ReplantedCursor.Layout(size.x, size.y, t);
            root.transform.position = new Vector3(centre.x, centre.y, 0f);
            var box = root.transform.GetChild(0); var shadow = root.transform.GetChild(1); var arrow = root.transform.GetChild(2);
            box.localPosition = new Vector3(0f, l.boxY, 0f);
            box.localScale = new Vector3(l.scale, l.scale, 1f);
            var sr = box.GetComponent<SpriteRenderer>();
            var want = new Vector2(size.x / l.scale, size.y / l.scale);   // exactly the cell
            if ((sr.size - want).sqrMagnitude > 1e-6f) sr.size = want;
            float sy = size.y / Core.Ui.ReplantedCursor.BoxH;
            var ar = new Vector2(arrowAt.x - centre.x, arrowAt.y - centre.y);   // the arrow's root against the box
            var rest = Core.Ui.ReplantedCursor.Rest(size.x, size.y);
            arrow.localPosition = new Vector3(ar.x, ar.y + Core.Ui.ReplantedCursor.ArrowBob(t) * sy, 0f);
            arrow.localScale = new Vector3(l.scale, l.scale, 1f);
            float ss = l.scale * Core.Ui.ReplantedCursor.ShadowScale(t);
            shadow.localPosition = new Vector3(ar.x - rest.x + l.shadowX, ar.y - rest.y + l.shadowY, 0f);
            shadow.localScale = new Vector3(ss, ss, 1f);
            shadow.GetComponent<SpriteRenderer>().color = new Color(1f, 1f, 1f, Core.Ui.ReplantedCursor.ShadowAlpha(t));
        }

        /// <summary>A see-through picture of the held thing, from the game's own previews and tool art; null for none.</summary>
        static GameObject? Ghost(CursorPos c, float alpha)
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
                var col = r.color; col.a *= alpha; r.color = col;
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
            if (s.Frame != null) UnityEngine.Object.Destroy(s.Frame);
            if (s.Dot != null) UnityEngine.Object.Destroy(s.Dot);
            _shown.Remove(id);
        }

        static void Clear()
        {
            foreach (var id in _shown.Keys.ToList()) Remove(id);
        }
    }
}
