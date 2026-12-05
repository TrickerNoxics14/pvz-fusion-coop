using System.Linq;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    /// <summary>Conveyor levels: one belt for everyone, first use takes the card (owner 2026-12-05).</summary>
    public static class SharedBeltTests
    {
        static BeltDeal Shared() { var b = new BeltDeal { Shared = true }; b.Join(0); b.Seat(1, "Ann"); b.Seat(2, "Bob"); return b; }
        static string Ids(BeltDeal b, byte p) => string.Join(",", b.Of(p).Select(c => c.Id));

        [Test]
        public static void SharedBelt_EveryoneSeesEveryCard()
        {
            var b = Shared();
            for (uint i = 1; i <= 3; i++) Check.Equal((byte)0, b.Deal(i, 10 + (int)i));   // all stay on the host's belt
            Check.Equal("1,2,3", Ids(b, 0)); Check.Equal("1,2,3", Ids(b, 1)); Check.Equal("1,2,3", Ids(b, 2));
        }

        [Test]
        public static void SharedBelt_FirstUseTakesIt()
        {
            var b = Shared(); b.Deal(1, 10); b.Deal(2, 11);
            Check.True(b.TryGet(2, 1, out int type) && type == 10, "Bob may use it");
            Check.True(b.Use(2, 1), "Bob does");
            Check.True(!b.TryGet(1, 1, out _) && !b.Use(1, 1), "gone for Ann");
            Check.Equal("2", Ids(b, 0));
            b.Remove(2);
            Check.Equal("", Ids(b, 1));
        }

        [Test]
        public static void SharedBelt_LeaversChangeNothing_AndTheGamesOwnLimitCounts()
        {
            var b = Shared(); b.Deal(1, 10);
            b.Drop(1);
            Check.Equal("1", Ids(b, 2));
            Check.Equal(1, b.Players.Count(p => p == 2));
            Check.Equal(0, b.CountOf(10, 0));   // the game already sees every card on its own belt
            for (uint i = 2; i < 40; i++) b.Deal(i, 10);
            Check.True(b.CanAdd(0), "the belt's own limit decides");
        }
    }
}
namespace FusionMP.Core.Tests
{
    /// <summary>A level can have both a belt and dropped packets: a card number says which it is.</summary>
    public static class BeltOrDropTests
    {
        [Test]
        public static void CardNumbers_SayWhetherItIsADroppedPacket()
        {
            Check.True(!FusionMP.Core.Play.BeltDeal.IsDropped(1) && !FusionMP.Core.Play.BeltDeal.IsDropped(5000), "belt numbers");
            Check.True(FusionMP.Core.Play.BeltDeal.IsDropped(FusionMP.Core.Play.BeltDeal.FirstDropId), "dropped numbers");
        }
    }
}
