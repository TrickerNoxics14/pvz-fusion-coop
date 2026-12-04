using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static IMessage Decoded(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));

        static LevelFlags Puzzle(params string[] on)
        {
            var tags = LevelEligibility.BlockingTags.ToDictionary(t => t, t => t == "isIZ");
            foreach (var t in on) tags[t] = true;
            return new LevelFlags(2, false, true, false, tags);
        }

        [Test]
        public static void Eligibility_Puzzle_SharedWithItsOwnZombieCards()
        {
            var f = Puzzle();
            Check.True(LevelEligibility.IsPuzzle(f) && LevelEligibility.NoCardPick(f) && LevelEligibility.ZombieCards(f) && LevelEligibility.WhyNot(f) == null, "shared");
            Check.True(!LevelEligibility.IsPuzzle(f with { HasLevelData = false }), "Auto-fight & Sandbox stays solo");
            Check.True(LevelEligibility.WhyNot(f with { HasLevelData = false }) != null, "with a reason");
            Check.True(!LevelEligibility.IsPuzzle(Puzzle("isConvey")), "another rule blocks");
            Check.True(!LevelEligibility.IsPuzzle(f with { LevelType = 1 }), "puzzle type only");
        }

        [Test]
        public static void FriendPending_Zombie_CarriesTheColumn()
        {
            var p = new FriendPending();
            var q = p.Zombie(4, 7, 2, 0, 6)!;
            Check.Equal((2, 6), ((int)q.Row, (int)q.Col));
        }

        [Test]
        public static void PacketBank_ZombieCardWithoutRecharge_IsUsable()
        {
            // Puzzle cards have no recharge at all; only a card the host could not read (cd below 0) has no packet.
            int key = PacketBank.ZombieKey(0), missing = PacketBank.ZombieKey(4);
            var bank = PacketBank.Build(new[] { new Pick(key, false), new Pick(missing, false) }, System.Array.Empty<int>(),
                new System.Collections.Generic.HashSet<int>(), (t, x) => t == key ? (50, 0f, 1) : (-1, -1f, 1));
            Check.Equal(Reason.Ok, bank.Check(key, false, 100));
            bank.Used(key, false);
            Check.Equal(Reason.Ok, bank.Check(key, false, 100));
            Check.Equal(Reason.Unsupported, bank.Check(missing, false, 100));
        }

        [Test]
        public static void BoardState_CarriesTheBrainsLeft()
        {
            var b = (BoardState)Decoded(new BoardState(4, 900, 150, 0, 0, 0, 0, 100) { Brains = 0b10101 });
            Check.Equal((byte)0b10101, b.Brains);
            Check.Equal((byte)0, new BoardState(4, 900, 0, 0, 0, 0, 0, 100).Brains);
        }
    }
}
