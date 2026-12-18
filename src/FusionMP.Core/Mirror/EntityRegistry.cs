using System.Collections.Generic;

namespace FusionMP.Core.Mirror
{
    /// <summary>Prize: the win trophy (PrizeMgr, made by Lawnf.SetAward); EntityType 1 = the "fake" prefab, 0 = the real one.</summary>
    public enum EntityKind : byte { Plant = 1, Zombie = 2, Bullet = 3, Coin = 4, Mower = 5, GridItem = 6, Prize = 7, Helper = 8 }

    /// <summary>
    /// Ids for lawn entities (plan 3a Task 2). Host: Assign gives each new object an id from a counter that never goes
    /// back within a level (list index and pooled-bullet slots are never ids). Friend: Bind ties the host's id to the
    /// friend's own object. Keys are object pointers; a pointer freed and handed out again counts as a new object once
    /// its old id was removed. Main thread only.
    /// </summary>
    public sealed class EntityRegistry
    {
        readonly Dictionary<long, uint> _byKey = new Dictionary<long, uint>();
        readonly Dictionary<uint, (long Key, EntityKind Kind)> _byId = new Dictionary<uint, (long, EntityKind)>();
        uint _next = 1;

        public int Count => _byId.Count;
        public uint NextId => _next;

        public uint Assign(long key, EntityKind kind)
        {
            if (_byKey.TryGetValue(key, out uint id)) return id;
            id = _next++;
            _byKey[key] = id;
            _byId[id] = (key, kind);
            return id;
        }

        /// <summary>Friend side. False when that host id is already bound (a duplicate spawn).</summary>
        public bool Bind(uint id, long key, EntityKind kind)
        {
            if (_byId.ContainsKey(id)) return false;
            if (_byKey.TryGetValue(key, out uint old)) _byId.Remove(old);
            _byKey[key] = id;
            _byId[id] = (key, kind);
            if (id >= _next) _next = id + 1;
            return true;
        }

        public bool TryGet(long key, out uint id) => _byKey.TryGetValue(key, out id);

        public bool TryKey(uint id, out long key)
        {
            if (_byId.TryGetValue(id, out var v)) { key = v.Key; return true; }
            key = 0; return false;
        }

        public bool TryKind(uint id, out EntityKind kind)
        {
            if (_byId.TryGetValue(id, out var v)) { kind = v.Kind; return true; }
            kind = default; return false;
        }

        public bool Remove(uint id)
        {
            if (!_byId.TryGetValue(id, out var v)) return false;
            _byId.Remove(id);
            if (_byKey.TryGetValue(v.Key, out uint cur) && cur == id) _byKey.Remove(v.Key);
            return true;
        }

        /// <summary>A new level: no entities, ids from 1 again.</summary>
        public void Clear()
        {
            _byKey.Clear(); _byId.Clear(); _next = 1;
        }

        public IEnumerable<uint> Ids => _byId.Keys;
    }
}
