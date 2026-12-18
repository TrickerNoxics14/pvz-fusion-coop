using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Level;
using HarmonyLib;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Play
{
    /// <summary>
    /// Conveyor levels in co-op: one belt for everyone (owner 2026-12-05). The host's game makes the cards; each friend's
    /// belt is made to match (FriendBelt, from a snapshot). Whoever uses a card first takes it. Main thread.
    /// </summary>
    public static class HostBelt
    {
        const long SendEveryMs = 1000;

        public static bool HooksOk { get; private set; }

        /// <summary>The deal of the running conveyor level, or null.</summary>
        public static BeltDeal? Deal { get; private set; }

        static readonly Dictionary<IntPtr, uint> _ids = new Dictionary<IntPtr, uint>();   // plant cards on the host's belt
        // Special cards (Element levels: SpecialCard.GetCard through ConveyManager.ElementCardEffect). They take no turn and are no
        // deal; they have a belt number, friends see them and may ask the host to click one (UseSpecial).
        static readonly BeltSpecials<IntPtr> _specials = new BeltSpecials<IntPtr>();
        static readonly HashSet<IntPtr> _badSpecials = new HashSet<IntPtr>();   // a special card of a kind no friend can be told about
        static readonly Dictionary<byte, (string Sent, long Due)> _sent = new Dictionary<byte, (string, long)>();
        static uint _next = 1;
        static BeltPoseSender _pose = new BeltPoseSender();
        static BeltScrollTracker _scroll = new BeltScrollTracker();   // per level (Reset): the total sent stays small
        static int _frameErrors, _poseDrops;
        static float _speed, _speedFrom; static long _speedAt;
        static readonly BeltHolds _holds = new BeltHolds();   // the first friend to name a card keeps it
        static readonly MirrorEdge _mirrorEdge = new MirrorEdge();
        static bool _making;   // our own call of the game's card maker

        public static void Apply(HarmonyLib.Harmony h, Action<string> requiredFailed)
        {
            bool Hook(string m, string? pre, string? post)
            {
                string name = "ConveyManager." + m + " (belt)";
                HarmonyMethod? M(string? n) => n == null ? null : new HarmonyMethod(typeof(HostBelt).GetMethod(n, BindingFlags.Static | BindingFlags.NonPublic));
                if (Patches.TryPatch(h, AccessTools.Method(typeof(ConveyManager), m), name, M(pre), M(post), exclusive: true)) return true;
                requiredFailed(name);
                return false;
            }
            bool a = Hook("NewCardUpdate", nameof(NewCardPre), null);
            bool b = Hook("GetCardCount", null, nameof(CardCountPost));
            HooksOk = a && b;
            // The game's own click on a special belt card (each kind overrides ClickedEvent): on the host it marks the card spent,
            // on a friend it becomes a request to the host. Required for friends to use special cards.
            foreach (var t in new[] { typeof(ElementChaosCard), typeof(ElementUpgrade), typeof(ElementDefenceCard), typeof(ElementBuffCard) })
                if (!Patches.TryPatch(h, AccessTools.DeclaredMethod(t, nameof(SpecialCard.ClickedEvent)), t.Name + ".ClickedEvent (belt)",
                        new HarmonyMethod(typeof(HostBelt).GetMethod(nameof(SpecialClickPre), BindingFlags.Static | BindingFlags.NonPublic)), null, exclusive: false))
                    requiredFailed(t.Name + ".ClickedEvent (belt)");   // a friend would run the effect on its own belt only
        }

        /// <summary>The game's own click on a special belt card (it finds the card with its own UI hit test). On the host: spent at
        /// once. On a friend: never run here (a copy's effect would change only this belt); the host's game clicks its card.</summary>
        static bool SpecialClickPre(SpecialCard __instance)
        {
            if (Net.Join != null && FriendPlay.Active)
            {
                FriendPlay.UseSpecial(__instance); return false;
            }
            HostClickedSpecial(__instance);
            return true;
        }

        /// <summary>The belt of this copy, or null.</summary>
        internal static ConveyManager? Belt => ConveyManager.Instance is { } c && c != null && c.cardsOnBelt != null ? c : null;

        internal static List<CardUI> OnBelt(ConveyManager cm)
        {
            var l = new List<CardUI>();
            for (int i = 0; i < cm.cardsOnBelt.Count; i++) { var c = cm.cardsOnBelt[i]; if (c != null) l.Add(c); }
            return l;
        }

        internal static bool IsPlantCard(CardUI c) => c.gameObject.name.StartsWith("BeltCard", StringComparison.Ordinal);

        /// <summary>One more card with this plant on this copy's belt, made by the game's own method; the belt's timer and
        /// card count stay as they were. Null when the game made none.</summary>
        internal static CardUI? Make(ConveyManager cm, int plant)
        {
            int n = cm.cardsOnBelt.Count, count = cm.cardCount;
            float time = cm.time;
            _making = true;
            try
            {
                cm.time = cm.interval + 1f;
                cm.NewCardUpdate();
            }
            finally { _making = false; }
            cm.time = time;
            cm.cardCount = count;
            if (cm.cardsOnBelt.Count <= n) return null;
            var card = cm.cardsOnBelt[cm.cardsOnBelt.Count - 1];
            if (!IsPlantCard(card)) { Destroy(cm, card); return null; }   // the game made a special card instead (Element levels): not a copy of a plant card
            card.thePlantType = (PlantType)plant;   // before its first frame, so its picture follows (probe m3k)
            return card;
        }

        internal static void Destroy(ConveyManager cm, CardUI card)
        {
            cm.cardsOnBelt.Remove(card);
            var m = Mouse.Instance;
            if (m != null && m.theCardOnMouse != null && m.theCardOnMouse.Pointer == card.Pointer) { card.PutDown(); m.ClearItemOnMouse(true); }
            UnityEngine.Object.Destroy(card.gameObject);
        }

        /// <summary>The host plays a conveyor level together: every frame while it runs.</summary>
        public static void Frame(uint seq)
        {
            var h = Net.Host;
            var cm = Belt;
            if (h == null || cm == null || !HostDriver.Belt) return;
            if (Deal == null)
            {
                Deal = new BeltDeal { Shared = true }; Deal.Join(0);
                MpLog.I.Info(LogCat.LEVEL, $"level {seq}: conveyor; one belt for everyone");
            }
            try
            {
                Members(h);
                Cards(cm);
                Send(h, seq);
                HeldLooks(cm, h);
            }
            catch (Exception ex) { if (_frameErrors++ < 5) MpLog.I.Error(LogCat.ERROR, "belt: " + ex + (_frameErrors == 5 ? " (further belt errors are not logged)" : "")); }
        }

        public static void Reset()
        {
            Deal = null;
            _ids.Clear(); _sent.Clear(); _heldLook.Clear(); _specials.Clear(); _badSpecials.Clear();
            _pose = new BeltPoseSender(); _speed = 0f; _speedFrom = 0f; _speedAt = 0;
            _scroll = new BeltScrollTracker();
            _holds.Clear(); _mirrorEdge.Clear();
        }

        static void Members(FusionMP.Core.Session.HostSession h)
        {
            var deal = Deal!;
            foreach (var id in h.JoinOrder)
            {
                bool mirrored = h.MirrorsTo(id);
                bool back = _mirrorEdge.Rose(id, mirrored);
                if (!mirrored) continue;
                string name = h.Players.FirstOrDefault(p => p.Id == id)?.Name ?? ("player " + id);
                if (deal.NameOf(id) == name)
                {
                    if (back) { _pose = new BeltPoseSender(); MpLog.I.Info(LogCat.LEVEL, $"belt: player {id} ({name}) is back; the exact belt goes to it at once"); }   // a rejoin: no empty belt until the next heartbeat
                    continue;
                }
                deal.Seat(id, name);
                _sent.Remove(id);
                _pose = new BeltPoseSender();   // the newcomer gets the exact belt at once
                MpLog.I.Info(LogCat.LEVEL, $"belt: player {id} ({name}) takes turns with {deal.Of(id).Count} card(s)");
            }
            foreach (var id in deal.Players.ToList())
            {
                if (id == 0) continue;
                // Waited for: its cards stay. "Continue without": they go to the others.
                string name = deal.NameOf(id);
                if (h.MirrorsTo(id) || h.WaitingFor.Contains(name)) { if (!h.MirrorsTo(id)) _sent.Remove(id); continue; }
                int n = deal.Of(id).Count;
                deal.Drop(id);
                _sent.Remove(id);
                MpLog.I.Info(LogCat.LEVEL, $"belt: going on without player {id} ({name}); {n} card(s) dealt to the others");
            }
        }

        static void Cards(ConveyManager cm)
        {
            var here = OnBelt(cm);
            var present = new HashSet<IntPtr>(here.Select(c => c.Pointer));
            // The host used one of its own.
            foreach (var kv in _ids.Where(kv => !present.Contains(kv.Key)).ToList()) { _ids.Remove(kv.Key); Deal!.Remove(kv.Value); }
            _specials.Prune(present);
            _badSpecials.RemoveWhere(p => !present.Contains(p));
            // New cards from the game: each to the next player.
            foreach (var c in here)
            {
                if (_ids.ContainsKey(c.Pointer)) continue;
                if (!IsPlantCard(c)) { NewSpecial(c); continue; }   // a special card stays the host's and takes no turn
                uint id = _next++;
                int plant = (int)c.thePlantType;
                Deal!.Deal(id, plant);
                _ids[c.Pointer] = id;
                MpLog.I.Info(LogCat.LEVEL, $"belt: card {id} ({(PlantType)plant}) on the belt");
            }
            // A special card's click (the host's or a friend's) changed a plant card's plant: the deal follows, friends are told.
            foreach (var c in here)
                if (_ids.TryGetValue(c.Pointer, out uint rid) && Deal!.Retype(rid, (int)c.thePlantType))
                    MpLog.I.Info(LogCat.LEVEL, $"belt: card {rid} is now {c.thePlantType} (a special card changed it)");
            // A friend used one: it leaves the host's belt too.
            var left = new HashSet<uint>(Deal!.Of(0).Select(x => x.Id));
            foreach (var c in OnBelt(cm))
                if (_ids.TryGetValue(c.Pointer, out uint taken) && !left.Contains(taken)) { _ids.Remove(c.Pointer); Destroy(cm, c); }
        }

        /// <summary>A card on the belt that is no plant card: when it is one of the game's special cards it gets a belt number.</summary>
        static void NewSpecial(CardUI c)
        {
            if (_badSpecials.Contains(c.Pointer) || _specials.Known(c.Pointer)) return;
            var sp = c.TryCast<SpecialCard>();
            int kind = sp == null ? 0 : (int)sp.theCardType;
            if (sp == null || kind < 1 || kind > BeltPose.MaxKind)
            {
                _badSpecials.Add(c.Pointer);
                MpLog.I.Warn(LogCat.LEVEL, $"belt: card {c.gameObject.name} on the belt is neither a plant card nor a known special card (kind {kind}); friends do not see it");
                return;
            }
            uint id = _next++;
            if (_specials.Add(c.Pointer, id, (byte)kind)) MpLog.I.Info(LogCat.LEVEL, $"belt: special card {id} ({sp.theCardType}) on the belt");
        }

        static bool _usingForFriend;

        /// <summary>The click of the card's own kind. A call through SpecialCard runs the base method (the interop call does not
        /// dispatch virtually), which has no click handler on a belt card and throws.</summary>
        static void ClickOwn(SpecialCard sp)
        {
            var chaos = sp.TryCast<ElementChaosCard>(); if (chaos != null) { chaos.ClickedEvent(); return; }
            var up = sp.TryCast<ElementUpgrade>(); if (up != null) { up.ClickedEvent(); return; }
            var def = sp.TryCast<ElementDefenceCard>(); if (def != null) { def.ClickedEvent(); return; }
            var buff = sp.TryCast<ElementBuffCard>(); if (buff != null) { buff.ClickedEvent(); return; }
            throw new InvalidOperationException($"special card of kind {sp.theCardType} is none of the four belt kinds");
        }

        /// <summary>The game's own click on a special card, on the host (each kind overrides ClickedEvent): spent at once, so a
        /// friend's request handled in the same frame (the card lives until the frame ends) cannot use it a second time.</summary>
        internal static void HostClickedSpecial(SpecialCard card)
        {
            if (_usingForFriend || Net.Host == null || card == null) return;
            _specials.MarkSpent(card.Pointer);
        }

        /// <summary>A friend clicked this special card: the host's game clicks it, once (the same call the game's own click makes), so
        /// its effect happens here and reaches everyone as the host's own would. Refused when it is gone, used already or another kind.</summary>
        internal static Reason UseSpecial(uint id, int kind, int owner)
        {
            var cm = Belt;
            if (cm == null || Deal == null) return Reason.Unsupported;
            if (!_specials.TryUse(id, (byte)kind, out IntPtr ptr))
            {
                MpLog.I.Info(LogCat.INPUT, $"play: player {owner}: special card {id} ({kind}) is gone, used already or another kind");
                return Reason.Refused;
            }
            foreach (var c in OnBelt(cm))
            {
                if (c.Pointer != ptr) continue;
                var sp = c.TryCast<SpecialCard>();
                if (sp == null) return Reason.Refused;
                try
                {
                    _usingForFriend = true;
                    try { ClickOwn(sp); }   // the card's own effect (it removes itself)
                    finally { _usingForFriend = false; }
                    MpLog.I.Info(LogCat.INPUT, $"play: player {owner} used special card {id} ({sp.theCardType})");
                    return Reason.Ok;
                }
                catch (Exception ex)
                {
                    MpLog.I.Error(LogCat.ERROR, $"play: special card {id} ({kind}) threw when player {owner} used it: {ex}");
                    if (c != null) _specials.Restore(ptr, id, (byte)kind);   // still on the belt: friends keep seeing it
                    return Reason.Refused;
                }
            }
            return Reason.Refused;
        }

        /// <summary>Before a friend's request is judged: a card the host has just used is no longer there to take.</summary>
        public static void Refresh()
        {
            var cm = Belt;
            if (Deal != null && cm != null) Cards(cm);
        }

        static void Send(FusionMP.Core.Session.HostSession h, uint seq)
        {
            long now = FusionMP.Net.NowMs();
            var spot = new Dictionary<uint, float>();
            var cm = Belt;
            if (cm != null) foreach (var c in OnBelt(cm)) if (_ids.TryGetValue(c.Pointer, out uint cid)) { var rc = Rect(c); if (rc != null) spot[cid] = rc.anchoredPosition.x; }
            foreach (var id in Deal!.Players)
            {
                if (!h.MirrorsTo(id)) continue;
                var cards = Deal!.Of(id).ToArray();
                string key = BeltDeal.Signature(cards);
                if (_sent.TryGetValue(id, out var s) && s.Sent == key && now < s.Due) continue;
                var sent = cards.Take(BeltDeal.Cap).ToArray();
                h.SendBelt(id, new BeltState(seq, sent) { Xs = sent.Select(c => spot.TryGetValue(c.Id, out float x) ? x : float.NaN).ToArray() });
                _sent[id] = (key, now + SendEveryMs);
            }
            SendPose(h, seq, now);
        }

        // ---------------------------------------------------------------- exact belt (real sync)

        static RectTransform? Rect(Component c) => c == null ? null : c.GetComponent<RectTransform>();

        /// <summary>The host belt's cards as the game has them now: x, place in the game's list (special cards take a place
        /// too, so a friend's order matches), and who holds each (a friend's cursor names the card it carries).</summary>
        /// <summary>The belt cards friends hold now, by card number (a friend's cursor names the card it carries; only a card
        /// this belt really has counts: the wire is not trusted).</summary>
        static Dictionary<uint, byte> FriendHolds(FusionMP.Core.Session.HostSession h)
        {
            var ours = new HashSet<uint>(_ids.Values);
            var claims = h.FriendCursors().Where(c => c.Card != 0 && c.Item == CursorItem.Plant).Select(c => (c.Player, c.Card)).ToList();
            var mine = Mouse.Instance?.theCardOnMouse;   // the host's own hold counts as a claim (player 0), kept while it is first
            if (mine != null && _ids.TryGetValue(mine.Pointer, out uint mid)) claims.Add((0, mid));
            return _holds.Update(claims, ours);
        }

        /// <summary>May this player plant belt card <paramref name="id"/>? Not while someone else holds it.</summary>
        internal static bool MayPlant(uint id, byte who)
        {
            var h = Net.Host;
            return h == null || BeltHolds.MayUse(FriendHolds(h), id, who);
        }

        /// <summary>A friend holds this belt card (the host cannot pick it up then).</summary>
        internal static bool HeldByFriend(CardUI card) => FriendHolder(card) != null;

        /// <summary>The friend holding this belt card, or null.</summary>
        internal static byte? FriendHolder(CardUI card)
        {
            var h = Net.Host;
            if (h == null || card == null || !_ids.TryGetValue(card.Pointer, out uint id)) return null;
            return FriendHolds(h).TryGetValue(id, out byte who) && who != 0 ? who : (byte?)null;   // 0 is the host itself
        }

        static readonly HashSet<IntPtr> _heldLook = new HashSet<IntPtr>();

        /// <summary>The host shows a card a friend holds the way the game shows a held card (as friends show each other's).</summary>
        static void HeldLooks(ConveyManager cm, FusionMP.Core.Session.HostSession h)
        {
            var holds = FriendHolds(h);
            var mine = Mouse.Instance?.theCardOnMouse;
            // A friend was first on the card the host carries (both picked in one moment): the host's goes back.
            if (mine != null && _ids.TryGetValue(mine.Pointer, out uint carried) && holds.TryGetValue(carried, out byte first) && first != 0) FriendBelt.DropCarried(mine, first);
            var now = new HashSet<IntPtr>();
            foreach (var c in OnBelt(cm))
            {
                if (mine != null && mine.Pointer == c.Pointer) continue;
                if (_ids.TryGetValue(c.Pointer, out uint id) && holds.ContainsKey(id)) { now.Add(c.Pointer); FriendBelt.Look(c, true); }
                else if (_heldLook.Contains(c.Pointer)) FriendBelt.Look(c, false);
            }
            _heldLook.Clear();
            foreach (var p in now) _heldLook.Add(p);
        }

        static BeltPoseCard[] PoseCards(ConveyManager cm, FusionMP.Core.Session.HostSession h)
        {
            var held = FriendHolds(h);
            var list = new List<BeltPoseCard>();
            for (int i = 0; i < cm.cardsOnBelt.Count && list.Count < BeltDeal.Cap; i++)
            {
                var c = cm.cardsOnBelt[i];
                if (c == null) continue;
                if (!_ids.TryGetValue(c.Pointer, out uint id)) { SpecialPose(c, i, list); continue; }
                var r = Rect(c);
                if (r == null) continue;
                if (!BeltPose.Ok(r.anchoredPosition.x, BeltPose.MaxX)) { Dropped("card " + id + " x " + r.anchoredPosition.x); continue; }   // a bad card is not sent
                bool isHeld = held.TryGetValue(id, out byte who);
                list.Add(new BeltPoseCard(id, r.anchoredPosition.x, (byte)Math.Min(i, BeltPose.MaxSlot), isHeld, isHeld ? Math.Min(who, BeltPose.MaxHolder) : (byte)0));
            }
            return list.ToArray();
        }

        /// <summary>A special card in the pose: its kind and the look the host's has (y and scale), for the friend to draw it.</summary>
        static void SpecialPose(CardUI c, int slot, List<BeltPoseCard> list)
        {
            uint id = _specials.IdOf(c.Pointer);
            var r = Rect(c);
            if (id == 0 || r == null) return;
            var p = r.anchoredPosition; var s = c.transform.localScale;
            if (!BeltPose.Ok(p.x, BeltPose.MaxX) || !BeltPose.Ok(p.y, BeltPose.MaxX) || !BeltPose.Ok(s.x, BeltPose.MaxScale) || !BeltPose.Ok(s.y, BeltPose.MaxScale) || !BeltPose.Ok(s.z, BeltPose.MaxScale))
            { Dropped($"special card {id} at {p} scale {s}"); return; }
            list.Add(new BeltPoseCard(id, p.x, (byte)Math.Min(slot, BeltPose.MaxSlot), false, 0, _specials.KindOf(c.Pointer), p.y, s.x, s.y, s.z));
        }

        /// <summary>The belt surface's leftmost segment and the distance between segments (the game wraps the leftmost to the
        /// right end by that much).</summary>
        internal static bool Surface(ConveyManager cm, out float leftX, out float period)
        {
            leftX = 0f; period = 0f;
            var bs = cm.belts;
            if (bs == null || bs.Count < 2) return false;
            float min = float.MaxValue, max = float.MinValue;
            for (int i = 0; i < bs.Count; i++)
            {
                var b = bs[i]; if (b == null) continue;
                float x = b.anchoredPosition.x;
                if (x < min) min = x; if (x > max) max = x;
            }
            if (min > max) return false;
            leftX = min; period = (max - min) / (bs.Count - 1);
            return period > 0.01f && float.IsFinite(period);
        }

        static void Dropped(string what)
        {
            if (_poseDrops++ < 5) MpLog.I.Warn(LogCat.LEVEL, "belt: pose value out of range, not sent: " + what + (_poseDrops == 5 ? " (further ones are not logged)" : ""));
        }

        static void SendPose(FusionMP.Core.Session.HostSession h, uint seq, long now)
        {
            var cm = Belt;
            if (cm == null) return;
            float cum = 0f;
            if (Surface(cm, out float left, out float period))
            {
                cum = _scroll.Update(left, period);
                // The belt's speed in units per second, measured over 100+ ms (frame lengths vary).
                if (_speedAt == 0) { _speedAt = now; _speedFrom = cum; }
                else if (now - _speedAt >= 100) { _speed = (cum - _speedFrom) / ((now - _speedAt) / 1000f); _speedAt = now; _speedFrom = cum; }
            }
            if (!BeltPose.Ok(cum, BeltPose.MaxScroll) || !BeltPose.Ok(_speed, BeltPose.MaxSpeed))
            {
                Dropped($"scroll {cum} speed {_speed}");   // not sent; the friends keep the last good pose
                if (!BeltPose.Ok(_speed, BeltPose.MaxSpeed)) _speed = 0f;
                return;
            }
            var cards = PoseCards(cm, h);
            if (!_pose.Due(now, cards, _speed)) return;
            var pose = new BeltPose(seq, (uint)now, cum, _speed, cards);
            foreach (var id in Deal!.Players) if (h.MirrorsTo(id)) h.SendBeltPose(id, pose);
        }

        /// <summary>This host card's number (bot listing), or 0.</summary>
        public static uint IdOf(IntPtr card) => _ids.TryGetValue(card, out uint id) ? id : _specials.IdOf(card);

        // ---------------------------------------------------------------- hooks

        /// <summary>A friend's own belt makes nothing; the host's makes nothing while everyone's cards fill the belt.</summary>
        static bool NewCardPre(ConveyManager __instance)
        {
            if (_making) return true;
            if (FusionMP.Net.Join != null) return false;
            var deal = Deal;
            if (deal == null || FusionMP.Net.Host == null) return true;
            try { return deal.CanAdd(OnBelt(__instance).Count(c => !_ids.ContainsKey(c.Pointer))); }
            catch (Exception ex) { MpLog.I.Warn(LogCat.LEVEL, "belt: room check: " + ex.Message); return true; }
        }

        /// <summary>The game rerolls a plant already well represented on the belt; friends' cards count too.</summary>
        static void CardCountPost(PlantType theSeedType, ref int __result)
        {
            var deal = Deal;
            if (deal != null && FusionMP.Net.Host != null) __result += deal.CountOf((int)theSeedType, 0);
        }
    }
}
