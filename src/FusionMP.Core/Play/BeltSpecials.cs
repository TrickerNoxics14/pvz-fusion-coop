using System.Collections.Generic;
using System.Linq;

namespace FusionMP.Core.Play
{
    /// <summary>The special cards on the host's conveyor belt (Element levels): each game object gets a belt number once, a
    /// friend's request names it by that number and its kind, and each card is used once. A used card's game object lives to
    /// the end of the frame (Object.Destroy), so it stays known as spent until it is really gone. Main thread only.</summary>
    public sealed class BeltSpecials<TKey> where TKey : notnull
    {
        readonly List<(uint Id, byte Kind, TKey Key)> _active = new List<(uint, byte, TKey)>();
        readonly HashSet<TKey> _spent = new HashSet<TKey>();

        /// <summary>Numbers a card that is on the belt now. False when this object has a number already or was used.</summary>
        public bool Add(TKey key, uint id, byte kind)
        {
            if (_spent.Contains(key) || _active.Any(a => EqualityComparer<TKey>.Default.Equals(a.Key, key))) return false;
            _active.Add((id, kind, key));
            return true;
        }

        /// <summary>The card with this number and kind is used now: false when there is none (never, gone, already used, or another
        /// kind), so it is never used twice.</summary>
        public bool TryUse(uint id, byte kind, out TKey key)
        {
            int i = _active.FindIndex(a => a.Id == id && a.Kind == kind);
            if (i < 0) { key = default!; return false; }
            key = _active[i].Key;
            _active.RemoveAt(i);
            _spent.Add(key);
            return true;
        }

        /// <summary>Forgets every card whose object is no longer on the belt, used or not.</summary>
        public void Prune(ISet<TKey> present)
        {
            _active.RemoveAll(a => !present.Contains(a.Key));
            _spent.RemoveWhere(k => !present.Contains(k));
        }

        /// <summary>This object has a number (on the belt) or was used and still lives: it is not a new card.</summary>
        public bool Known(TKey key) => _spent.Contains(key) || IdOf(key) != 0;

        public uint IdOf(TKey key) { foreach (var a in _active) if (EqualityComparer<TKey>.Default.Equals(a.Key, key)) return a.Id; return 0; }
        public byte KindOf(TKey key) { foreach (var a in _active) if (EqualityComparer<TKey>.Default.Equals(a.Key, key)) return a.Kind; return 0; }

        /// <summary>The cards on the belt now (not used), in the order they came.</summary>
        public IReadOnlyList<(uint Id, byte Kind, TKey Key)> All => _active;

        /// <summary>The host clicked this card itself: spent, so a friend's request in the same frame (the object lives until
        /// the frame ends) is refused. Idempotent.</summary>
        public void MarkSpent(TKey key)
        {
            _active.RemoveAll(a => EqualityComparer<TKey>.Default.Equals(a.Key, key));
            _spent.Add(key);
        }

        /// <summary>A friend's use failed (the click threw): the card is still on the host's belt, listed again as it was.</summary>
        public void Restore(TKey key, uint id, byte kind)
        {
            _spent.Remove(key);
            if (!_active.Any(a => EqualityComparer<TKey>.Default.Equals(a.Key, key))) _active.Add((id, kind, key));
        }

        public void Clear() { _active.Clear(); _spent.Clear(); }
    }
}
