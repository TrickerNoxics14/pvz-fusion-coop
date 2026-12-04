using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static LevelFlags Vase(params string[] on)
        {
            var tags = LevelEligibility.BlockingTags.ToDictionary(t => t, t => t == "isScaryPot" || t == "disableInInterlude");
            foreach (var t in on) tags[t] = true;
            return new LevelFlags(1, true, true, false, tags);
        }

        [Test]
        public static void Eligibility_Vasebreaker_SharedWithoutACardPick()
        {
            var f = Vase();
            Check.True(LevelEligibility.IsVasebreaker(f) && LevelEligibility.NoCardPick(f) && LevelEligibility.WhyNot(f) == null && !LevelEligibility.ZombieCards(f), "shared");
            Check.True(!LevelEligibility.IsVasebreaker(Vase("isConvey")), "another rule blocks");
            Check.True(!LevelEligibility.IsVasebreaker(f with { LevelType = 0 }), "challenge only");
        }

        [Test]
        public static void Vase_FirstToTake_OwnsTheCardAndPlantsItOnce()
        {
            var board = new PlayRulesTests.FakeBoard { Sun = 0 };
            board.Drops[7] = 13;
            var deal = new BeltDeal();
            var bank = new PacketBank(System.Array.Empty<Packet>());
            var take = new ActionRequest(1, 1, ActionKind.Take, 0, false, 0, 0, 7);
            Check.Equal(Reason.Ok, PlayRules.Handle(bank, board, take, 1, deal).Reason);
            Check.Equal(Reason.Refused, PlayRules.Handle(bank, board, take with { ReqId = 2 }, 2, deal).Reason);   // gone
            var plant = new ActionRequest(1, 3, ActionKind.Plant, 13, false, 2, 1, 7);
            Check.Equal(Reason.NotYours, PlayRules.Handle(bank, board, plant, 2, deal).Reason);
            Check.Equal(Reason.Ok, PlayRules.Handle(bank, board, plant, 1, deal).Reason);
            Check.Equal(Reason.NotYours, PlayRules.Handle(bank, board, plant with { ReqId = 4 }, 1, deal).Reason);
        }

        [Test]
        public static void Vase_ALeaversCards_ComeBack()
        {
            var deal = new BeltDeal();
            deal.Give(1, 7, 13);
            deal.Give(2, 8, 0);
            var back = deal.Reclaim(id => id != 1);
            Check.Equal((1, 13), (back.Count, back[0].Type));
            Check.True(!deal.TryGet(1, 7, out _) && deal.TryGet(2, 8, out _), "only the leaver's");
        }

        [Test]
        public static void Vase_Break_AsksTheBoard()
        {
            var board = new PlayRulesTests.FakeBoard();
            var bank = new PacketBank(System.Array.Empty<Packet>());
            var q = new ActionRequest(1, 1, ActionKind.Break, 0, false, 2, 6, 0);
            Check.Equal(Reason.Ok, PlayRules.Handle(bank, board, q, 1).Reason);
            Check.Equal(Reason.Refused, PlayRules.Handle(bank, board, q, 1).Reason);   // already broken
            var p = new FriendPending();
            var b = p.Break(1, 2, 6, 0)!;
            Check.True(b.Kind == ActionKind.Break && b.Row == 2 && b.Col == 6 && p.Break(1, 2, 6, 0) == null, "one open per vase");
            Check.True(p.Take(1, 7, 0)!.EntityId == 7 && p.Take(1, 7, 0) == null, "one open per card");
        }

        [Test]
        public static void DropState_RoundTrips()
        {
            var m = (DropState)Decoded(new DropState(3, new[] { new DropCard(7, 13, 1.5f, -2f) }));
            Check.Equal((3u, 1, 7u, 13), (m.LevelSeq, m.Cards.Length, m.Cards[0].Id, m.Cards[0].Type));
            Check.Equal((1.5f, -2f), (m.Cards[0].X, m.Cards[0].Y));
            var q = (ActionRequest)Decoded(new ActionRequest(1, 1, ActionKind.Take, 0, false, 0, 0, 7));
            Check.Equal(ActionKind.Take, q.Kind);
        }
    }
}
