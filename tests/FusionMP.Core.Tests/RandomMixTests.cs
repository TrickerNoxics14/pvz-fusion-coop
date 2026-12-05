using System.Linq;
using FusionMP.Core.Level;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static LevelFlags Picked(params string[] on)
        {
            var tags = LevelEligibility.BlockingTags.Concat(on).Distinct().ToDictionary(t => t, on.Contains);
            return new LevelFlags(1, true, false, false, tags);
        }

        [Test]
        public static void Eligibility_AllTravelPlantsAndRandomMix()
        {
            // Challenges 105, 109 and 110 (two-copy trial 2026-12-05: the friend picks and plants).
            Check.True(LevelEligibility.WhyNot(Picked("enableAllTravelPlant")) == null, "105");
            Check.True(LevelEligibility.WhyNot(Picked("isSuperRandom", "enableAllTravelPlant", "isRandomMix")) == null, "109");
            Check.True(LevelEligibility.WhyNot(Picked("isSuperRandom", "enableAllTravelPlant", "isRandomMix2")) == null, "110");
            // 39 and 48 give nobody cards in the trial, 119 stayed paused, 120 dealt the same cards to both.
            Check.True(LevelEligibility.WhyNot(Picked("isSuperRandom")) != null, "super random alone");
            Check.True(LevelEligibility.WhyNot(Picked("isSuperRandom", "enableAllTravelPlant", "oppsiteBuff")) != null, "119");
            Check.True(LevelEligibility.WhyNot(Picked("isBoss2", "enableAllTravelPlant")) != null, "106 differed");
        }
    }
}
