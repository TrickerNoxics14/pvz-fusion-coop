using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    /// <summary>Play runs 1 and 2 (2026-12-03): a friend picked two cards and pressed ready in one burst; a host state sent
    /// before the host saw that ready (same picks, ready=false) arrived after it, and the friend took it as "the host
    /// un-readied me", so Let's Rock never came. Each MyPicks now carries a revision the host echoes per player.</summary>
    public static class PickSyncTests
    {
        static PlayerPicks Me(bool ready, ushort rev) => new PlayerPicks(1, 5, true, ready, new[] { new Pick(0, false), new Pick(2, false) }, new int[0], rev);

        [Test]
        public static void PickSync_OlderState_ReadyIgnored()
        {
            Check.True(!PickSync.AdoptHostReady(8, Me(false, 7)), "a state answering my previous message does not change my ready");
        }

        [Test]
        public static void PickSync_CurrentState_HostVerdictAdopted()
        {
            Check.True(PickSync.AdoptHostReady(8, Me(false, 8)), "the host saw my last message and says not ready: adopted");
        }

        [Test]
        public static void PickSync_StateKey_ChangesWithMyReadyAndRev()
        {
            // Final review: the friend skipped a state whose only change was its own ready (or revision), so a host
            // verdict that flipped just the ready was never taken.
            PickState S(bool ready, ushort rev) => new PickState(1, new[] { Me(ready, rev), new PlayerPicks(0, 5, true, true, new[] { new Pick(1, false) }, new int[0]) }, "");
            Check.True(PickSync.StateKey(S(true, 3), 1) != PickSync.StateKey(S(false, 3), 1), "ready flip changes the key");
            Check.True(PickSync.StateKey(S(true, 3), 1) != PickSync.StateKey(S(true, 4), 1), "revision changes the key");
            Check.Equal(PickSync.StateKey(S(true, 3), 1), PickSync.StateKey(S(true, 3), 1));
        }

        [Test]
        public static void PickSync_HostEchoesRevision()
        {
            var l = new HostLevel(1, LevelMessageTests.SampleEnter() with { LevelSeq = 1, TotalSlots = 10, Shares = new (byte, byte)[] { (0, 5), (1, 5) }, Forced = new (byte, int)[0] },
                new byte[] { 0, 1 }, 0, id => "p" + id);
            l.OnLoaded(1, new LevelLoaded(1, true, "", Enumerable.Range(0, 50).ToArray()));
            l.OnPicks(1, new MyPicks(1, new[] { new Pick(0, false) }, false, 3));
            Check.Equal((ushort)3, l.State().Players.Single(p => p.Id == 1).Rev);
            l.OnPicks(1, new MyPicks(1, new[] { new Pick(0, false), new Pick(2, false) }, true, 4));
            Check.Equal((ushort)4, l.State().Players.Single(p => p.Id == 1).Rev);
        }

        [Test]
        public static void PickSync_RevisionOnTheWire()
        {
            var m = (MyPicks)MessageCodec.Decode(new Frame(MsgType.MyPicks, 1, 2, MessageCodec.ToPayload(new MyPicks(5, new[] { new Pick(7, false) }, true, 513))));
            Check.Equal((ushort)513, m.Rev);
            var s = new PickState(5, new[] { new PlayerPicks(1, 5, true, true, new[] { new Pick(7, false) }, new int[0], 514) }, "");
            var back = (PickState)MessageCodec.Decode(new Frame(MsgType.PickState, 1, 2, MessageCodec.ToPayload(s)));
            Check.Equal((ushort)514, back.Players[0].Rev);
        }
    }
}
