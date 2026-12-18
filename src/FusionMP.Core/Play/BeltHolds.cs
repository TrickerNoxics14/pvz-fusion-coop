using System;
using System.Collections.Generic;
using System.Linq;

namespace FusionMP.Core.Play
{
    /// <summary>Who holds which belt card, judged on the host: the first player to name a card keeps it while it still does
    /// (two players picking the same card in one moment: the lower number wins). Main thread only.</summary>
    public sealed class BeltHolds
    {
        readonly Dictionary<uint, byte> _owner = new Dictionary<uint, byte>();

        /// <summary><paramref name="claims"/>: every friend cursor that names a belt card; <paramref name="ours"/>: the cards the
        /// belt really has (the wire is not trusted).</summary>
        public Dictionary<uint, byte> Update(IEnumerable<(byte player, uint card)> claims, ISet<uint> ours)
        {
            var by = new Dictionary<uint, List<byte>>();
            foreach (var (player, card) in claims)
            {
                if (card == 0 || !ours.Contains(card)) continue;
                if (!by.TryGetValue(card, out var l)) by[card] = l = new List<byte>();
                if (!l.Contains(player)) l.Add(player);
            }
            foreach (var gone in _owner.Keys.Where(k => !by.ContainsKey(k)).ToList()) _owner.Remove(gone);
            var held = new Dictionary<uint, byte>();
            foreach (var kv in by)
            {
                if (!(_owner.TryGetValue(kv.Key, out byte was) && kv.Value.Contains(was))) was = kv.Value.Min();
                _owner[kv.Key] = was;
                held[kv.Key] = was;
            }
            return held;
        }

        public void Clear() => _owner.Clear();

        /// <summary>May <paramref name="who"/> (0 = the host) plant this belt card? Not while another player holds it: a player
        /// who lost a pick in the same moment is put back only after a pose round trip, and must not plant it meanwhile.</summary>
        public static bool MayUse(IReadOnlyDictionary<uint, byte> held, uint card, byte who) => !held.TryGetValue(card, out byte h) || h == who;
    }

    /// <summary>Players that just became mirrored again (a rejoin): the host sends them a full pose at once.</summary>
    public sealed class MirrorEdge
    {
        readonly HashSet<byte> _on = new HashSet<byte>();

        /// <summary>True on the call where this player turns from not mirrored to mirrored.</summary>
        public bool Rose(byte player, bool mirrored)
        {
            if (!mirrored) { _on.Remove(player); return false; }
            return _on.Add(player);
        }

        public void Clear() => _on.Clear();
    }

    /// <summary>The guest's belt surface joins the host's: the first correction (a level start or a late join can be half a
    /// period off) is spread over a few frames, then every shift is applied whole.</summary>
    public sealed class ScrollEase
    {
        const float Rate = 12f, MaxSeconds = 0.5f;
        float _spent;

        public bool Done { get; private set; }

        /// <summary>How much of <paramref name="shift"/> to apply this frame.</summary>
        public float Step(float shift, float dt)
        {
            if (Done) return shift;
            _spent += dt;
            if (Math.Abs(shift) < 1f || _spent >= MaxSeconds) { Done = true; return shift; }
            return shift * (1f - (float)Math.Exp(-Rate * dt));
        }
    }
}
