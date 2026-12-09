namespace FusionMP.Core.Play
{
    /// <summary>The game's rules for a card used on a plant instead of on a free cell (the helpers of
    /// Mouse.TryToSetPlantByCard, read from its code; research m3d and the level 36 session, 2026-12-08).</summary>
    public static class CardTargets
    {
        /// <summary>Mouse.TryRepairPlant: a Pumpkin card heals a pumpkin under two thirds of its health to full (whole
        /// numbers, as the game counts: health &lt; maxHealth * 2 / 3). A healthier pumpkin gets a normal planting.</summary>
        public static bool PumpkinRepairs(int health, int maxHealth) => health < maxHealth * 2 / 3;
    }
}
