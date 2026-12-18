namespace FusionMP.Core.Level
{
    /// <summary>How a shared level ends when the host's end screen is involved (endings 2026-12-10).</summary>
    public static class EndingRules
    {
        /// <summary>The reason friends are told when the level finally ends: a win beats a loss beats the route the host took out.</summary>
        public static LevelEndReason Reason(bool won, bool lost, LevelEndReason route) => won ? LevelEndReason.Finished : lost ? LevelEndReason.Lost : route;

        /// <summary>The lose screen opened: the level stays open for everyone (they see the screen) until the host leaves it.
        /// Not while no friend lawn runs yet (before Let's Rock), when it ends at once as before.</summary>
        public static bool LoseKeepsLevelOpen(bool inSharedLevel, bool levelStarted) => inSharedLevel && levelStarted;
    }
}
