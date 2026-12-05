using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static LevelFlags Battle(params string[] on)
        {
            var tags = LevelEligibility.BlockingTags.Concat(new[] { "zombieBattle" }).ToDictionary(t => t, t => t is "zombieBattle" or "disableSelectCard" or "disableInInterlude");
            foreach (var t in on) tags[t] = true;
            return new LevelFlags(1, false, false, false, tags);
        }

        [Test]
        public static void Eligibility_ZombiesVsZombies()
        {
            var f = Battle();
            Check.True(LevelEligibility.IsZombieBattle(f) && LevelEligibility.NoCardPick(f) && LevelEligibility.ZombieCards(f) && LevelEligibility.WhyNot(f) == null, "shared");
            Check.True(!LevelEligibility.IsZombieBattle(Battle("isConvey")) && !LevelEligibility.IsZombieBattle(f with { LevelType = 0 }), "only that game");
        }

        [Test]
        public static void ZombieBattle_SteerAndSelect_AskTheBoard()
        {
            var board = new PlayRulesTests.FakeBoard();
            var bank = new PacketBank(System.Array.Empty<Packet>());
            var steer = new ActionRequest(1, 1, ActionKind.Steer, 0, false, 1, 0, 0);
            Check.Equal(Reason.Ok, PlayRules.Handle(bank, board, steer, 1).Reason);
            Check.Equal(Reason.Refused, PlayRules.Handle(bank, board, steer with { Row = 5 }, 1).Reason);   // one step at a time
            Check.Equal(Reason.Refused, PlayRules.Handle(bank, board, steer with { Row = 0, Col = 0 }, 1).Reason);
            Check.Equal(Reason.Ok, PlayRules.Handle(bank, board, new ActionRequest(1, 2, ActionKind.Select, 0, false, 0, 0, 9), 1).Reason);
            Check.Equal("steer 1,0;select 9", string.Join(";", board.Commands));
            var p = new FriendPending();
            Check.True(p.Steer(1, 1, 0, 0)!.Row == 1 && p.Steer(1, 0, 1, 0) == null && p.Select(1, 9, 0)!.EntityId == 9, "one step open at a time");
            Check.Equal(ActionKind.Select, ((ActionRequest)Decoded(new ActionRequest(1, 1, ActionKind.Select, 0, false, 0, 0, 9))).Kind);
        }
    }
}
