namespace FloatingPot.Rules
{
    /// <summary>
    /// Owner 2026-12-09 (spec docs/superpowers/specs/2026-12-09-floating-pot-design.md): the Floating Pot holds only water
    /// plants, on any tile. Pure: no game types. Used by the placement patch; unit-tested in FusionMP.Core.Tests.
    /// </summary>
    public static class FloatPotRule
    {
        /// <summary>The placement answer for a tile, or null when the tile holds no Floating Pot (the game's answer stands).</summary>
        /// <param name="tileHasFloatingPot">The tile holds a Floating Pot.</param>
        /// <param name="tileHasPlantOnPot">Something already sits on that Floating Pot.</param>
        /// <param name="candidateIsWaterPlant">The plant being placed is a water plant (TypeMgr.IsWaterPlant).</param>
        /// <param name="candidateIsFloatingPot">The plant being placed is itself a Floating Pot.</param>
        public static bool? Decide(bool tileHasFloatingPot, bool tileHasPlantOnPot, bool candidateIsWaterPlant, bool candidateIsFloatingPot)
        {
            if (!tileHasFloatingPot) return null;
            if (tileHasPlantOnPot || candidateIsFloatingPot) return false;
            return candidateIsWaterPlant;
        }

        /// <summary>The game's water tile kinds (BoxType names): pool water, river, and muddy water.</summary>
        public static bool IsWaterTile(string boxType) => boxType == "Water" || boxType == "River" || boxType == "Dirt_water";

        /// <summary>When a Floating Pot is destroyed, the water plant on it goes too unless the tile is water: a water plant
        /// may never stand on bare grass or roof. On water it stays, as it could have been planted there directly.</summary>
        public static bool TopGoesWithPot(bool tileIsWater) => !tileIsWater;

        /// <summary>What counts as a plant for the pot: a water plant that is not a plain lily pad (those are only platforms;
        /// Fusion's lily plants that do something, such as Solar Lily or Sniper Lily, fit; review 2026-12-09).</summary>
        public static bool FitsInPot(bool isWaterPlant, bool isPlainLilyPad) => isWaterPlant && !isPlainLilyPad;

        /// <summary>Whether a fusion on a tile must be refused (review 2026-12-09: the game fuses even where placement says no).
        /// Making a Floating Pot needs a bare Flower Pot (otherPlantsOnTile = plants there other than a Flower Pot or Lily Pad);
        /// on a Floating Pot, a fusion of the plant on top must still give a plant that fits in the pot. Else the game decides.</summary>
        public static bool MixRefused(bool newIsFloatingPot, int otherPlantsOnTile, bool tileHasFloatingPot, bool newFitsInPot)
        {
            if (newIsFloatingPot) return otherPlantsOnTile > 0;
            if (tileHasFloatingPot) return !newFitsInPot;
            return false;
        }

        /// <summary>Whether the game's fusion check should see this tile as water: the Floating Pot is the water a water plant needs
        /// (MixFail refuses a water result off water: "This cannot be fused on land."; owner 2026-12-11).</summary>
        public static bool FusionSeesWater(bool tileHasFloatingPot, bool newFitsInPot) => tileHasFloatingPot && newFitsInPot;

        /// <summary>Where the Floating Pot itself may go: an empty tile where a Flower Pot fits (grass, roof) or where a Lily Pad
        /// fits (pool). Using the game's own answers for those two keeps every other blocker (graves, craters, ...) as it is.</summary>
        public static bool CanPlacePot(bool tileHasPlants, bool flowerPotFits, bool lilyPadFits)
            => !tileHasPlants && (flowerPotFits || lilyPadFits);
    }
}
