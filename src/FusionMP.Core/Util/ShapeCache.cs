using System;
using System.Collections.Generic;

namespace FusionMP.Core.Util
{
    /// <summary>
    /// Values kept by method shape: return type, argument types (in order) and calling convention, all compared exactly.
    /// Start-up work 2026-12-08: Harmony's delegate types are reused through this (see Compat.DelegateTypeCache).
    /// Not thread safe: the caller locks.
    /// </summary>
    public sealed class ShapeCache<T> where T : class
    {
        sealed class Key : IEquatable<Key>
        {
            readonly Type _ret;
            readonly Type[] _args;
            readonly int? _conv;
            readonly int _hash;

            public Key(Type ret, Type[] args, int? conv)
            {
                _ret = ret;
                _args = (Type[])args.Clone();
                _conv = conv;
                var h = new HashCode();
                h.Add(ret);
                foreach (var a in _args) h.Add(a);
                h.Add(conv);
                _hash = h.ToHashCode();
            }

            public bool Equals(Key? o)
            {
                if (o is null || o._hash != _hash || o._ret != _ret || o._conv != _conv || o._args.Length != _args.Length) return false;
                for (int i = 0; i < _args.Length; i++)
                    if (o._args[i] != _args[i]) return false;
                return true;
            }

            public override bool Equals(object? obj) => Equals(obj as Key);
            public override int GetHashCode() => _hash;
        }

        readonly Dictionary<Key, T> _map = new Dictionary<Key, T>();

        public int Hits { get; private set; }
        public int Misses { get; private set; }
        public int Count => _map.Count;

        public bool TryGet(Type ret, Type[] args, int? conv, out T value)
        {
            if (_map.TryGetValue(new Key(ret, args, conv), out var v)) { Hits++; value = v; return true; }
            Misses++;
            value = null!;
            return false;
        }

        /// <summary>Keeps the first value stored for a shape.</summary>
        public void Add(Type ret, Type[] args, int? conv, T value) => _map.TryAdd(new Key(ret, args, conv), value);
    }
}
