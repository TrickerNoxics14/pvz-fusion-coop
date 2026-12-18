using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Play
{
    /// <summary>Vasebreaker, host side: the cards lying on the lawn are listed to friends; the first to click one takes it
    /// (owner 2026-12-04) and it becomes that player's, like a card on its own belt. Main thread only.</summary>
    public static class HostDrops
    {
        const long SendEveryMs = 150;

        /// <summary>Who took which card on the running vase level, or null on every other level.</summary>
        public static BeltDeal? Deal { get; private set; }

        static readonly Dictionary<IntPtr, uint> _ids = new Dictionary<IntPtr, uint>();
        static readonly Dictionary<uint, Vector2> _takenAt = new Dictionary<uint, Vector2>();   // lawn spot of each taken card
        static uint _next = BeltDeal.FirstDropId, _seq;
        static long _due;

        public static void Reset() { Deal = null; _ids.Clear(); _takenAt.Clear(); _seq = 0; _due = 0; }

        static IEnumerable<DroppedCard> Lying()
        {
            var held = Mouse.Instance != null ? Mouse.Instance.theCardOnMouse : null;
            foreach (var c in UnityEngine.Object.FindObjectsOfType<DroppedCard>())
                if (c != null && c.gameObject.activeInHierarchy && (held == null || held.Pointer != c.Pointer) && !OnBelt(c)) yield return c;
        }

        /// <summary>A conveyor belt card is built from the game's DroppedCard too, but it is the belt's (HostBelt sends it):
        /// listed as a lawn drop, every friend drew a second, unmasked copy of each belt card on top of its belt (2026-12-09).</summary>
        internal static bool OnBelt(DroppedCard c)
        {
            if (c.GetComponentInParent<ConveyManager>() != null) return true;
            var cm = HostBelt.Belt;   // and a card the belt's own list holds (what HostBelt sends)
            if (cm == null) return false;
            for (int i = 0; i < cm.cardsOnBelt.Count; i++) { var b = cm.cardsOnBelt[i]; if (b != null && b.Pointer == c.Pointer) return true; }
            return false;
        }

        static uint IdOf(IntPtr p)
        {
            if (!_ids.TryGetValue(p, out uint id)) _ids[p] = id = _next++;
            return id;
        }

        public static void Frame(uint seq, IEnumerable<byte> friends)
        {
            if (!Level.HostDriver.Drops) { if (Deal != null) Reset(); return; }
            if (Deal == null || _seq != seq) { Reset(); Deal = new BeltDeal(); _seq = seq; }
            // A player who left gives its taken cards back: they lie on the lawn again.
            var present = Net.Host?.Players.Select(p => p.Id).ToHashSet();
            if (present != null)
                foreach (var card in Deal.Reclaim(present.Contains))
                {
                    var at = _takenAt.TryGetValue(card.Id, out var was) ? was : new Vector2(0f, 0f);   // where it lay when taken
                    _takenAt.Remove(card.Id);
                    var c = Lawnf.SetDroppedCard(at, (PlantType)card.Type, 0);
                    MpLog.I.Info(LogCat.INPUT, $"vases: a leaver's card (plant {card.Type}) {(c != null ? "is back on the lawn" : "could not be put back")}");
                }
            long now = Net.NowMs();
            if (now < _due) return;
            _due = now + SendEveryMs;
            // Forget cards the game removed: a later card may reuse the same address.
            var alive = UnityEngine.Object.FindObjectsOfType<DroppedCard>().Where(c => c != null && !OnBelt(c)).Select(c => c.Pointer).ToHashSet();
            foreach (var gone in _ids.Keys.Where(k => !alive.Contains(k)).ToList()) _ids.Remove(gone);
            var cards = Lying().Take(DropState.MaxCards).Select(c => new DropCard(IdOf(c.Pointer),
                PacketBank.CardKey((int)c.theSeedType, (int)c.thePlantType), c.transform.position.x, c.transform.position.y)).ToArray();
            foreach (var id in friends) Net.Host?.SendDrops(id, new DropState(seq, cards));
        }

        public static int Take(uint id)
        {
            foreach (var c in Lying())
            {
                if (!_ids.TryGetValue(c.Pointer, out uint have) || have != id) continue;
                int type = PacketBank.CardKey((int)c.theSeedType, (int)c.thePlantType);
                _ids.Remove(c.Pointer);
                _takenAt[id] = new Vector2(c.transform.position.x, c.transform.position.y);
                c.gameObject.SetActive(false);   // gone this frame: a second request finds nothing
                UnityEngine.Object.Destroy(c.gameObject);
                MpLog.I.Info(LogCat.INPUT, $"vases: card {id} (plant {type}) taken");
                return type;
            }
            return -1;
        }

        public static bool Break(int row, int col)
        {
            foreach (var pot in UnityEngine.Object.FindObjectsOfType<ScaryPot>())
                if (pot != null && pot.theItemRow == row && pot.theItemColumn == col && !pot.hit) { pot.Hitted(); return true; }
            return false;
        }
    }
}
