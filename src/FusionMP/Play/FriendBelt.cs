using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using Il2Cpp;

namespace FusionMP.Play
{
    /// <summary>A friend's conveyor belt: only the cards the host dealt to this player, made to match each BeltState.
    /// Its own game makes none (HostBelt's hook). Main thread.</summary>
    public static class FriendBelt
    {
        static readonly Dictionary<IntPtr, uint> _ids = new Dictionary<IntPtr, uint>();
        static BeltState? _state;

        /// <summary>This friend card's number, or 0 (not a dealt belt card).</summary>
        public static uint IdOf(IntPtr card) => _ids.TryGetValue(card, out uint id) ? id : 0;

        public static void Reset() { _ids.Clear(); _state = null; }

        public static void Take(BeltState s) => _state = s;

        /// <summary>Every frame of friend play: the belt matches the last snapshot.</summary>
        public static void Frame()
        {
            var s = _state;
            var cm = HostBelt.Belt;
            if (s == null || cm == null) return;
            try
            {
                var wanted = new HashSet<uint>(s.Cards.Select(c => c.Id));
                var have = new HashSet<uint>();
                foreach (var c in HostBelt.OnBelt(cm))
                {
                    if (_ids.TryGetValue(c.Pointer, out uint id) && wanted.Contains(id) && have.Add(id)) continue;
                    _ids.Remove(c.Pointer);
                    HostBelt.Destroy(cm, c);
                }
                foreach (var card in s.Cards)
                {
                    if (have.Contains(card.Id)) continue;
                    var made = HostBelt.Make(cm, card.Type);
                    if (made == null) break;
                    _ids[made.Pointer] = card.Id;
                }
            }
            catch (Exception ex) { MpLog.I.Error(LogCat.ERROR, "belt: friend: " + ex); }
        }

        /// <summary>The host planted with this card: it leaves the belt now (the next snapshot agrees).</summary>
        public static void Used(uint id)
        {
            if (_state != null) _state = _state with { Cards = _state.Cards.Where(c => c.Id != id).ToArray() };
            var cm = HostBelt.Belt;
            if (cm == null) return;
            foreach (var c in HostBelt.OnBelt(cm))
                if (IdOf(c.Pointer) == id) { _ids.Remove(c.Pointer); HostBelt.Destroy(cm, c); }
        }
    }
}
