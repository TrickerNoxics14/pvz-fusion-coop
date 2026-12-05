using System.Linq;
using FusionMP.Core.Level;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static LevelFlags Survival(params string[] on)
        {
            var tags = LevelEligibility.BlockingTags.Concat(new[] { "isNight", "isRoof", "isEndless", "isTravel" }).ToDictionary(t => t, _ => false);
            foreach (var t in on) tags[t] = true;
            return new LevelFlags(3, true, false, false, tags);
        }

        [Test]
        public static void Eligibility_Survival_DayNightRoofEndless()
        {
            // Probe 2026-12-04: all 21 menu levels open on a card screen with only these tags.
            foreach (var f in new[] { Survival(), Survival("isNight"), Survival("isRoof"), Survival("isNight", "isEndless"), Survival("isEndless") with { HasLevelData = true } })
                Check.True(LevelEligibility.IsSurvival(f) && LevelEligibility.WhyNot(f) == null && !LevelEligibility.NoCardPick(f), "shared with a card pick");
            Check.True(LevelEligibility.IsSurvival(Survival("isTravel")), "Travel Survival is shared (owner 2026-12-05)");
            Check.True(!LevelEligibility.IsSurvival(Survival("isConvey")), "another rule blocks");
            Check.True(!LevelEligibility.IsSurvival(Survival() with { CanSelectCard = false }), "a saved run already going is not a pick");
            Check.True(!LevelEligibility.IsSurvival(Survival() with { LevelType = 4 }), "survival only");
        }
    }
}
