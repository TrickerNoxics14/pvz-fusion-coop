using System.Linq;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    /// <summary>Conveyor levels: belt cards are dealt to the players in turn (design 2026-12-03).</summary>
    public static class BeltDealTests
    {
        static BeltDeal Two() { var b = new BeltDeal(); b.Join(0); b.Join(1); return b; }
        static string Ids(BeltDeal b, byte p) => string.Join(",", b.Of(p).Select(c => c.Id));

        [Test]
        public static void Belt_DealsInTurn_HostThenJoinOrder()
        {
            var b = Two(); b.Join(2); b.Join(1);   // joining twice takes no second turn
            for (uint i = 1; i <= 4; i++) b.Deal(i, 10);
            Check.Equal("1,4", Ids(b, 0));
            Check.Equal("2", Ids(b, 1));
            Check.Equal("3", Ids(b, 2));
        }

        [Test]
        public static void Belt_Cap_CountsEveryonesCards()
        {
            var b = Two();
            for (uint i = 1; i <= 13; i++) { Check.True(b.CanAdd(0), "room " + i); b.Deal(i, 10); }
            Check.True(!b.CanAdd(0), "13 together is full");
            b.Remove(1);
            Check.True(b.CanAdd(0), "room after a card is used");
            Check.True(!b.CanAdd(1), "a card outside the deal (a special card) fills a place too");
        }

        [Test]
        public static void Belt_Use_OnlyTheOwner_ExactCard()
        {
            var b = Two();
            b.Deal(1, 10); b.Deal(2, 12); b.Deal(3, 10); b.Deal(4, 12);
            Check.True(!b.TryGet(1, 1, out _), "the host's card is not player 1's");
            Check.True(b.TryGet(1, 4, out int t) && t == 12, "own card and its plant");
            Check.True(!b.Use(0, 2), "another's card is not used");
            Check.True(b.Use(1, 4), "own card used");
            Check.Equal("2", Ids(b, 1));   // the twin of the same plant stays
            Check.True(!b.Use(1, 4), "used once");
        }

        [Test]
        public static void Belt_LateJoiner_EntersTheTurnOrder()
        {
            var b = new BeltDeal(); b.Join(0);
            b.Deal(1, 10); b.Join(1);
            b.Deal(2, 10); b.Deal(3, 10);
            Check.Equal("1,3", Ids(b, 0));
            Check.Equal("2", Ids(b, 1));
        }

        [Test]
        public static void Belt_Drop_RedealsItsCards()
        {
            var b = Two(); b.Join(2);
            for (uint i = 1; i <= 6; i++) b.Deal(i, 10);   // 0:1,4  1:2,5  2:3,6
            b.Drop(1);
            Check.Equal("", Ids(b, 1));
            Check.Equal(6, b.Total);
            Check.True(!b.Use(1, 2), "a redealt card is no longer theirs");
            Check.Equal(3, b.Of(0).Count);
            Check.Equal(3, b.Of(2).Count);
        }

        [Test]
        public static void Belt_Rekey_KeepsCardsAndTurn()
        {
            var b = Two();
            b.Deal(1, 10); b.Deal(2, 12);
            b.Rekey(1, 3);
            Check.Equal("2", Ids(b, 3));
            Check.Equal("", Ids(b, 1));
            b.Deal(3, 10); b.Deal(4, 10);
            Check.Equal("2,4", Ids(b, 3));
        }

        [Test]
        public static void Belt_CountOfType_LeavesOutOnePlayer()
        {
            var b = Two();
            b.Deal(1, 10); b.Deal(2, 10); b.Deal(3, 12); b.Deal(4, 10);
            Check.Equal(2, b.CountOf(10, 0));   // the host's own are counted by the game
            Check.Equal(0, b.CountOf(12, 0));
        }
    }
}
