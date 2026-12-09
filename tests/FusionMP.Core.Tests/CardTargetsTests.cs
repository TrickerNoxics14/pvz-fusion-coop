using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    /// <summary>
    /// Level 36 session (2026-12-08): a friend's Pumpkin on a pumpkin and Sea-shroom on a sea-shroom were refused 38 times
    /// as Unsupported. The host now does what the game's own click does (Mouse.TryToSetPlantByCard): a Pumpkin card heals
    /// a worn pumpkin (Mouse.TryRepairPlant). These pin the game's limit, read from its code.
    /// </summary>
    public static class CardTargetsTests
    {
        [Test]
        public static void PumpkinRepair_OnlyBelowTwoThirds_InTheGamesWholeNumbers()
        {
            // The game: health < (maxHealth * 2) / 3, whole numbers. 4000 * 2 / 3 = 2666.
            Check.True(CardTargets.PumpkinRepairs(2665, 4000), "just under two thirds");
            Check.True(!CardTargets.PumpkinRepairs(2666, 4000), "exactly the limit is a normal planting");
            Check.True(!CardTargets.PumpkinRepairs(4000, 4000), "full health");
            Check.True(CardTargets.PumpkinRepairs(1, 4000), "nearly eaten");
        }
    }
}
