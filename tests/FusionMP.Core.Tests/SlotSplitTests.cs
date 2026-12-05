using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Level;

namespace FusionMP.Core.Tests
{
    public static class SlotSplitTests
    {
        static string S(Dictionary<byte, int> d, params byte[] order) => string.Join(",", order.Select(id => id + ":" + d[id]));
        static string D(Dictionary<byte, List<int>> d, params byte[] order) => string.Join(" ", order.Select(id => id + "=" + string.Join("/", d[id])));

        [Test] public static void SlotSplit_Shares_RemainderHostFirst() => Check.Equal("0:4,1:3,2:3", S(SlotSplit.Shares(10, new byte[] { 0, 1, 2 }), 0, 1, 2));
        [Test] public static void SlotSplit_Shares_RemainderInJoinOrder() => Check.Equal("0:3,2:3,1:2,3:2", S(SlotSplit.Shares(10, new byte[] { 0, 2, 1, 3 }), 0, 2, 1, 3));
        [Test] public static void SlotSplit_Shares_MorePlayersThanSlots() => Check.Equal("0:1,1:0", S(SlotSplit.Shares(1, new byte[] { 0, 1 }), 0, 1));
        [Test] public static void SlotSplit_Shares_ZeroSlots() => Check.Equal("0:0", S(SlotSplit.Shares(0, new byte[] { 0 }), 0));

        [Test]
        public static void SlotSplit_Deal_OneAtATimeFromHost()
        {
            var order = new byte[] { 0, 1, 2, 3 };
            var (dealt, dropped) = SlotSplit.Deal(new[] { 10, 11, 12, 13, 14, 15, 16 }, order, SlotSplit.Shares(10, order));
            Check.Equal("0=10/14 1=11/15 2=12/16 3=13", D(dealt, order));
            Check.Equal(0, dropped.Count);
        }

        [Test]
        public static void SlotSplit_Deal_SkipsFullPlayers()
        {
            var order = new byte[] { 0, 1 };
            var shares = new Dictionary<byte, int> { [0] = 2, [1] = 0 };
            var (dealt, dropped) = SlotSplit.Deal(new[] { 1, 2, 3 }, order, shares);
            Check.Equal("0=1/2 1=", D(dealt, order));
            Check.Equal("3", string.Join(",", dropped));
        }

        [Test]
        public static void SlotSplit_Trim_KeepsFront()
        {
            var p = new[] { new Pick(1, false), new Pick(2, false), new Pick(3, true) };
            Check.Equal("1,2", string.Join(",", SlotSplit.Trim(p, 3, 1).Select(x => x.Plant)));
            Check.Equal(0, SlotSplit.Trim(p, 1, 2).Length);
        }

        static Dictionary<string, bool> AllTags(bool v) => LevelEligibility.BlockingTags.ToDictionary(t => t, _ => v);
        static LevelFlags Ok() => new LevelFlags(0, true, false, false, AllTags(false));

        [Test] public static void LevelEligibility_PlainAdventure_Eligible() => Check.True(LevelEligibility.WhyNot(Ok()) == null, "eligible");

        [Test]
        public static void LevelEligibility_EachBlockingTag_Blocks()
        {
            Check.Equal(22, LevelEligibility.BlockingTags.Length);   // 4.2 has no isRogue tag
            Check.True(!LevelEligibility.BlockingTags.Contains("isTutor"), "tutorial levels are played together (owner 2026-12-02)");
            foreach (var t in LevelEligibility.BlockingTags)
            {
                var tags = AllTags(false); tags[t] = true;
                Check.Equal(t, LevelEligibility.WhyNot(Ok() with { BoardTags = tags }), t);
            }
        }

        [Test]
        public static void LevelEligibility_OtherReasons()
        {
            Check.Equal("not classic Adventure", LevelEligibility.WhyNot(Ok() with { LevelType = 4 }));   // 3 is Survival, played together
            Check.Equal("no card pick", LevelEligibility.WhyNot(Ok() with { CanSelectCard = false }));
            Check.Equal("a preset level", LevelEligibility.WhyNot(Ok() with { HasLevelData = true }));
            Check.True(LevelEligibility.WhyNot(Ok() with { HasTutor = true }) == null, "a tutorial level is played together");
            var tut = AllTags(false); tut["isTutor"] = true;
            Check.True(LevelEligibility.WhyNot(Ok() with { BoardTags = tut }) == null, "the isTutor flag does not block");
            var missing = AllTags(false); missing.Remove("isBoss");
            Check.Equal("isBoss", LevelEligibility.WhyNot(Ok() with { BoardTags = missing }));
        }
    }
}
