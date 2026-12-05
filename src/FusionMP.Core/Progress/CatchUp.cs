using System.Linq;

namespace FusionMP.Core.Progress
{
    /// <summary>Adventure progress: New Game+ round, current level 1-45, and Done[1..45] (index 0 unused).</summary>
    public sealed record AdvProgress(int Round, int Current, bool[] Done);

    /// <summary>Who is behind whom and what catching up writes (design 2026-12-05). Progress is only ever raised.</summary>
    public static class CatchUp
    {
        public const int Levels = 45, Length = Levels + 1, MaxRound = 999;

        public static bool Valid(AdvProgress? p)
            => p != null && p.Done != null && p.Done.Length == Length && p.Round >= 1 && p.Round <= MaxRound
                && p.Current >= 1 && p.Current <= Levels && (p.Round >= 2 || !p.Done[Levels]);   // the game raises the round on loading mark 45

        static int Count(AdvProgress p) => Enumerable.Range(1, Levels).Count(i => p.Done[i]);

        /// <summary>A lower round; or the same round with fewer levels done (round 1) or a lower current level (later
        /// rounds, where the marks of the round before stay).</summary>
        public static bool Behind(AdvProgress friend, AdvProgress host)
        {
            if (!Valid(friend) || !Valid(host)) return false;
            if (friend.Round != host.Round) return friend.Round < host.Round;
            return friend.Round == 1 ? Count(friend) < Count(host) : friend.Current < host.Current;
        }

        /// <summary>The friend's progress after catching up, or null when there is nothing to offer.</summary>
        public static AdvProgress? Merge(AdvProgress friend, AdvProgress host, bool crossRoundProven)
        {
            if (!Behind(friend, host) || friend.Round != host.Round && !crossRoundProven) return null;
            var done = Enumerable.Range(0, Length).Select(i => i > 0 && (friend.Done[i] || host.Done[i])).ToArray();
            int current = host.Round > friend.Round ? host.Current : System.Math.Max(friend.Current, host.Current);
            var merged = new AdvProgress(host.Round, current, done);
            return Valid(merged) ? merged : null;
        }
    }
}
