using System.Linq;
using FusionMP.Core.Level;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static LevelFlags Chess(params string[] on)
        {
            var tags = LevelEligibility.BlockingTags.Concat(new[] { "isChess", "isMidMap", "zombieDropSun", "disableSummonZombie" })
                .ToDictionary(t => t, t => t is "isChess" or "isMidMap" or "zombieDropSun" or "disableSummonZombie" or "disableInInterlude");
            foreach (var t in on) tags[t] = true;
            return new LevelFlags(1, false, false, false, tags);
        }

        [Test]
        public static void BoardState_CarriesTheChessMovesLeft()
        {
            var b = (FusionMP.Core.Net.BoardState)Decoded(new FusionMP.Core.Net.BoardState(4, 900, 150, 19, 20, 0, 0, 100) { Moves = 3, FogX = -250, Points = 2518 });
            Check.Equal(2518, b.Points);
            Check.Equal((byte)3, b.Moves);
            Check.Equal((short)-250, b.FogX);
        }

        [Test]
        public static void Eligibility_ChineseChess()
        {
            var f = Chess();
            Check.True(LevelEligibility.IsChess(f) && LevelEligibility.NoCardPick(f) && !LevelEligibility.ZombieCards(f) && LevelEligibility.WhyNot(f) == null, "shared");
            Check.True(!LevelEligibility.IsChess(Chess("isConvey")) && !LevelEligibility.IsChess(f with { LevelType = 0 }), "only that game");
        }
    }
}
