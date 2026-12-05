using System.Linq;
using FusionMP.Core.Level;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static LevelFlags Merge2048(params string[] on)
        {
            var tags = LevelEligibility.BlockingTags.Concat(new[] { "is2048", "disableSelectCard", "disableInInterlude" }).Distinct()
                .ToDictionary(t => t, t => t is "is2048" or "disableSelectCard" or "disableInInterlude");
            foreach (var t in on) tags[t] = true;
            return new LevelFlags(1, false, false, false, tags);
        }

        [Test]
        public static void Eligibility_2048()
        {
            var f = Merge2048();
            Check.True(LevelEligibility.Is2048(f) && LevelEligibility.NoCardPick(f) && LevelEligibility.WhyNot(f) == null, "shared");
            Check.True(!LevelEligibility.Is2048(Merge2048("isConvey")) && !LevelEligibility.Is2048(f with { LevelType = 0 }), "only that game");
        }
    }
}
