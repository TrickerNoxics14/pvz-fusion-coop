using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Session;
using FusionMP.Core.Ui;
using FusionMP.Ui;
using Il2CppTMPro;
using UnityEngine;
using UnityEngine.UI;

namespace FusionMP.Level
{
    /// <summary>
    /// Card-screen UI for teammates (plan Task 10; owner choices 3, 4 and 6). Built only from Fusion's own pieces:
    /// a teammate's picks sit on a small copy of the game's seed-bank strip under their name in their player colour,
    /// with the game's checkbox tick as the ready mark; teammates' plants are greyed in the library; a friend's
    /// Let's Rock reads Ready / Cancel; one waiting line; after the start a parchment strip with the host line and Leave.
    /// Every text is a UserText string or a player name. Main thread only.
    /// </summary>
    public static class LevelUi
    {
        /// <summary>The level's UI object from the game itself (its path changes once the level runs), else the top canvas.</summary>
        static Transform? UiParent()
        {
            var ui = Il2Cpp.InGameUI.Instance;
            if (ui != null) return ui.transform;
            var go = GameObject.Find(InGameUiPath) ?? GameObject.Find("CanvasUp");
            return go != null ? go.transform : null;
        }

        static string? _frozenText;
        const string InGameUiPath = "CanvasUp/InGameUI(Clone)";
        const string StartPath = "CanvasUp/InGameUI(Clone)/Bottom/SeedLibrary/StartGameButton";
        const string BankArtPath = "CanvasUp/InGameUI(Clone)/SeedBank/Background";
        static readonly Color Dimmed = new Color(0.45f, 0.45f, 0.45f, 1f);

        static GameObject? _root;          // teammate rows + waiting line (card screen)
        static GameObject? _frozen;        // frozen strip (after the start)
        static UiButton? _leave;
        static UiLabel? _waiting;
        static string _rowsKey = "";
        static readonly Dictionary<IntPtr, (Image img, Color was)> _dimmed = new Dictionary<IntPtr, (Image, Color)>();
        static TMP_Text? _startLabel;
        static string? _startLabelWas;
        static bool _broken;
        static float _nextDim;
        static string _dimKey = "";               // a build failure is logged once, then the UI stays off for this level

        public static bool Available => !_broken;

        // ---------------------------------------------------------------- per frame

        public static void Frame()
        {
            try { NoticeFrame(); FrameInner(); }
            catch (Exception ex)
            {
                if (!_broken) MpLog.I.Error(LogCat.ERROR, "LevelUi failed; teammate UI off for this level: " + ex);
                _broken = true;
                HideAll();
            }
        }

        static void FrameInner()
        {
            if (_askStrip != null && !FusionMP.Core.Level.CardScreenMenus.KeepAsk(Net.Join != null, JoinDriver.InCardPick)) HideLeaveAsk();
            if (JoinDriver.Frozen && _frozen == null && _frozenText != null) ShowFrozen(_frozenText);   // retry until the level UI exists
            if (_line != null && _playTextUntil > 0f && Time.unscaledTime >= _playTextUntil)
            {
                _playTextUntil = 0f;
                try { _line.T.text = _frozenText ?? ""; } catch { }
            }
            if (!JoinDriver.Frozen && _frozen != null) { if (_leave != null) { UiKit.Forget(_leave); _leave = null; } UnityEngine.Object.Destroy(_frozen); _frozen = null; }
            var state = CurrentState(out byte me, out Func<byte, string> name);
            PlayerListFrame(state);
            bool picking = state != null && GameCalls.OnCardScreen() && (Net.Host?.Level != null && !Net.Host.LevelStarted || JoinDriver.InCardPick);
            if (!picking) { HideCardScreen(); if (!GameCalls.BoardAlive()) _broken = false; return; }
            if (_broken) return;
            var tpl = UiKit.LoadTemplates();
            var parent = UiParent();
            if (tpl == null || parent == null) return;
            if (_root == null) Build(tpl, parent);

            var mates = state!.Players.Where(p => p.Id != me).ToList();
            string key = string.Join(";", mates.Select(p => $"{p.Id}:{p.Ready}:{string.Join(",", p.Forced)}:{string.Join(",", p.Picks.Select(x => x.Plant + (x.IsExtra ? "x" : "")))}:{name(p.Id)}"));
            bool tick = Time.unscaledTime >= _nextDim || key != _dimKey;   // 5 times a second, or at once on a change
            Measured? m = null;
            if (tick)
            {
                // The game's buttons are measured each time: saved loadouts and CustomizeLib's button come and go.
                m = Measure(mates);
                if (m != null && m.Rows.Compact != _rowsPlan.Compact) _rowsKey = "";   // the rows change size
                if (m != null) _rowsPlan = m.Rows;
            }
            if (key != _rowsKey) { _rowsKey = key; Rows(tpl, mates, name); }
            if (tick)
            {
                _nextDim = Time.unscaledTime + 0.2f; _dimKey = key; DimLibrary(mates);
                if (m != null) PlaceWaiting(m);
            }

            string waiting = Net.Host != null ? (HostDriver.LastRefusal ?? state.Waiting) : state.Waiting;
            _waiting?.Set(waiting ?? "");
            if (Net.Join != null) StartLabel(JoinDriver.IsReady ? UserText.Cancel : UserText.Ready);
        }

