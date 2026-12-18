using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Core.Session;
using FusionMP.Level;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Play
{
    /// <summary>A friend's conveyor belt: the host's belt, shown as the host's game has it (real sync, 2026-12-09). Which cards
    /// exist and their plants come from BeltState; where each one is, their order, who holds which and the belt surface's
    /// travel come from the host's BeltPose, shown on the same delayed clock as the lawn (BeltTimeline). While poses arrive,
    /// this copy's own card and surface motion is switched off (CardUpdate blocked, BeltUpdate's result overruled), so the
    /// belt is the host's, not a look-alike. Main thread.</summary>
    public static class FriendBelt
    {
        static readonly Dictionary<IntPtr, uint> _ids = new Dictionary<IntPtr, uint>();
        static readonly Dictionary<uint, int> _types = new Dictionary<uint, int>();   // every card the host ever listed this level
        static readonly Dictionary<uint, Vector3> _hidden = new Dictionary<uint, Vector3>();   // planting from the belt: shown again if refused
        static readonly HashSet<uint> _heldLook = new HashSet<uint>();   // cards drawn as held by another player
        static readonly HashSet<byte> _badKinds = new HashSet<byte>();   // special kinds this game cannot make (told once)
        static BeltState? _state;
        static BeltTimeline _timeline = new BeltTimeline();
        static bool _cardHook, _scrollHook;
        static int _errors, _frameErrors;
        static bool _parentLogged;
        static ScrollEase _ease = new ScrollEase();   // the first surface correction, spread over a few frames
        static float _noteAt;

        /// <summary>This friend card's number, or 0 (not a dealt belt card).</summary>
        public static uint IdOf(IntPtr card) => _ids.TryGetValue(card, out uint id) ? id : 0;

        /// <summary>The host's poses drive this belt: the game's own card motion is off. False until the first pose of the level
        /// arrives, and on the host and in solo play (no joiner session).</summary>
        public static bool Driving => _cardHook && Net.Join != null && _timeline.Has;

        public static void Reset()
        {
            _ids.Clear(); _types.Clear(); _hidden.Clear(); _heldLook.Clear(); _badKinds.Clear(); _state = null; _timeline = new BeltTimeline(); _frameErrors = 0; _parentLogged = false; _ease = new ScrollEase();
        }

        public static void Take(BeltState s)
        {
            _state = s;
            foreach (var c in s.Cards) _types[c.Id] = c.Type;
        }

        public static void TakePose(BeltPose p) => _timeline.Take(p);

        // ---------------------------------------------------------------- hooks

        /// <summary>Applied once at start-up. A missing hook only means the old behaviour (cards placed from the host's
        /// snapshots), never a refused session.</summary>
        public static void Apply(HarmonyLib.Harmony h, Action<string> failed)
        {
            bool Hook(string m, string? pre, string? post)
            {
                string name = "ConveyManager." + m + " (belt sync)";
                HarmonyMethod? M(string? n) => n == null ? null : new HarmonyMethod(typeof(FriendBelt).GetMethod(n, BindingFlags.Static | BindingFlags.NonPublic));
                if (Patches.TryPatch(h, AccessTools.Method(typeof(ConveyManager), m), name, M(pre), M(post), exclusive: true)) return true;
                failed(name);
                return false;
            }
            _cardHook = Hook("CardUpdate", nameof(CardUpdatePre), null);
            _scrollHook = Hook("BeltUpdate", null, nameof(BeltUpdatePost));
            // Another player's held card cannot be picked again here (the game itself does not check). Both entries of a pick.
            // A belt card is a DroppedCard, which overrides both (its own code does not reach CardUI's): hook both types.
            foreach (var t in new[] { typeof(CardUI), typeof(DroppedCard) })
            {
                Hook2(h, failed, t, nameof(CardUI.OnMouseDown), nameof(PickDownPre));
                Hook2(h, failed, t, nameof(CardUI.PickUp), nameof(PickUpPre));
            }
        }

        static void Hook2(HarmonyLib.Harmony h, Action<string> failed, Type type, string m, string pre)
        {
            string name = type.Name + "." + m + " (belt sync)";
            if (!Patches.TryPatch(h, AccessTools.DeclaredMethod(type, m), name, new HarmonyMethod(typeof(FriendBelt).GetMethod(pre, BindingFlags.Static | BindingFlags.NonPublic)), null, exclusive: true)) failed(name);
        }

        /// <summary>True when another player holds this belt card: on a friend, in the host's newest pose; on the host, by a
        /// friend's cursor. The block is the mod's; the game never checks it.</summary>
        internal static bool HeldByOther(CardUI card) => OtherHolder(card) != null;

        /// <summary>The other player holding this belt card (a friend: in the newest pose; the host: by a friend's cursor), or null.</summary>
        internal static byte? OtherHolder(CardUI card)
        {
            if (card == null) return null;
            if (Net.Host != null) return HostBelt.FriendHolder(card);   // the host: a friend's held card is theirs too
            var j = Net.Join;
            if (j == null) return null;
            uint id = IdOf(card.Pointer);
            return id != 0 && _timeline.HolderOf(id) is byte who && who != j.MyId ? who : (byte?)null;
        }

        /// <summary>The short note that a card is held by someone else ("held by name"), at most once a second.</summary>
        internal static void NoteHeldBy(byte who)
        {
            if (Time.unscaledTime < _noteAt) return;
            _noteAt = Time.unscaledTime + 1f;
            try
            {
                var roster = (IReadOnlyList<PlayerEntry>?)Net.Host?.Players ?? Net.Join?.Players;
                string name = roster?.FirstOrDefault(p => p.Id == who)?.Name ?? (who == 0 ? "the host" : "player " + who);
                LevelUi.ShowPlayText(UserText.BeltHeldBy(name), 1.5f);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.INPUT, "belt: held-by note: " + ex.Message); }
        }

        static bool PickDownPre(CardUI __instance)
        {
            if (OtherHolder(__instance) is not byte who) return true;
            NoteHeldBy(who);
            return false;
        }

        static bool PickUpPre(CardUI __instance, ref bool __result)
        {
            if (OtherHolder(__instance) is not byte who) return true;
            NoteHeldBy(who);
            __result = false;
            return false;
        }

        /// <summary>The game's own card motion (slides each card left to its slot) is the host's job while poses arrive.</summary>
        static bool CardUpdatePre() => !Driving;

        /// <summary>Right after the game moved the belt surface: put it where the host's is.</summary>
        static void BeltUpdatePost(ConveyManager __instance)
        {
            if (!Driving) return;
            try { Scroll(__instance, HostNow()); }
            catch (Exception ex) { if (_errors++ < 5) MpLog.I.Error(LogCat.ERROR, "belt: scroll: " + ex); }
        }

        static double HostNow()
        {
            var j = Net.Join;
            return j != null && j.Clock.HasSample ? j.Clock.HostNowMs(Net.NowMs()) : Net.NowMs();
        }

        static void Scroll(ConveyManager cm, double now)
        {
            if (_timeline.Scroll(now) is not float total) return;
            if (!HostBelt.Surface(cm, out float left, out float period)) return;
            float shift = BeltScrollTracker.Shift(total, left, period);
            shift = _ease.Step(shift, Time.unscaledDeltaTime);
            if (Math.Abs(shift) < 1e-4f) return;
            for (int i = 0; i < cm.belts.Count; i++)
            {
                var b = cm.belts[i];
                if (b == null) continue;
                var p = b.anchoredPosition;
                b.anchoredPosition = new Vector2(p.x + shift, p.y);
            }
        }

        // ---------------------------------------------------------------- per frame

        /// <summary>Every frame of friend play: the belt has the host's cards, in the host's order and places.</summary>
        public static void Frame()
        {
            var s = _state;
            var cm = HostBelt.Belt;
            if (s == null || cm == null) return;
            try
            {
                double now = HostNow();
                var wanted = new Dictionary<uint, int>();
                foreach (var kv in _types)
                    if (_timeline.Visible(kv.Key, now) == true) wanted[kv.Key] = kv.Value;   // the host's poses say when a card is there (BeltState gives its plant)
                var specials = _timeline.Specials(now).ToDictionary(s => s.Id);   // special cards: the pose says what each is
                var have = new HashSet<uint>();
                foreach (var c in HostBelt.OnBelt(cm))
                {
                    if (_ids.TryGetValue(c.Pointer, out uint id) && (wanted.ContainsKey(id) || specials.ContainsKey(id)) && have.Add(id))
                    {
                        // A special card on the host changed this card's plant (Chaos, Upgrade): the picture follows, as the game's own does.
                        if (wanted.TryGetValue(id, out int plant) && (int)c.thePlantType != plant && !_hidden.ContainsKey(id)) { c.thePlantType = (PlantType)plant; c.ChangeCardSprite(); }
                        continue;
                    }
                    _ids.Remove(c.Pointer);
                    HostBelt.Destroy(cm, c);
                }
                foreach (var sp in specials.Values)
                {
                    if (have.Contains(sp.Id)) continue;
                    var made = MakeSpecial(cm, sp, _timeline.X(sp.Id, now) ?? sp.X);
                    if (made == null) continue;
                    _ids[made.Pointer] = sp.Id;
                }
                foreach (var kv in wanted)
                {
                    if (have.Contains(kv.Key)) continue;
                    var made = HostBelt.Make(cm, kv.Value);
                    if (made == null) break;
                    _ids[made.Pointer] = kv.Key;
                    // Where the host's card is, not the belt's start: a friend who joins mid-level sees the same belt at once.
                    float? x = _timeline.X(kv.Key, now);
                    int at = Array.FindIndex(s.Cards, c => c.Id == kv.Key);
                    if (x == null && at >= 0 && at < s.Xs.Length && !float.IsNaN(s.Xs[at])) SetX(made, s.Xs[at]);   // anchoredPosition.x, as the host sends it
                    else if (x != null) SetX(made, x.Value);
                }
                if (_timeline.Has) { var mine = Mouse.Instance?.theCardOnMouse; Place(cm, now); Order(cm); Held(cm, mine, now); LogParents(cm); }
            }
            catch (Exception ex) { if (_frameErrors++ < 5) MpLog.I.Error(LogCat.ERROR, "belt: friend: " + ex + (_frameErrors == 5 ? " (further belt errors are not logged)" : "")); }
        }

        /// <summary>A special card as the game makes it (SpecialCard.GetCard of its kind), put on the belt as the host's is: under
        /// the belt's card parent, at the host's y and scale, in the card list (ConveyManager.ElementCardEffect).</summary>
        static CardUI? MakeSpecial(ConveyManager cm, BeltPoseCard look, float x)
        {
            if (_badKinds.Contains(look.Kind)) return null;
            SpecialCard? card = null;
            try { card = SpecialCard.GetCard((FunctionCardType)look.Kind); }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "belt: special card " + look.Kind + ": " + ex.Message); }
            if (card == null)
            {
                _badKinds.Add(look.Kind);
                MpLog.I.Warn(LogCat.LEVEL, $"belt: this game has no special card of kind {look.Kind}; card {look.Id} is not shown");
                return null;
            }
            var t = card.transform;
            if (cm.cardParents != null) t.SetParent(cm.cardParents, false);
            var r = card.GetComponent<RectTransform>();
            if (r != null) r.anchoredPosition = new Vector2(x, look.Y);
            t.localScale = new Vector3(look.Sx, look.Sy, look.Sz);
            card.onCardBank = true;   // as the game sets it on a belt card
            cm.cardsOnBelt.Add(card);
            MpLog.I.Info(LogCat.LEVEL, $"belt: special card {look.Id} ({(FunctionCardType)look.Kind}) on the belt at x {x:0.0}");
            return card;
        }

        static void SetX(CardUI card, float x)
        {
            var r = card.GetComponent<RectTransform>();
            if (r == null) return;
            var p = r.anchoredPosition;
            if (Math.Abs(p.x - x) > 1e-3f) r.anchoredPosition = new Vector2(x, p.y);
        }

        /// <summary>Every card goes where the host's is, the one this player holds too: the game never drags a held belt card
        /// (CardUI.PickUp only toggles a child; the plant ghost follows the pointer), and the game's own CardUpdate, which
        /// would slide it with the others, is off while poses drive the belt.</summary>
        static void Place(ConveyManager cm, double now)
        {
            foreach (var c in HostBelt.OnBelt(cm))
            {
                if (_ids.TryGetValue(c.Pointer, out uint id) && _timeline.X(id, now) is float x) SetX(c, x);
            }
        }

        /// <summary>Once per level: whether belt cards are children of the belt segments (then moving the surface moves them
        /// too, and the card x written every frame overrules it). The ISIL does not say; this puts it in the log.</summary>
        static void LogParents(ConveyManager cm)
        {
            if (_parentLogged || cm.belts == null) return;
            var cards = HostBelt.OnBelt(cm);
            if (cards.Count == 0) return;
            _parentLogged = true;
            var seg = new HashSet<IntPtr>();
            for (int i = 0; i < cm.belts.Count; i++) if (cm.belts[i] != null) seg.Add(cm.belts[i].Pointer);
            var p = cards[0].transform.parent;
            MpLog.I.Info(LogCat.LEVEL, "belt: cards are " + (p != null && seg.Contains(p.Pointer) ? "children of a belt segment" : "not children of a belt segment (parent " + (p == null ? "none" : p.name) + ")"));
        }

        /// <summary>This copy's card list in the host's order (its slots).</summary>
        static void Order(ConveyManager cm)
        {
            var cards = HostBelt.OnBelt(cm);
            var byId = new Dictionary<uint, CardUI>();
            foreach (var c in cards) if (_ids.TryGetValue(c.Pointer, out uint id)) byId[id] = c;
            var want = _timeline.Sorted(cards.Select(c => _ids.TryGetValue(c.Pointer, out uint id) ? id : uint.MaxValue)).ToList();
            var sorted = new List<CardUI>();
            foreach (uint id in want) if (id != uint.MaxValue && byId.TryGetValue(id, out var c)) sorted.Add(c);
            sorted.AddRange(cards.Where(c => !_ids.ContainsKey(c.Pointer)));
            if (sorted.Count == cards.Count && sorted.Select(c => c.Pointer).SequenceEqual(cards.Select(c => c.Pointer))) return;
            cm.cardsOnBelt.Clear();
            foreach (var c in sorted) cm.cardsOnBelt.Add(c);
        }

        /// <summary>Another player holds a card: it looks picked up here too (the game's own held look: its fourth child on),
        /// and cannot be picked a second time on this screen; the look is on the delayed clock the card's motion is on. Cards
        /// this player holds itself are the game's business, unless the host says another player holds that card too: then
        /// this player's is put back.</summary>
        static void Held(ConveyManager cm, CardUI? mine, double hostNow)
        {
            var j = Net.Join;
            byte me = j?.MyId ?? 255;
            var now = new HashSet<uint>();
            if (mine != null && _ids.TryGetValue(mine.Pointer, out uint carried) && !_hidden.ContainsKey(carried)
                && _timeline.HolderOf(carried) is byte other && other != me) DropCarried(mine, other);
            foreach (var c in HostBelt.OnBelt(cm))
            {
                if (!_ids.TryGetValue(c.Pointer, out uint id) || (mine != null && mine.Pointer == c.Pointer)) continue;
                if (_timeline.HolderAt(id, hostNow) is byte who && who != me && !_hidden.ContainsKey(id)) { now.Add(id); Look(c, true); }
                else if (_heldLook.Contains(id)) Look(c, false);
            }
            _heldLook.Clear();
            foreach (uint id in now) _heldLook.Add(id);
        }

        /// <summary>Another player was first on the card this player carries: it goes back on the belt, with a short note.</summary>
        internal static void DropCarried(CardUI card, byte other)
        {
            try
            {
                var m = Mouse.Instance;
                card.PutDown();
                m?.ClearItemOnMouse(true);
                NoteHeldBy(other);
                MpLog.I.Info(LogCat.INPUT, $"belt: card {IdOf(card.Pointer)} is held by player {other}; mine put back");
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.INPUT, "belt: put back: " + ex.Message); }
        }

        internal static void Look(CardUI c, bool held)
        {
            var t = c.transform;
            if (t.childCount > 3) t.GetChild(3).gameObject.SetActive(held);
            c.isPickUp = held;
        }

        // ---------------------------------------------------------------- this friend plants from the belt

        /// <summary>This friend planted this belt card: the request is on its way. The card leaves this screen at once; the host's
        /// refusal puts it back (Restore).</summary>
        public static void Planting(uint id, CardUI card)
        {
            if (id == 0 || _hidden.ContainsKey(id)) return;
            _hidden[id] = card.transform.localScale;
            card.transform.localScale = Vector3.zero;
        }

        /// <summary>The host did not take the plant: the card is back on the belt.</summary>
        public static void Restore(uint id)
        {
            if (!_hidden.TryGetValue(id, out var scale)) return;
            _hidden.Remove(id);
            var cm = HostBelt.Belt;
            if (cm == null) return;
            foreach (var c in HostBelt.OnBelt(cm))
                if (IdOf(c.Pointer) == id) c.transform.localScale = scale;
        }

        /// <summary>The host planted with this card: it leaves the belt now (the next snapshot agrees).</summary>
        public static void Used(uint id)
        {
            _hidden.Remove(id);
            _timeline.Forbid(id);
            if (_state != null)
            {
                // Cards and Xs are parallel: drop the same entry from both so the indexes stay aligned.
                var keep = Enumerable.Range(0, _state.Cards.Length).Where(i => _state.Cards[i].Id != id).ToArray();
                _state = _state with { Cards = keep.Select(i => _state.Cards[i]).ToArray(), Xs = keep.Where(i => i < _state.Xs.Length).Select(i => _state.Xs[i]).ToArray() };
            }
            var cm = HostBelt.Belt;
            if (cm == null) return;
            foreach (var c in HostBelt.OnBelt(cm))
                if (IdOf(c.Pointer) == id) { _ids.Remove(c.Pointer); HostBelt.Destroy(cm, c); }
        }
    }
}
