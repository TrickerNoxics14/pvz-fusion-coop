using System;
using System.Collections.Generic;
using System.Linq;

namespace FusionMP.Core.Level
{
    /// <summary>Seed-slot split (design 5 and 11): floor(total/n) each, remainder one each to the host first, then join order.</summary>
    public static class SlotSplit
    {
        /// <param name="order">order[0] is the host; the rest in join order.</param>
        public static Dictionary<byte, int> Shares(int total, IReadOnlyList<byte> order)
        {
            var r = new Dictionary<byte, int>();
            int n = order.Count;
            if (n == 0) return r;
            total = Math.Max(0, total);
            int each = total / n, rest = total % n;
            for (int i = 0; i < n; i++) r[order[i]] = each + (i < rest ? 1 : 0);
            return r;
        }

        /// <summary>New Game+ forced cards, dealt one at a time starting with order[0]; a player whose share is full is skipped. Cards nobody has room for come back in Dropped.</summary>
        public static (Dictionary<byte, List<int>> Dealt, List<int> Dropped) Deal(IReadOnlyList<int> forced, IReadOnlyList<byte> order, IReadOnlyDictionary<byte, int> shares)
        {
            var dealt = order.ToDictionary(id => id, _ => new List<int>());
            var dropped = new List<int>();
            int next = 0;
            foreach (int card in forced)
            {
                int given = -1;
                for (int k = 0; k < order.Count; k++)
                {
                    int i = (next + k) % order.Count;
                    byte id = order[i];
                    if (dealt[id].Count < (shares.TryGetValue(id, out int s) ? s : 0)) { given = i; break; }
                }
                if (given < 0) { dropped.Add(card); continue; }
                dealt[order[given]].Add(card);
                next = (given + 1) % order.Count;
            }
            return (dealt, dropped);
        }

        /// <summary>Keeps picks from the front until forced + picks fit the share.</summary>
        public static Pick[] Trim(Pick[] picks, int share, int forcedCount)
            => picks.Take(Math.Max(0, share - forcedCount)).ToArray();
    }
}