        /// <summary>The in-level player list; the card screen has its own teammate rows.</summary>
        static void PlayerListFrame(PickState? state)
        {
            try
            {
                var h = Net.Host; var j = Net.Join;
                bool running = (h != null ? h.LevelStarted : j != null && j.Level.Phase == Core.Level.JoinPhase.Started)
                    && GameCalls.BoardAlive() && !GameCalls.OnCardScreen();
                // Tower defense: the game's upgrade menu opens on the left, where the list is drawn: out of its way meanwhile.
                var upgrade = running ? Il2Cpp.TowerUpgradeMenu.Instance : null;
                if (upgrade != null && upgrade.gameObject.activeInHierarchy) running = false;
                var parent = running ? UiParent() : null;
                if (parent == null) { PlayerListView.Hide(); return; }
                PlayerListView.Frame(state, h?.Players ?? j!.Players, parent);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "ui: player list: " + ex.Message); PlayerListView.Hide(); }
        }

        static PickState? CurrentState(out byte me, out Func<byte, string> name)
        {
            var h = Net.Host; var j = Net.Join;
            IReadOnlyList<PlayerEntry> roster = h?.Players ?? j?.Players ?? Array.Empty<PlayerEntry>();
            name = id => roster.FirstOrDefault(p => p.Id == id)?.Name ?? ("player " + id);
            if (h != null) { me = 0; return h.Level?.State(); }
            me = j?.MyId ?? 255;
            return j?.Level.State;
        }

        // ---------------------------------------------------------------- building

        static RectTransform At(GameObject g, Transform parent, float ax, float ay, float w, float h, float px = 0.5f, float py = 0.5f)
        {
            g.transform.SetParent(parent, false);
            var rt = g.GetComponent<RectTransform>() ?? g.AddComponent<RectTransform>();
            rt.anchorMin = rt.anchorMax = new Vector2(ax, ay);
            rt.pivot = new Vector2(px, py);
            rt.sizeDelta = new Vector2(w, h);
            rt.anchoredPosition = Vector2.zero;
            g.transform.localScale = Vector3.one;
            return rt;
        }

        // ---------------------------------------------------------------- measured layout (owner 2026-12-09)

        static RowsPlan _rowsPlan;
        static WaitPlan? _placed;

        sealed class Measured
        {
            public float W, H;
            public List<Box> Buttons = new List<Box>();
            public RowsPlan Rows;
        }

        /// <summary>A RectTransform's box in <paramref name="root"/>'s pixels from its bottom-left corner (y up).</summary>
        internal static Box? InRoot(RectTransform target, RectTransform root)
        {
            var r = target.rect;
            if (r.width <= 0f || r.height <= 0f) return null;
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            foreach (var c in new[] { new Vector3(r.xMin, r.yMin), new Vector3(r.xMin, r.yMax), new Vector3(r.xMax, r.yMin), new Vector3(r.xMax, r.yMax) })
            {
                var p = root.InverseTransformPoint(target.TransformPoint(c));
                x0 = Math.Min(x0, p.x); y0 = Math.Min(y0, p.y); x1 = Math.Max(x1, p.x); y1 = Math.Max(y1, p.y);
            }
            var rr = root.rect;
            return new Box((x0 + x1) / 2 - rr.xMin, (y0 + y1) / 2 - rr.yMin, x1 - x0, y1 - y0);
        }

        /// <summary>The shown buttons of the two columns (each direct child that is active; the grids lay out only those) and
        /// the shown Previous / Next page buttons.</summary>
        internal static List<(string Path, RectTransform Rect)> Buttons()
        {
            var list = new List<(string, RectTransform)>();
            var ui = Il2Cpp.InGameUI.Instance;
            if (ui == null) return list;
            foreach (var path in ChooserLayout.SingleButtons)
            {
                var t = ui.transform.Find(path);
                var rt = t != null ? t.GetComponent<RectTransform>() : null;
                if (rt != null && t!.gameObject.activeInHierarchy) list.Add((path, rt));
            }
            foreach (var col in ChooserLayout.ButtonColumns)
            {
                var t = ui.transform.Find(col);
                if (t == null || !t.gameObject.activeInHierarchy) continue;
                for (int i = 0; i < t.childCount; i++)
                {
                    var b = t.GetChild(i);
                    var rt = b.GetComponent<RectTransform>();
                    if (rt != null && b.gameObject.activeInHierarchy) list.Add((col + "/" + b.name, rt));
                }
            }
            return list;
        }

