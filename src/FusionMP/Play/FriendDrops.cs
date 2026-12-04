using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Mirror;
using Il2Cpp;
using UnityEngine;

namespace FusionMP.Play
{
    /// <summary>Vasebreaker, friend side: shows the host's lying cards with the game's own dropped card; picking one up
    /// asks the host for it. A card the host gave stays here until planted. Main thread only.</summary>
    public static class FriendDrops
    {
        static readonly Dictionary<uint, DroppedCard> _cards = new Dictionary<uint, DroppedCard>();
        static readonly Dictionary<IntPtr, uint> _ids = new Dictionary<IntPtr, uint>();
        static readonly HashSet<uint> _mine = new HashSet<uint>(), _asked = new HashSet<uint>(), _gone = new HashSet<uint>();

        public static int Count => _cards.Count;
        public static uint IdOf(IntPtr card) => _ids.TryGetValue(card, out uint id) ? id : 0;

        public static void Reset()
        {
            foreach (var id in _cards.Keys.ToList()) Destroy(id);
            _cards.Clear(); _ids.Clear(); _mine.Clear(); _asked.Clear(); _gone.Clear();
        }

        static void Destroy(uint id)
        {
            if (!_cards.TryGetValue(id, out var c)) return;
            _cards.Remove(id);
            try
            {
                if (c == null) return;
                _ids.Remove(c.Pointer);
                var m = Mouse.Instance;
                if (m != null && m.theCardOnMouse != null && m.theCardOnMouse.Pointer == c.Pointer) m.ClearItemOnMouse(false);
                UnityEngine.Object.Destroy(c.gameObject);
            }
            catch (Exception ex) { MpLog.I.Warn(LogCat.SPAWN, "vases: removing a card: " + ex.Message); }
        }

        public static void Take(DropState s)
        {
            var listed = new HashSet<uint>();
            foreach (var d in s.Cards)
            {
                listed.Add(d.Id);
                if (_gone.Contains(d.Id) || _mine.Contains(d.Id)) continue;
                var at = new Vector2(d.X, d.Y);
                if (!_cards.TryGetValue(d.Id, out var c) || c == null)
                {
                    LogicBlocks.MirrorCall = true;
                    try { c = Lawnf.SetDroppedCard(at, (PlantType)d.Type, 0); }
                    catch (Exception ex) { MpLog.I.Warn(LogCat.SPAWN, $"vases: card {d.Id} (plant {d.Type}) not made: {ex.Message}"); continue; }
                    finally { LogicBlocks.MirrorCall = false; }
                    if (c == null) continue;
                    c.lifeTime = 100000f;   // the host decides when it fades
                    _cards[d.Id] = c; _ids[c.Pointer] = d.Id;
                }
                var held = Mouse.Instance != null ? Mouse.Instance.theCardOnMouse : null;
                if (held == null || held.Pointer != c.Pointer) c.transform.position = new Vector3(d.X, d.Y, c.transform.position.z);
            }
            foreach (var id in _cards.Keys.ToList())
                if (!listed.Contains(id) && !_mine.Contains(id) && !_asked.Contains(id)) Destroy(id);
        }

        /// <summary>The card just picked up that the host has not been asked for yet; 0 when none.</summary>
        public static uint NewlyHeld()
        {
            var held = Mouse.Instance != null ? Mouse.Instance.theCardOnMouse : null;
            if (held == null) return 0;
            uint id = IdOf(held.Pointer);
            return id != 0 && !_mine.Contains(id) && _asked.Add(id) ? id : 0;
        }

        public static void Given(uint id) { _asked.Remove(id); _mine.Add(id); }

        /// <summary>Someone else was first, it faded, or the host holds it: gone from here; listed again, it comes back.</summary>
        public static void Refused(uint id) { _asked.Remove(id); Destroy(id); }

        /// <summary>A refused planting: the card stays this player's, set down where it was.</summary>
        public static bool SetDownHeld()
        {
            var m = Mouse.Instance;
            var c = m?.theCardOnMouse;
            if (m == null || c == null || IdOf(c.Pointer) == 0) return false;
            c.PutDown();
            m.ClearItemOnMouse(false);   // true would destroy the card
            return true;
        }

        public static void Used(uint id) { if (_cards.ContainsKey(id)) { _mine.Remove(id); _gone.Add(id); Destroy(id); } }
    }
}
