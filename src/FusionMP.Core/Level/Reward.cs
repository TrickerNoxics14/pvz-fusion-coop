namespace FusionMP.Core.Level
{
    /// <summary>What a friend's save gets for a level won together (design 2026-12-03 rewards), as the game does for its
    /// own win: the level marked, and progress moved on only when it is the level the friend was on.</summary>
    public static class Reward
    {
        public const int LastLevel = 45;

        /// <summary>A challenge win marks that challenge only: there is no progress step.</summary>
        /// <summary>Tower defense (game's own rule, measured 2026-12-12 on a test copy): winning the level that is the
        /// current tower level moves the counter on by one and saves; a level below it changes nothing.</summary>
        public static bool TowerAdvances(int level, int towerLevel) => level >= 0 && level == towerLevel;

        public static bool ForChallenge(int level, bool[] completed) => completed != null && level > 0 && level < completed.Length;

        public static (bool Mark, bool Advance) For(int level, bool[] completed, int current)
        {
            if (level < 1 || level > LastLevel || completed == null || level >= completed.Length) return (false, false);
            bool advance = level == current;
            // The last level starts New Game+: only for someone who really finished all the others (owner).
            if (advance && level == LastLevel)
                for (int i = 1; i < LastLevel; i++) if (!completed[i]) advance = false;
            return (true, advance);
        }
    }
}