        static Measured? Measure(List<PlayerPicks> mates)
        {
            var root = _root?.GetComponent<RectTransform>();
            if (root == null) return null;
            var m = new Measured { W = root.rect.width, H = root.rect.height };
            if (m.W < 1f || m.H < 1f) return null;
            foreach (var (_, rt) in Buttons()) { var b = InRoot(rt, root); if (b != null) m.Buttons.Add(b.Value); }
            var slots = mates.Take(Core.Session.JoinRules.MaxPlayers - 1).Select(p => Math.Max(1, (int)p.Share)).ToList();
            m.Rows = ChooserLayout.Rows(slots, m.W, m.H, m.Buttons);
            return m;
        }

        /// <summary>The waiting line in the free place ChooserLayout picks; moved and logged only when that place changes (once
        /// per card screen unless buttons or teammates come and go).</summary>
        static void PlaceWaiting(Measured m)
        {
            if (_waiting == null) return;
            var w = ChooserLayout.Waiting(m.W, m.H, m.Buttons, m.Rows);
            // A pressed game button moves down a few pixels: the line stays put for such small changes.
            if (_placed is WaitPlan was && was.Spot == w.Spot && Math.Abs(was.Left - w.Left) < 6f && Math.Abs(was.Middle - w.Middle) < 6f
                && Math.Abs(was.Width - w.Width) < 6f) return;
            _placed = w;
            var wr = _waiting.T.GetComponent<RectTransform>();
            wr.anchorMin = wr.anchorMax = new Vector2(w.Left / m.W, w.Middle / m.H);
            wr.pivot = new Vector2(0f, 0.5f);
            wr.sizeDelta = new Vector2(w.Width, w.Height);
            wr.anchoredPosition = Vector2.zero;
            MpLog.I.Info(LogCat.LEVEL, $"ui: waiting line {w.Spot} at ({w.Left:0},{w.Middle:0}) {w.Width:0}x{w.Height:0}; buttons top {ChooserLayout.TopOf(m.Buttons, 0, m.W):0} ({m.Buttons.Count} shown); rows {(m.Rows.Compact ? "small" : "normal")} bottom {m.Rows.Bottom:0} right {m.Rows.Right:0}{(m.Rows.Fits ? "" : " (reach the buttons)")}; UI {m.W:0}x{m.H:0}");
        }

        /// <summary>Bot: the waiting line's RectTransform while the card screen shows it.</summary>
        internal static RectTransform? WaitingRect => _waiting?.T != null ? _waiting.T.GetComponent<RectTransform>() : null;
        internal static string? WaitingText => _waiting?.T != null ? _waiting.T.text : null;
        internal static RectTransform? RowsRect => _root != null ? _root.transform.Find("Rows")?.GetComponent<RectTransform>() : null;

        static void Build(Templates tpl, Transform parent)
        {
            _root = UiKit.NewRect("FusionMP_Teammates", parent, parent.gameObject.layer);
            UiKit.Stretch(_root, parent, 0, 0, 0, 0);
            var wl = UiKit.Label(tpl, _root.transform, "Waiting", "", 0, 0, 900, 90, 44, TextAlignmentOptions.Left);
            At(wl.T.gameObject, _root.transform, 0.44f, 0.27f, 900, 90, 0f, 0.5f);
            UiKit.KeepInside(wl.T, 24, 2);
            try { wl.T.outlineWidth = 0.15f; wl.T.outlineColor = new Color32(20, 12, 4, 255); wl.T.color = Color.white; } catch { }
            _waiting = wl;
            // A new line starts at the default place: forget the last screen's plans (when the game destroyed the old UI,
            // HideCardScreen found _root already gone and left them).
            _rowsKey = ""; _rowsPlan = default; _placed = null;
            MpLog.I.Info(LogCat.LEVEL, "ui: teammate rows built");
        }

