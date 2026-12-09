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

        static readonly Dictionary<IntPtr, uint> _ids = new Dictionary<IntPtr, uint>();   // cards on the host's belt
        static readonly Dictionary<byte, (string Sent, long Due)> _sent = new Dictionary<byte, (string, long)>();
        static uint _next = 1;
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
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "belt: " + ex); }
        }

        public static void Reset()
        {
            Deal = null;
            _ids.Clear(); _sent.Clear();
        }

        static void Members(FusionMP.Core.Session.HostSession h)
        {
            var deal = Deal!;
            foreach (var id in h.JoinOrder)
            {
                if (!h.MirrorsTo(id)) continue;
                string name = h.Players.FirstOrDefault(p => p.Id == id)?.Name ?? ("player " + id);
                if (deal.NameOf(id) == name) continue;
                deal.Seat(id, name);
                _sent.Remove(id);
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
            // New cards from the game: each to the next player.
            foreach (var c in here)
            {
                if (_ids.ContainsKey(c.Pointer) || !IsPlantCard(c)) continue;   // a special card stays the host's and takes no turn
                uint id = _next++;
                int plant = (int)c.thePlantType;
                Deal!.Deal(id, plant);
                _ids[c.Pointer] = id;
                MpLog.I.Info(LogCat.LEVEL, $"belt: card {id} ({(PlantType)plant}) on the belt");
            }
            // A friend used one: it leaves the host's belt too.
            var left = new HashSet<uint>(Deal!.Of(0).Select(x => x.Id));
            foreach (var c in OnBelt(cm))
                if (_ids.TryGetValue(c.Pointer, out uint taken) && !left.Contains(taken)) { _ids.Remove(c.Pointer); Destroy(cm, c); }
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
            if (cm != null) foreach (var c in OnBelt(cm)) if (_ids.TryGetValue(c.Pointer, out uint cid)) spot[cid] = c.transform.localPosition.x;
            foreach (var id in Deal!.Players)
            {
                if (!h.MirrorsTo(id)) continue;
                var cards = Deal!.Of(id).ToArray();
                string key = string.Join(",", cards.Select(c => c.Id));
                if (_sent.TryGetValue(id, out var s) && s.Sent == key && now < s.Due) continue;
                var sent = cards.Take(BeltDeal.Cap).ToArray();
                h.SendBelt(id, new BeltState(seq, sent) { Xs = sent.Select(c => spot.TryGetValue(c.Id, out float x) ? x : float.NaN).ToArray() });
                _sent[id] = (key, now + SendEveryMs);
            }
        }

        /// <summary>This host card's number (bot listing), or 0.</summary>
        public static uint IdOf(IntPtr card) => _ids.TryGetValue(card, out uint id) ? id : 0;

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
