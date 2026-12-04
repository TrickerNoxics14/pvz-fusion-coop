using System;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        static bool[] Done(params int[] levels) { var b = new bool[100]; foreach (var l in levels) b[l] = true; return b; }

        [Test]
        public static void Reward_MarksTheLevel_AdvancesOnlyOnTheCurrentOne()
        {
            Check.Equal((true, true), Reward.For(10, Done(1, 2, 3), 10));
            Check.Equal((true, false), Reward.For(11, Done(), 10));   // a level not reached: marked only
            Check.Equal((true, false), Reward.For(3, Done(3), 10));   // replayed
        }

        [Test]
        public static void Reward_LastLevel_NewGamePlusOnlyWithEveryLevelBefore()
        {
            var all = Done(Enumerable.Range(1, 44).ToArray());
            Check.Equal((true, true), Reward.For(45, all, 45));
            all[7] = false;
            Check.Equal((true, false), Reward.For(45, all, 45));
            Check.Equal((true, false), Reward.For(45, Done(), 10));
        }

        [Test]
        public static void Reward_OutOfRange_Nothing()
        {
            Check.Equal((false, false), Reward.For(0, Done(), 0));
            Check.Equal((false, false), Reward.For(46, Done(), 46));
            Check.Equal((false, false), Reward.For(12, new bool[5], 12));
        }

        [Test]
        public static void Reward_WonReachesFriendsInTheLevel_Once()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            var late = rig.Join("Bob");
            rig.Pump(() => late.Level.Enter != null, "Bob loading");
            rig.Host.LevelWon(250);
            rig.Host.LevelWon(250);
            rig.Pump(() => a.Won != null, "Ann told");
            Check.Equal(250L, a.Won!.Coins);
            Check.True(late.Won == null, "Bob was not in the level yet");
        }

        [Test]
        public static void LevelWon_RoundTrip_NegativeCoinsRefused()
        {
            var m = new LevelWon(4, 99);
            Check.Equal(m, (LevelWon)MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m))));
            Check.Equal((ushort)29, (ushort)MsgType.LevelWon);
            var bad = MessageCodec.ToPayload(m); BitConverter.GetBytes(-1L).CopyTo(bad, 4);
            try { MessageCodec.Decode(new Frame(MsgType.LevelWon, 1, 2, bad)); Check.True(false, "accepted"); } catch (FrameException) { }
        }
    }
}