        static void Rows(Templates tpl, List<PlayerPicks> mates, Func<byte, string> name)
        {
            var old = _root!.transform.Find("Rows");
            if (old != null) UnityEngine.Object.Destroy(old.gameObject);
            var rows = UiKit.NewRect("Rows", _root.transform, _root.layer);
            UiKit.Stretch(rows, _root.transform, 0, 0, 0, 0);
            var bankArt = GameObject.Find(BankArtPath);
            // Up to three teammates as the owner approved; four or five (stage 5) use closer, smaller rows, and so do fewer
            // when the normal rows would reach the game's buttons under them (ChooserLayout.Rows, measured in Frame). The
            // waiting line is placed in PlaceWaiting, clear of both.
            bool many = _rowsPlan.Compact || mates.Count > 3;
            float nameH = ChooserLayout.NameHeight(many), left = ChooserLayout.RowsLeft;
            for (int i = 0; i < mates.Count && i < Core.Session.JoinRules.MaxPlayers - 1; i++)
            {
                var p = mates[i];
                float top = ChooserLayout.RowTop(i, many);
                var (r, g, b) = PlayerColors.Get(p.Id);
                var nl = UiKit.Label(tpl, rows.transform, "Name" + p.Id, name(p.Id), 0, 0, ChooserLayout.NameWidth, nameH, ChooserLayout.NameFont(many), TextAlignmentOptions.Left);
                At(nl.T.gameObject, rows.transform, left, top + ChooserLayout.NameAbove, ChooserLayout.NameWidth, nameH, 0f, 1f);
                nl.T.enableVertexGradient = false;
                // The player's colour, lifted a little toward white with a thin dark outline, so it reads on the lawn.
                nl.T.color = Color.Lerp(new Color32(r, g, b, 255), Color.white, 0.3f);
                try { nl.T.outlineWidth = 0.15f; nl.T.outlineColor = new Color32(20, 12, 4, 255); } catch { }
                UiKit.KeepInside(nl.T, 28, 1);

                int slots = Math.Max(1, (int)p.Share);
                float cardW = ChooserLayout.CardW(many), cardH = ChooserLayout.CardH(many), gap = ChooserLayout.CardGap;
                float stripW = ChooserLayout.StripWidth(slots, many), stripH = ChooserLayout.StripHeight(many);
                GameObject strip;
                if (bankArt != null)
                {
                    strip = UiKit.Clone(bankArt, "Bank" + p.Id);
                    foreach (var c in strip.GetComponentsInChildren<Collider2D>(true)) c.enabled = false;
                }
                else strip = UiKit.NewRect("Bank" + p.Id, rows.transform, rows.layer);
                At(strip, rows.transform, left, top - ChooserLayout.StripBelow(many), stripW, stripH, 0f, 1f);
                var img = strip.GetComponent<Image>(); if (img != null) img.raycastTarget = false;

                var shown = p.Forced.Select(f => (plant: f, extra: false)).Concat(p.Picks.Select(x => (plant: x.Plant, extra: x.IsExtra))).Take(slots).ToList();
                for (int k = 0; k < shown.Count; k++)
                {
                    var card = SmallCard(shown[k].plant, shown[k].extra, cardW, cardH);
                    if (card == null) continue;
                    var rt = card.GetComponent<RectTransform>();
                    card.transform.SetParent(strip.transform, false);
                    rt.anchorMin = rt.anchorMax = new Vector2(0f, 0.5f);
                    rt.pivot = new Vector2(0f, 0.5f);
                    rt.anchoredPosition = new Vector2(9 + k * (cardW + gap), 0);
                }

                var (box, mark) = UiKit.CheckBox(tpl, rows.transform, "Ready" + p.Id, 0, 0, ChooserLayout.BoxSize);
                At(box, rows.transform, left, top - ChooserLayout.StripBelow(many), ChooserLayout.BoxSize, ChooserLayout.BoxSize, 0f, 1f).anchoredPosition
                    = new Vector2(stripW + ChooserLayout.BoxGap, -(stripH - ChooserLayout.BoxSize) / 2);
                mark.SetActive(p.Ready);
            }
        }

