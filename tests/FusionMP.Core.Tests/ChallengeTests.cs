using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static LevelFlags Challenge(params string[] on)
        {
            var tags = LevelEligibility.BlockingTags.Concat(new[] { "isNight", "isRoof", "isColumn", "isMirror" }).ToDictionary(t => t, _ => false);
            foreach (var t in on) tags[t] = true;
            return new LevelFlags(1, true, false, false, tags);
        }

        [Test]
        public static void Eligibility_PlainChallenge_DayNightRoof()
        {
            // Probe 2026-12-04: 33 challenge levels have a card pick, waves, no level data and only these tags.
            foreach (var f in new[] { Challenge(), Challenge("isNight"), Challenge("isRoof") })
                Check.True(LevelEligibility.IsPlainChallenge(f) && LevelEligibility.WhyNot(f) == null && !LevelEligibility.NoCardPick(f), "shared, with a card pick");
        }

        [Test]
        public static void Eligibility_PlainChallenge_AnyRuleTwistStaysSolo()
        {
            foreach (var t in new[] { "isConvey", "isDrawCards", "isBubbleGame" })
                Check.True(!LevelEligibility.IsPlainChallenge(Challenge(t)) && LevelEligibility.WhyNot(Challenge(t)) != null, t);
            Check.True(!LevelEligibility.IsPlainChallenge(Challenge() with { HasLevelData = true }), "vases and other preset levels");
            Check.True(!LevelEligibility.IsPlainChallenge(Challenge() with { CanSelectCard = false }), "no card pick");
            Check.True(!LevelEligibility.IsPlainChallenge(Challenge() with { LevelType = 2 }), "puzzle is not this");
            Check.True(!LevelEligibility.IsPlainChallenge(Challenge() with { BoardTags = new Dictionary<string, bool>() }), "unread tags");
        }

        [Test]
        public static void Eligibility_RuleChallenges_ThatStayedInSync()
        {
            // Trial 2026-12-04 in two copies: these rules mirror correctly (column and mirror planting handled by the host).
            foreach (var t in new[] { "isScaredyDream", "isColumn", "isMirror", "isIndestructible", "disableSummonZombie", "freeCamera", "isBigMap",
                                      "isLookStar", "fastZombie", "isHugeGravity", "lightShadow", "isFlagGame", "disableMower", "HorseBoss", "isSeedRain" })
            {
                var f = Challenge(t);
                Check.True(LevelEligibility.IsPlainChallenge(f) && LevelEligibility.WhyNot(f) == null, t);
            }
        }

        [Test]
        public static void PlantGacha_EveryPlayerGetsItsOwnGiftCard()
        {
            // Levels 15 and 17: the only card is the gift box. Each player is dealt one of their own.
            var f = Challenge("isNormalRandom");
            Check.True(LevelEligibility.IsPlantGacha(f) && LevelEligibility.IsPlainChallenge(f) && LevelEligibility.WhyNot(f) == null, "shared");
            Check.True(!LevelEligibility.IsPlantGacha(Challenge()) && !LevelEligibility.IsPlantGacha(f with { LevelType = 0 }), "only that rule, in a challenge");
            var dealt = LevelEligibility.GachaCards(new byte[] { 0, 1, 2 });
            Check.Equal("0:256,1:256,2:256", string.Join(",", dealt.Select(d => d.Id + ":" + d.Plant)));
        }

        [Test]
        public static void Planting_ColumnAndMirrorRules_CopyToOtherRows()
        {
            Check.Equal("1,2,3,4,5", string.Join(",", PlayRules.RuleRows(0, 6, column: true, mirror: false)));
            Check.Equal("5", string.Join(",", PlayRules.RuleRows(0, 6, column: false, mirror: true)));
            Check.Equal("3", string.Join(",", PlayRules.RuleRows(2, 6, column: false, mirror: true)));
            Check.Equal("", string.Join(",", PlayRules.RuleRows(2, 5, column: false, mirror: true)));   // the middle row is its own mirror
            Check.Equal("", string.Join(",", PlayRules.RuleRows(1, 5, column: false, mirror: false)));
        }

        [Test]
        public static void Reward_Challenge_MarksOnlyARealEntry()
        {
            Check.True(Reward.ForChallenge(13, new bool[200]), "marked");
            Check.True(!Reward.ForChallenge(0, new bool[200]), "no level 0");
            Check.True(!Reward.ForChallenge(200, new bool[200]), "outside the save's list");
            Check.True(!Reward.ForChallenge(13, null!), "no list");
        }
    }
}
