using FloatingPot.Rules;

namespace FusionMP.Core.Tests
{
    /// <summary>Floating Pot (spec docs/superpowers/specs/2026-12-09-floating-pot-design.md): only water plants go on it,
    /// on any tile; with no Floating Pot on the tile the game's own answer stands (null).</summary>
    public static class FloatPotRuleTests
    {
        [Test]
        public static void FloatPotRule_NoFloatingPot_GameDecides()
        {
            foreach (bool onPot in new[] { false, true })
                foreach (bool water in new[] { false, true })
                    foreach (bool cand in new[] { false, true })
                        Check.True(FloatPotRule.Decide(false, onPot, water, cand) == null, $"onPot={onPot} water={water} fp={cand}");
        }

        [Test]
        public static void FloatPotRule_Empty_WaterPlantAllowed()
        {
            Check.True(FloatPotRule.Decide(true, false, true, false) == true, "Cattail on an empty Floating Pot");
        }

        [Test]
        public static void FloatPotRule_Empty_LandPlantRefused()
        {
            Check.True(FloatPotRule.Decide(true, false, false, false) == false, "Peashooter on a Floating Pot");
        }

        [Test]
        public static void FloatPotRule_Occupied_SecondPlantRefused()
        {
            Check.True(FloatPotRule.Decide(true, true, true, false) == false, "second water plant");
            Check.True(FloatPotRule.Decide(true, true, false, false) == false, "land plant on an occupied pot");
        }

        [Test]
        public static void FloatPotRule_WaterTiles()
        {
            foreach (var w in new[] { "Water", "River", "Dirt_water" }) Check.True(FloatPotRule.IsWaterTile(w), w);
            foreach (var l in new[] { "Grass", "Dirt", "Roof", "Stone" }) Check.True(!FloatPotRule.IsWaterTile(l), l);
        }

        [Test]
        public static void FloatPotRule_PotDies_WaterPlantGoesOnlyOffWater()
        {
            // Review Focus 3 (seen on P1 2026-12-09): a destroyed Floating Pot on grass left its Cattail on bare grass.
            Check.True(FloatPotRule.TopGoesWithPot(tileIsWater: false), "grass or roof: nothing may stay on the bare tile");
            Check.True(!FloatPotRule.TopGoesWithPot(tileIsWater: true), "pool: the water plant stays on its water, as it could be planted there");
        }

        [Test]
        public static void FloatPotRule_PlainLilyPads_AreNotPotPlants()
        {
            // Plain lily pads (Lily Pad, the tower Lily Pad) are platforms: one on the pot would only block it. Review 2026-12-09:
            // Fusion's lily plants that do something (Solar Lily, Sniper Lily) are water plants and fit.
            Check.True(FloatPotRule.FitsInPot(isWaterPlant: true, isPlainLilyPad: false), "Cattail, Sea-shroom, Tangle Kelp, Solar Lily");
            Check.True(!FloatPotRule.FitsInPot(isWaterPlant: true, isPlainLilyPad: true), "Lily Pad");
            Check.True(!FloatPotRule.FitsInPot(isWaterPlant: false, isPlainLilyPad: false), "Peashooter");
        }

        [Test]
        public static void FloatPotRule_Fusion_IntoFloatingPot_OnlyOnABarePot()
        {
            // Review 2026-12-09: the game fuses even where placement says no, so the fusion itself is checked.
            Check.True(!FloatPotRule.MixRefused(newIsFloatingPot: true, otherPlantsOnTile: 0, tileHasFloatingPot: false, newFitsInPot: false), "Lily Pad onto a bare Flower Pot");
            Check.True(FloatPotRule.MixRefused(newIsFloatingPot: true, otherPlantsOnTile: 1, tileHasFloatingPot: false, newFitsInPot: false), "Lily Pad onto a Flower Pot holding a Peashooter");
        }

        [Test]
        public static void FloatPotRule_Fusion_OnAFloatingPot_ResultMustFit()
        {
            Check.True(!FloatPotRule.MixRefused(false, 1, tileHasFloatingPot: true, newFitsInPot: true), "the plant on top fuses into another water plant");
            Check.True(FloatPotRule.MixRefused(false, 1, tileHasFloatingPot: true, newFitsInPot: false), "the plant on top would become a land plant");
            Check.True(!FloatPotRule.MixRefused(false, 1, tileHasFloatingPot: false, newFitsInPot: false), "no Floating Pot: the game decides");
        }

        [Test]
        public static void FloatPotRule_Fusion_OnAFloatingPot_TheTileIsWater()
        {
            // Owner 2026-12-11: water plants planted in a Floating Pot on grass would not fuse ("This cannot be fused on land.":
            // CreatePlant.MixFail asks GridSystem.GetBoxType for water). The pot is the water: for a fusion whose result fits in it.
            Check.True(FloatPotRule.FusionSeesWater(tileHasFloatingPot: true, newFitsInPot: true), "a water plant fusing in the pot");
            Check.True(!FloatPotRule.FusionSeesWater(tileHasFloatingPot: true, newFitsInPot: false), "a land result: the pot's own rule refuses it, the tile stays land");
            Check.True(!FloatPotRule.FusionSeesWater(tileHasFloatingPot: false, newFitsInPot: true), "no Floating Pot: the game's own tile");
        }

        [Test]
        public static void FloatPotRule_PotItself_OnEmptyLandRoofOrWater()
        {
            Check.True(FloatPotRule.CanPlacePot(false, true, false), "grass or roof: where a Flower Pot fits");
            Check.True(FloatPotRule.CanPlacePot(false, false, true), "pool: where a Lily Pad fits");
            Check.True(!FloatPotRule.CanPlacePot(false, false, false), "neither fits (grave, crater, ...)");
            Check.True(!FloatPotRule.CanPlacePot(true, true, true), "a plant already there");
        }

        [Test]
        public static void FloatPotRule_FloatingPotOnFloatingPot_Refused()
        {
            Check.True(FloatPotRule.Decide(true, false, false, true) == false, "pot on pot");
        }
    }
}
