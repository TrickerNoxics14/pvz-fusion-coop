using System.Linq;
using FusionMP.Core.Progress;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static AdvProgress P(int round, int current, params int[] done)
        {
            var a = new bool[46];
            foreach (var i in done) a[i] = true;
            return new AdvProgress(round, current, a);
        }

        static int[] R(int from, int to) => Enumerable.Range(from, to - from + 1).ToArray();

        [Test]
        public static void Behind_Round1_ByCompletedCount()
        {
            var host = P(1, 10, R(1, 9));
            Check.True(CatchUp.Behind(P(1, 3, 1, 2), host), "fewer completed");
            Check.True(!CatchUp.Behind(P(1, 10, R(1, 9)), host) && !CatchUp.Behind(P(1, 12, R(1, 11)), host), "equal and ahead are not");
        }

        [Test]
        public static void Behind_LaterRound_ByCurrentLevel()
        {
            var a = P(2, 3, R(1, 45)); var b = P(2, 30, R(1, 45));
            Check.True(CatchUp.Behind(a, b) && !CatchUp.Behind(b, a), "by current level");
        }

        [Test]
        public static void Behind_LowerRound()
            => Check.True(CatchUp.Behind(P(1, 40, R(1, 39)), P(2, 1, R(1, 45))) && !CatchUp.Behind(P(2, 1, R(1, 45)), P(1, 40, R(1, 39))), "round first");

        [Test]
        public static void Merge_OnlyRaises()
        {
            var got = CatchUp.Merge(P(1, 3, 1, 2, 7), P(1, 6, R(1, 5)), false)!;
            Check.Equal(6, got.Current);
            Check.Equal("1,2,3,4,5,7", string.Join(",", Enumerable.Range(0, 46).Where(i => got.Done[i])));
            Check.Equal(1, got.Round);
            Check.True(CatchUp.Merge(P(1, 12, R(1, 11)), P(1, 6, R(1, 5)), false) == null, "not behind: no offer");
        }

        [Test]
        public static void Merge_CrossRoundNeedsProof()
        {
            Check.True(CatchUp.Merge(P(1, 40, R(1, 39)), P(2, 5, R(1, 45)), false) == null, "not proven");
            Check.Equal(2, CatchUp.Merge(P(1, 40, R(1, 39)), P(2, 5, R(1, 45)), true)!.Round);
        }

        [Test]
        public static void Valid_RejectsNonsense()
        {
            Check.True(CatchUp.Valid(P(1, 45, R(1, 44))) && CatchUp.Valid(P(2, 1, R(1, 45))), "real ones");
            Check.True(!CatchUp.Valid(P(0, 3)) && !CatchUp.Valid(P(1000, 3)) && !CatchUp.Valid(P(1, 0)) && !CatchUp.Valid(P(1, 46)), "range");
            Check.True(!CatchUp.Valid(new AdvProgress(1, 3, new bool[45])), "length");
            Check.True(!CatchUp.Valid(P(1, 3, 45)), "level 45 done in round 1");
        }
    }
}
