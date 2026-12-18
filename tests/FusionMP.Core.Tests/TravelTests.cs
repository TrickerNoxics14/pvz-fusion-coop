using System.Linq;
using FusionMP.Core.Level;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static LevelFlags Survived(params string[] on)
            => new LevelFlags(3, true, false, false, LevelEligibility.BlockingTags.Concat(on).Distinct().ToDictionary(t => t, on.Contains));

        [Test]
        public static void Eligibility_TravelSurvival()
        {
            Check.True(LevelEligibility.WhyNot(Survived("isTravel", "enableTravelPlant")) == null, "travel");
            Check.True(LevelEligibility.WhyNot(Survived("isTravel", "randomTravel", "enableTravelPlant", "isEndless")) == null, "random endless travel");
            Check.True(LevelEligibility.WhyNot(Survived("isTravel", "isShooting")) != null, "another game inside travel stays solo");
        }
    }
}
namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void TravelSurvival_InvestmentLevelsTogetherByVote()
        {
            // Owner 2026-12-10 ("Do 3"): Odyssey Investment (37, 38, 40) is played together; its Casual / Challenge box is
            // the game's multiple-choice screen, voted on like Blessings and Curses; the shop and modifiers vote as on Travel.
            foreach (int n in new[] { 37, 38, 40 })
            {
                Check.True(!FusionMP.Core.Level.LevelEligibility.TravelStaysSolo(3, n), "together: " + n);
                Check.True(FusionMP.Core.Level.LevelEligibility.ChoiceVotes(3, n), "the mode box is voted on: " + n);
            }
            Check.True(!FusionMP.Core.Level.LevelEligibility.ChoiceVotes(3, 8) && !FusionMP.Core.Level.LevelEligibility.ChoiceVotes(1, 37), "others");
        }
    }
}
