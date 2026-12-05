using System.Linq;

namespace FusionMP.Core.Progress
{
    public enum FriendStanding { NotBehind, Borrowing, CaughtUp }

    public static class PlantChoice
    {
        /// <summary>The plants a friend picks from while the host lets friends bring their own; empty: their own.
        /// Borrowing: the host's. Caught up: their own plus the host's (owner 2026-12-05).</summary>
        public static int[] Pool(FriendStanding s, int[] mine, int[] host)
        {
            if (s == FriendStanding.NotBehind || host.Length == 0) return new int[0];
            return s == FriendStanding.Borrowing ? host.ToArray() : mine.Union(host).OrderBy(x => x).ToArray();
        }
    }
}
