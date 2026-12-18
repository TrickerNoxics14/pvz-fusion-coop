using System;
using System.Collections.Generic;

namespace FusionMP.Core.Play
{
    /// <summary>What one player's wheelbarrow carries: the plant's type, the cell it was lifted from, who placed it, and the
    /// game's own saved state of it (<typeparamref name="T"/>: the host's SavePlantData and the barrow's picture).</summary>
    public sealed record WheelCarry<T>(int Type, int FromRow, int FromCol, byte Placer, T Data);

    /// <summary>
    /// Each friend's own wheelbarrow load on the host (owner 2026-12-09; design: a real two-step per player). The game's
    /// Wheel.Use lifts a plant into the barrow on the first use and sets it down on the second; the host runs it for a
    /// friend and keeps what it lifted here, apart from the host's own barrow. No time limit, as in the game. Main thread.
    /// </summary>
    public sealed class WheelStore<T>
    {
        readonly Dictionary<byte, WheelCarry<T>> _loads = new Dictionary<byte, WheelCarry<T>>();

        public int Count => _loads.Count;

        public bool Loaded(byte player) => _loads.ContainsKey(player);

        public bool TryGet(byte player, out WheelCarry<T> carry) => _loads.TryGetValue(player, out carry!);

        /// <summary>Puts this load in the player's barrow; false (nothing changed) when it already carries one.</summary>
        public bool Load(byte player, WheelCarry<T> carry)
        {
            if (carry == null) throw new ArgumentNullException(nameof(carry));
            if (_loads.ContainsKey(player)) return false;
            _loads[player] = carry;
            return true;
        }

        /// <summary>The player's barrow is empty again (set down). False when it carried nothing.</summary>
        public bool Unload(byte player) => _loads.Remove(player);

        /// <summary>The loads of players no longer here, taken out of the store (the host puts each plant back).</summary>
        public List<(byte Player, WheelCarry<T> Carry)> Gone(Func<byte, bool> present) => Gone(present, () => true);

        /// <summary>As <see cref="Gone(Func{byte, bool})"/>, but only when the loads can go back now
        /// (<paramref name="canPutBack"/>: the host's barrow is free); otherwise they stay for a later frame.</summary>
        public List<(byte Player, WheelCarry<T> Carry)> Gone(Func<byte, bool> present, Func<bool> canPutBack)
        {
            var gone = new List<(byte, WheelCarry<T>)>();
            foreach (var kv in _loads) if (!present(kv.Key)) gone.Add((kv.Key, kv.Value));
            if (gone.Count == 0 || !canPutBack()) return new List<(byte, WheelCarry<T>)>();
            foreach (var (p, _) in gone) _loads.Remove(p);
            return gone;
        }

        /// <summary>Every load, taken out (the level ended).</summary>
        public List<(byte Player, WheelCarry<T> Carry)> TakeAll()
        {
            var all = new List<(byte, WheelCarry<T>)>();
            foreach (var kv in _loads) all.Add((kv.Key, kv.Value));
            _loads.Clear();
            return all;
        }
    }
}