        /// <summary>A copy of the game's own seed packet for this plant, scaled down, with its scripts and clicks removed.</summary>
        /// <summary>A card for a plant this copy's list does not have (a teammate's own plant): one of the list's cards,
        /// given that plant and drawn by the game's own card method before its scripts are removed.</summary>
        static GameObject? DrawnCard(int plant, bool extra, float w, float h)
        {
            Il2Cpp.CardUI? any = null;
            foreach (var c in UnityEngine.Object.FindObjectsOfType<Il2Cpp.CardUI>())
                if (c != null && c.isExtra == extra) { any = c; if (!_dimmed.ContainsKey(c.Pointer)) break; }
            // In a running level only this player's bank is there: any of its cards will do.
            if (any == null) any = UnityEngine.Object.FindObjectOfType<Il2Cpp.CardUI>();
            if (any == null) return null;
            var g = UnityEngine.Object.Instantiate(any.gameObject, UiKit.Holder.transform);
            g.name = "Card" + plant + (extra ? "x" : "");
            g.SetActive(true);
            var card = g.GetComponent<Il2Cpp.CardUI>();
            card.isExtra = extra;
            card.theSeedType = plant;
            card.thePlantType = (Il2Cpp.PlantType)plant;
            try { card.ChangeCardSprite(); }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, $"ui: picture of plant {plant}: {ex.Message}"); }
            var data = Il2Cpp.PlantDataManager.GetPlantData((Il2Cpp.PlantType)plant);
            if (data != null)
                foreach (var t in g.GetComponentsInChildren<Il2CppTMPro.TMP_Text>(true))
                    if (int.TryParse(t.text, out _)) t.text = Core.Play.PacketBank.CardCost(data.cost, extra).ToString();
            UiKit.StripGameScripts(g);
            var img = g.GetComponent<Image>(); if (img != null) img.color = Color.white;
            foreach (var col in g.GetComponentsInChildren<Collider2D>(true)) col.enabled = false;
            foreach (var gr in g.GetComponentsInChildren<Graphic>(true)) gr.raycastTarget = false;
            var srt = any.GetComponent<RectTransform>();
            var rt = g.GetComponent<RectTransform>() ?? g.AddComponent<RectTransform>();
            Vector2 size = srt != null ? srt.rect.size : new Vector2(w, h);
            if (size.x < 1 || size.y < 1) size = new Vector2(w, h);
            rt.sizeDelta = size;
            float s = Math.Min(w / size.x, h / size.y);
            g.transform.localScale = new Vector3(s, s, 1f);
            return g;
        }

        internal static GameObject? SmallCard(int plant, bool extra, float w, float h)
        {
            Il2Cpp.CardUI? src = null;
            foreach (var c in UnityEngine.Object.FindObjectsOfType<Il2Cpp.CardUI>())
                if (c != null && c.theSeedType == plant && c.isExtra == extra) { src = c; break; }
            if (src == null) return DrawnCard(plant, extra, w, h);   // a plant this copy has not unlocked
            var g = UiKit.Clone(src.gameObject, "Card" + plant + (extra ? "x" : ""));
            // The library card may be greyed (a teammate holds it); the teammate's own card shows in its normal colour.
            if (_dimmed.TryGetValue(src.Pointer, out var was)) { var gi = g.GetComponent<Image>(); if (gi != null) gi.color = was.was; }
            foreach (var col in g.GetComponentsInChildren<Collider2D>(true)) col.enabled = false;
            foreach (var gr in g.GetComponentsInChildren<Graphic>(true)) gr.raycastTarget = false;
            var srt = src.GetComponent<RectTransform>();
            var rt = g.GetComponent<RectTransform>() ?? g.AddComponent<RectTransform>();
            Vector2 size = srt != null ? srt.rect.size : new Vector2(w, h);
            if (size.x < 1 || size.y < 1) size = new Vector2(w, h);
            rt.sizeDelta = size;
            float s = Math.Min(w / size.x, h / size.y);
            g.transform.localScale = new Vector3(s, s, 1f);
            return g;
        }

        // Normal library cards set aside so the expensive copy under them can be clicked.
        static readonly Dictionary<IntPtr, GameObject> _aside = new Dictionary<IntPtr, GameObject>();

        /// <summary>The game stacks a plant's expensive copy under its normal card, and shows it only when the normal card
        /// leaves for this player's own bank. A teammate's normal card never does here, so it is set aside while they hold
        /// it (and the copy is free). Owner report 2026-12-04: a friend could not take the copy of the host's plant.</summary>
        static void UncoverCopies(HashSet<(int, bool)> held, HashSet<IntPtr> inBank)
        {
            var keep = new HashSet<IntPtr>();
            foreach (var c in UnityEngine.Resources.FindObjectsOfTypeAll<Il2Cpp.CardUI>())
            {
                if (c == null || c.isExtra || inBank.Contains(c.Pointer) || !c.gameObject.scene.IsValid()) continue;
                int type = (int)c.theSeedType;
                if (!held.Contains((type, false)) || held.Contains((type, true))) continue;
                var slot = c.transform.parent;
                if (slot == null) continue;
                bool copy = false;
                for (int i = 0; i < slot.childCount && !copy; i++)
                {
                    var other = slot.GetChild(i).GetComponent<Il2Cpp.CardUI>();
                    copy = other != null && other.isExtra && (int)other.theSeedType == type && other.gameObject.activeSelf;
                }
                if (!copy) continue;   // no copy to show: the card stays, greyed
                if (!c.gameObject.activeSelf && !_aside.ContainsKey(c.Pointer)) continue;   // hidden by the game itself
                keep.Add(c.Pointer);
                _aside[c.Pointer] = c.gameObject;
                if (c.gameObject.activeSelf) c.gameObject.SetActive(false);
            }
            foreach (var k in _aside.Keys.Where(k => !keep.Contains(k)).ToList()) PutBack(k);
        }

        static void PutBack(IntPtr card)
        {
            if (_aside.TryGetValue(card, out var go)) { try { if (go != null) go.SetActive(true); } catch { } }
            _aside.Remove(card);
        }

        /// <summary>Teammates' plants are greyed in my library (the hooks already refuse them).</summary>
        static void DimLibrary(List<PlayerPicks> mates)
        {
            var held = mates.SelectMany(p => p.Picks.Select(x => (x.Plant, x.IsExtra)).Concat(p.Forced.Select(f => (f, false)))).ToHashSet();
            var bank = Il2Cpp.InGameUI.Instance?.Cards;
            var inBank = new HashSet<IntPtr>();
            if (bank != null) for (int i = 0; i < bank.Count; i++) if (bank[i] != null) inBank.Add(bank[i].Pointer);
            UncoverCopies(held, inBank);
            var seen = new HashSet<IntPtr>();
            foreach (var c in UnityEngine.Object.FindObjectsOfType<Il2Cpp.CardUI>())
            {
                if (c == null || inBank.Contains(c.Pointer)) continue;
                if (_root != null && c.transform.IsChildOf(_root.transform)) continue;
                var img = c.GetComponent<Image>();
                if (img == null) continue;
                bool dim = held.Contains(((int)c.theSeedType, c.isExtra));
                seen.Add(c.Pointer);
                if (dim && !_dimmed.ContainsKey(c.Pointer)) { _dimmed[c.Pointer] = (img, img.color); img.color = Dimmed; }
                else if (!dim && _dimmed.TryGetValue(c.Pointer, out var was)) { if (was.img != null) was.img.color = was.was; _dimmed.Remove(c.Pointer); }
            }
            foreach (var k in _dimmed.Keys.Where(k => !seen.Contains(k)).ToList()) _dimmed.Remove(k);
        }

        static void UndimAll()
        {
            foreach (var k in _aside.Keys.ToList()) PutBack(k);
            foreach (var (img, was) in _dimmed.Values) { try { if (img != null) img.color = was; } catch { } }
            _dimmed.Clear();
        }

        static void StartLabel(string text)
        {
            if (_startLabel == null)
            {
                var go = GameObject.Find(StartPath);
                _startLabel = go != null ? go.GetComponentInChildren<TMP_Text>(true) : null;
                if (_startLabel == null) return;
                _startLabelWas = _startLabel.text;
            }
            if (_startLabel.text != text) _startLabel.text = text;
        }

        // ---------------------------------------------------------------- frozen strip

        public static void ShowFrozen(string text)
        {
            if (_frozenText != text) MpLog.I.Info(LogCat.LEVEL, "ui: frozen strip: " + text);
            _frozenText = text;
            try
            {
                HideCardScreen();
                if (_frozen != null)
                {
                    // The strip already exists (shown while waiting for the host): its text follows, unless a play text is showing.
                    if (_line != null && _playTextUntil <= 0f) { try { _line.T.text = text; } catch { } }
                    return;
                }
                var tpl = UiKit.LoadTemplates();
                var parent = UiParent();
                if (tpl == null || parent == null) return;
                _frozen = UiKit.Clone(tpl.Background, "FusionMP_Frozen");
                // The parchment is copied from the Settings screen: drop its own title and any other text or child pieces.
                for (int i = _frozen.transform.childCount - 1; i >= 0; i--) UnityEngine.Object.DestroyImmediate(_frozen.transform.GetChild(i).gameObject);
                foreach (var t in _frozen.GetComponentsInChildren<TMP_Text>(true)) UnityEngine.Object.DestroyImmediate(t);
                var img = _frozen.GetComponent<Image>(); if (img != null) img.raycastTarget = false;
                bool playing = FusionMP.Play.FriendPlay.HooksOk;
                UiLabel lab;
                if (playing)
                {
                    // Stage 3b: the friend's own seed bank is in use. 4.2's tools fill the top row, so it is a small box in
                    // the empty corner right of the wheelbarrow (owner 2026-12-06), text over the button.
                    At(_frozen, parent, 0.943f, 0.928f, 214, 140);
                    lab = UiKit.Label(tpl, _frozen.transform, "Line", text, 0, 0, 190, 64, 22, TextAlignmentOptions.Center);
                    At(lab.T.gameObject, _frozen.transform, 0.5f, 0.69f, 190, 64);
                }
                else
                {
                    // Over the seed bank, which is empty on a watching friend (owner 2026-12-02: "move it up"; at 0.84 it
                    // covered the top lawn row). Left of the shovel and glove.
                    At(_frozen, parent, 0.335f, 0.94f, 1110, 124);
                    lab = UiKit.Label(tpl, _frozen.transform, "Line", text, 0, 0, 780, 104, 40, TextAlignmentOptions.Center);
                    At(lab.T.gameObject, _frozen.transform, 0.385f, 0.5f, 780, 104);
                }
                UiKit.KeepInside(lab.T, playing ? 14 : 24, 2);
                _line = lab;
                _leave = UiKit.Button(tpl, tpl.ButtonSmall, _frozen.transform, "Leave", UserText.Leave, 0, 0, playing ? 120 : 240, playing ? 56 : 84, playing ? 26 : 44, () =>
                {
                    MpLog.I.Info(LogCat.LEVEL, "ui: Leave pressed on the frozen lawn");
                    Net.Leave();
                });
                At(_leave.Go, _frozen.transform, playing ? 0.5f : 0.86f, playing ? 0.27f : 0.5f, playing ? 120 : 240, playing ? 56 : 84);
                if (_leave.Label != null) { _leave.Label.enableVertexGradient = false; _leave.Label.color = Color.white; try { _leave.Label.outlineWidth = 0.15f; _leave.Label.outlineColor = new Color32(20, 12, 4, 255); } catch { } }
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "ui: frozen strip failed: " + ex); }
        }

        static UiLabel? _line;
        static float _playTextUntil;

        /// <summary>Stage 3b: a short line in the friend's strip (why the host refused), back to the strip's own text after
        /// <paramref name="seconds"/>; "" restores it at once.</summary>
        public static void ShowPlayText(string text, float seconds)
        {
            if (!string.IsNullOrEmpty(text)) MpLog.I.Info(LogCat.LEVEL, "ui: play text: " + text);
            if (_line == null) return;
            try
            {
                if (string.IsNullOrEmpty(text)) { _playTextUntil = 0f; _line.T.text = _frozenText ?? ""; return; }
                _line.T.text = text;
                _playTextUntil = Time.unscaledTime + Math.Max(0.5f, seconds);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "ui: play text: " + ex.Message); }
        }

        // ---------------------------------------------------------------- host waiting strip (stage 3e)

        static GameObject? _waitStrip;
        static UiButton? _waitButton;
        static UiLabel? _waitLabel;

        public static void ShowWaiting(string text, Action? onContinue)
        {
            try
            {
                if (_waitStrip == null)
                {
                    var tpl = UiKit.LoadTemplates();
                    var parent = UiParent();
                    if (tpl == null || parent == null) return;
                    _waitStrip = UiKit.Clone(tpl.Background, "FusionMP_Waiting");
                    for (int i = _waitStrip.transform.childCount - 1; i >= 0; i--) UnityEngine.Object.DestroyImmediate(_waitStrip.transform.GetChild(i).gameObject);
                    foreach (var t in _waitStrip.GetComponentsInChildren<TMP_Text>(true)) UnityEngine.Object.DestroyImmediate(t);
                    At(_waitStrip, parent, 0.5f, 0.6f, 900, onContinue != null ? 260 : 160);   // no button: no room for one
                    _waitLabel = UiKit.Label(tpl, _waitStrip.transform, "Line", text, 0, 0, 820, 110, 44, TextAlignmentOptions.Center);
                    At(_waitLabel.T.gameObject, _waitStrip.transform, 0.5f, onContinue != null ? 0.68f : 0.45f, 820, 110);
                    UiKit.KeepInside(_waitLabel.T, 28, 2);
                    if (onContinue != null)
                    {
                        _waitButton = UiKit.Button(tpl, tpl.ButtonSmall, _waitStrip.transform, "Continue", UserText.ContinueWithout, 0, 0, 420, 90, 38, onContinue);
                        At(_waitButton.Go, _waitStrip.transform, 0.5f, 0.28f, 420, 90);
                    }
                    MpLog.I.Info(LogCat.LEVEL, "ui: waiting strip: " + text);
                }
                else if (_waitLabel != null && _waitLabel.T.text != text) _waitLabel.T.text = text;
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "ui: waiting strip: " + ex.Message); }
        }

        public static void HideWaiting()
        {
            if (_waitButton != null) { UiKit.Forget(_waitButton); _waitButton = null; }
            if (_waitStrip != null) { try { UnityEngine.Object.Destroy(_waitStrip); } catch { } _waitStrip = null; }
            _waitLabel = null;
        }

        // ---------------------------------------------------------------- friend's "Leave the session?" question (card screen)

        // short notice strip ("X left."), no button: built like the waiting strip but higher up (0.82), hides itself

        static GameObject? _noticeStrip;
        static UiLabel? _noticeLabel;
        static float _noticeUntil;
        public static string? NoticeText => _noticeStrip != null && _noticeLabel != null ? _noticeLabel.T.text : null;

        public static void ShowNotice(string text, float seconds)
        {
            try
            {
                _noticeUntil = Time.unscaledTime + Math.Max(0.5f, seconds);
                if (_noticeStrip == null)
                {
                    var tpl = UiKit.LoadTemplates();
                    var parent = UiParent();
                    if (tpl == null || parent == null) return;
                    _noticeStrip = UiKit.Clone(tpl.Background, "FusionMP_Notice");
                    for (int i = _noticeStrip.transform.childCount - 1; i >= 0; i--) UnityEngine.Object.DestroyImmediate(_noticeStrip.transform.GetChild(i).gameObject);
                    foreach (var t in _noticeStrip.GetComponentsInChildren<TMP_Text>(true)) UnityEngine.Object.DestroyImmediate(t);
                    At(_noticeStrip, parent, 0.5f, 0.82f, 900, 160);
                    _noticeLabel = UiKit.Label(tpl, _noticeStrip.transform, "Line", text, 0, 0, 820, 110, 44, TextAlignmentOptions.Center);
                    At(_noticeLabel.T.gameObject, _noticeStrip.transform, 0.5f, 0.45f, 820, 110);
                    UiKit.KeepInside(_noticeLabel.T, 28, 2);
                    MpLog.I.Info(LogCat.LEVEL, "ui: notice strip: " + text);
                }
                else if (_noticeLabel != null && _noticeLabel.T.text != text) _noticeLabel.T.text = text;
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "ui: notice strip: " + ex.Message); }
        }

        static void NoticeFrame()
        {
            if (_noticeStrip != null && Time.unscaledTime >= _noticeUntil) HideNotice();
        }

        public static void HideNotice()
        {
            if (_noticeStrip != null) { try { UnityEngine.Object.Destroy(_noticeStrip); } catch { } _noticeStrip = null; }
            _noticeLabel = null;
        }

        static GameObject? _askStrip;
        static UiButton? _askLeave, _askStay;
        static UiLabel? _askLabel;

        public static bool AskUp => _askStrip != null;
        internal static string? AskText => _askLabel != null ? _askLabel.T.text : null;
        internal static string? FrozenText => _line != null ? _line.T.text : null;
        internal static bool LeaveUp => _frozen != null && _leave != null && _leave.Go != null && _leave.Go.activeInHierarchy;

        /// <summary>Main Menu on a friend's card screen: the question, Leave runs <paramref name="onLeave"/>, Stay closes it.</summary>
        public static void ShowLeaveAsk(Action onLeave)
        {
            if (_askStrip != null) return;
            try
            {
                var tpl = UiKit.LoadTemplates();
                var parent = UiParent();
                if (tpl == null || parent == null) return;
                _askStrip = UiKit.Clone(tpl.Background, "FusionMP_LeaveAsk");
                for (int i = _askStrip.transform.childCount - 1; i >= 0; i--) UnityEngine.Object.DestroyImmediate(_askStrip.transform.GetChild(i).gameObject);
                foreach (var t in _askStrip.GetComponentsInChildren<TMP_Text>(true)) UnityEngine.Object.DestroyImmediate(t);
                var img = _askStrip.GetComponent<Image>(); if (img != null) img.raycastTarget = false;
                At(_askStrip, parent, 0.5f, 0.6f, 900, 260);
                _askLabel = UiKit.Label(tpl, _askStrip.transform, "Line", UserText.LeaveSessionAsk, 0, 0, 820, 110, 44, TextAlignmentOptions.Center);
                At(_askLabel.T.gameObject, _askStrip.transform, 0.5f, 0.68f, 820, 110);
                UiKit.KeepInside(_askLabel.T, 28, 2);
                _askLeave = UiKit.Button(tpl, tpl.ButtonSmall, _askStrip.transform, "Leave", UserText.Leave, 0, 0, 300, 90, 38, () => { HideLeaveAsk(); onLeave(); });
                At(_askLeave.Go, _askStrip.transform, 0.28f, 0.28f, 300, 90);
                _askStay = UiKit.Button(tpl, tpl.ButtonSmall, _askStrip.transform, "Stay", UserText.Stay, 0, 0, 300, 90, 38, HideLeaveAsk);
                At(_askStay.Go, _askStrip.transform, 0.72f, 0.28f, 300, 90);
                MpLog.I.Info(LogCat.LEVEL, "ui: leave question shown");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "ui: leave question: " + ex.Message); }
        }

        public static void HideLeaveAsk()
        {
            if (_askLeave != null) { UiKit.Forget(_askLeave); _askLeave = null; }
            if (_askStay != null) { UiKit.Forget(_askStay); _askStay = null; }
            if (_askStrip != null) { try { UnityEngine.Object.Destroy(_askStrip); } catch { } _askStrip = null; }
            _askLabel = null;
        }

        /// <summary>Test copies: press one of the question's or the frozen strip's buttons ("ask-leave", "ask-stay", "strip-leave").</summary>
        internal static void BotPress(string which)
        {
            var b = which switch { "ask-leave" => _askLeave, "ask-stay" => _askStay, "strip-leave" => _leave, _ => null };
            if (b == null || b.Click == null) throw new InvalidOperationException(which + " is not shown");
            b.Click();
        }

        // ---------------------------------------------------------------- teardown

        static void HideCardScreen()
        {
            if (_root != null) { UnityEngine.Object.Destroy(_root); _root = null; _waiting = null; _rowsKey = ""; _rowsPlan = default; _placed = null; }
            UndimAll();
            if (_startLabel != null)
            {
                try { if (_startLabelWas != null) _startLabel.text = _startLabelWas; } catch { }
                _startLabel = null; _startLabelWas = null;
            }
        }

        public static void HideAll()
        {
            try { HideCardScreen(); } catch { }
            PlayerListView.Hide();
            if (_leave != null) { UiKit.Forget(_leave); _leave = null; }
            if (_frozen != null) { try { UnityEngine.Object.Destroy(_frozen); } catch { } _frozen = null; }
            _line = null; _playTextUntil = 0f;
            HideWaiting();
            HideNotice();
            HideLeaveAsk();
        }
    }
}
