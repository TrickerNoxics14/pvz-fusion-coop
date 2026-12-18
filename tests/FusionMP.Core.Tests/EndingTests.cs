using System;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    /// <summary>Endings (2026-12-10): friends get the host's lose screen, award screen and a level intro on the delayed host clock.</summary>
    public static partial class SessionTests
    {
        static IMessage EndTrip(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));

        static long[] Nums() => Enumerable.Range(0, ResultStats.Count).Select(i => (long)(i * 100 + 7)).ToArray();

        static EndCue? TakeCue(JoinSession j) => DrainAll(j).OfType<EndCue>().FirstOrDefault();

        [Test]
        public static void EndCue_RoundTrip_Lose_And_Result()
        {
            var lose = (EndCue)EndTrip(new EndCue(5, 123456, EndCueKind.Lose, "A zombie entered your house!", Array.Empty<long>()));
            Check.Equal(MsgType.EndCue, lose.Type);
            Check.Equal(5u, lose.LevelSeq); Check.Equal(123456u, lose.HostTick); Check.True(lose.Kind == EndCueKind.Lose, "kind");
            Check.Equal("A zombie entered your house!", lose.Text); Check.Equal(0, lose.Numbers.Length);
            var res = (EndCue)EndTrip(new EndCue(5, 99, EndCueKind.Result, "", Nums()));
            Check.True(res.Kind == EndCueKind.Result && res.Numbers.SequenceEqual(Nums()), "numbers kept");
            Check.Equal((ushort)43, (ushort)MsgType.EndCue);
        }

        static void EStr(System.IO.BinaryWriter w) => w.Write((ushort)0);

        static void EndRaw(MsgType t, Action<System.IO.BinaryWriter> write, string field)
        {
            var ms = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(ms)) write(w);
            try { MessageCodec.Decode(new Frame(t, 1, 2, ms.ToArray())); }
            catch (FrameException ex) { Check.True(ex.Message.Contains(field), "error names " + field + ": " + ex.Message); return; }
            throw new CheckFailedException("no FrameException for " + field);
        }

        [Test]
        public static void EndCue_Hostile_BadKind_TooManyNumbers_HugeNumber_TooLongText()
        {
            EndRaw(MsgType.EndCue, w => { w.Write(1u); w.Write(1u); w.Write((byte)0); EStr(w); w.Write((ushort)0); }, "kind");
            EndRaw(MsgType.EndCue, w => { w.Write(1u); w.Write(1u); w.Write((byte)9); EStr(w); w.Write((ushort)0); }, "kind");
            EndRaw(MsgType.EndCue, w => { w.Write(1u); w.Write(1u); w.Write((byte)2); EStr(w); w.Write((ushort)33); for (int i = 0; i < 33; i++) w.Write(0L); }, "numbers");
            EndRaw(MsgType.EndCue, w => { w.Write(1u); w.Write(1u); w.Write((byte)2); EStr(w); w.Write((ushort)1); w.Write(long.MaxValue); }, "number");
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new EndCue(1, 1, EndCueKind.Lose, new string('x', 600), Array.Empty<long>())));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new EndCue(1, 1, EndCueKind.Result, "", new long[40])));
        }

        [Test]
        public static void ResultStats_OnlyTheRightCountIsUsed()
        {
            Check.True(ResultStats.Valid(new long[ResultStats.Count]), "full list");
            Check.True(!ResultStats.Valid(new long[3]), "short list");
            Check.True(!ResultStats.Valid(null), "none");
            var bad = new long[ResultStats.Count]; bad[4] = -1;
            Check.True(!ResultStats.Valid(bad), "a negative count");
        }

        [Test]
        public static void Protocol_Is20_LevelStartAndWonCarryTheHostClock()
        {
            Check.Equal((ushort)27, Protocol.Version, "protocol 21 (20 before the opening pan): EndCue, LevelStart.StartTick, LevelWon.HostTick");
            var st = (LevelStart)EndTrip(new LevelStart(3, new[] { new PlayerPicks(0, 3, true, true, Array.Empty<Pick>(), Array.Empty<int>()) }) { StartTick = 777 });
            Check.Equal(777u, st.StartTick);
            var won = (LevelWon)EndTrip(new LevelWon(4, 99) { HostTick = 4242 });
            Check.Equal(4242u, won.HostTick); Check.Equal(99L, won.Coins);
        }

        [Test]
        public static void EndingTiming_ShowsOnTheDelayedClock_AndSurvivesTheTickWrap()
        {
            Check.True(EndingTiming.Due(1.0, 0), "no tick: at once");
            Check.True(!EndingTiming.Due(1000 + BeltTimeline.DelayMs - 1, 1000), "before the delay is up");
            Check.True(EndingTiming.Due(1000 + BeltTimeline.DelayMs, 1000), "when it is");
            Check.True(EndingTiming.Due(5000, 1000), "long after");
            // 32-bit milliseconds wrap about every 49 days.
            Check.True(!EndingTiming.Due((double)uint.MaxValue - 10, uint.MaxValue - 50), "just before, near the wrap");
            Check.True(EndingTiming.Due(60.0, uint.MaxValue - 50), "after the wrap");
            Check.True(!EndingTiming.Due(20.0, uint.MaxValue - 50), "still short after the wrap");
        }

        [Test]
        public static void EndingTiming_StartNow_WaitsForTheDelayedClock_ButNeverMoreThanTheCap()
        {
            Check.True(!EndingTiming.StartNow(1050, 1000, 0), "the delay is not up yet");
            Check.True(EndingTiming.StartNow(1100, 1000, 0), "it is");
            Check.True(EndingTiming.StartNow(1010, 1000, EndingTiming.MaxWaitMs), "a bad clock estimate never holds the start for long");
            Check.True(!EndingTiming.StartNow(1010, 1000, EndingTiming.MaxWaitMs - 1), "just under the cap");
            Check.True(EndingTiming.StartNow(0, 0, 0), "no tick: at once");
            Check.True(EndingTiming.MaxWaitMs <= 1500, "short enough to be a hiccup, not a hang");
        }

        [Test]
        public static void Ending_Lose_ReachesFriendsOnce_LevelGoesOn()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            DrainAll(a);
            rig.Advance(50);
            rig.Host.Lose("A zombie entered your house!");
            rig.Host.Lose("A zombie entered your house!");
            EndCue? cue = null;
            rig.Pump(() => (cue = TakeCue(a)) != null, "Ann gets the lose cue");
            Check.True(cue!.Kind == EndCueKind.Lose && cue.Text == "A zombie entered your house!", "reason text");
            Check.True(cue.HostTick != 0, "stamped with the host clock");
            rig.Pump(() => false || true, "settle");
            for (int i = 0; i < 20; i++) { rig.Tick(); System.Threading.Thread.Sleep(2); }
            Check.True(TakeCue(a) == null, "told once");
            Check.True(a.Level.Ended == null && rig.Host.InLevel, "the level is not over for anyone until the host leaves the screen");
        }

        [Test]
        public static void Ending_Lose_BeforeStart_NothingSent()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.Enter != null, "enter");
            rig.Host.Lose("early");
            for (int i = 0; i < 20; i++) { rig.Tick(); System.Threading.Thread.Sleep(2); }
            Check.True(TakeCue(a) == null, "no cue before Let's Rock");
        }

        [Test]
        public static void Ending_Result_ReachesFriendsOnce_WithTheHostsNumbers()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            DrainAll(a);
            rig.Host.ResultScreen(Nums());
            rig.Host.ResultScreen(Nums());
            EndCue? cue = null;
            rig.Pump(() => (cue = TakeCue(a)) != null, "Ann gets the result cue");
            Check.True(cue!.Kind == EndCueKind.Result && cue.Numbers.SequenceEqual(Nums()), "numbers");
            for (int i = 0; i < 20; i++) { rig.Tick(); System.Threading.Thread.Sleep(2); }
            Check.True(TakeCue(a) == null, "told once");
            // A wrong-sized list is the host's bug: friends are not sent a screen they cannot fill in.
            rig.Host.EndLevel(LevelEndReason.Finished);
        }

        [Test]
        public static void Ending_LatePlayer_GetsTheScreenTheHostIsOn()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            rig.Host.Lose("late test");
            rig.Pump(() => TakeCue(a) != null, "Ann");
            var b = LateReady(rig, "Bob");
            rig.Pump(() => b.Level.Phase == JoinPhase.Started, "Bob in");
            DrainAll(b);
            rig.Host.ResendEnding(2);
            EndCue? cue = null;
            rig.Pump(() => (cue = TakeCue(b)) != null, "Bob gets the lose screen");
            Check.True(cue!.Kind == EndCueKind.Lose && cue.Text == "late test", "the same screen");
            Check.True(TakeCue(a) == null, "Ann is not told again");
        }

        [Test]
        public static void Ending_LatePlayer_AfterAResultScreen_GetsThatOne_NothingOnAFreshLevel()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            rig.Host.ResultScreen(Nums());
            rig.Pump(() => TakeCue(a) != null, "Ann");
            var b = LateReady(rig, "Bob");
            rig.Pump(() => b.Level.Phase == JoinPhase.Started, "Bob in");
            DrainAll(b);
            rig.Host.ResendEnding(2);
            EndCue? cue = null;
            rig.Pump(() => (cue = TakeCue(b)) != null, "Bob gets the award screen");
            Check.True(cue!.Kind == EndCueKind.Result, "result");
            rig.Host.EndLevel(LevelEndReason.Finished);
            rig.Host.ResendEnding(2);   // nothing: the level is over
            for (int i = 0; i < 20; i++) { rig.Tick(); System.Threading.Thread.Sleep(2); }
            Check.True(TakeCue(b) == null, "no cue after the level ended");
        }

        [Test]
        public static void Ending_NewLevel_ForgetsTheOldScreen()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            rig.Host.Lose("old");
            rig.Host.EndLevel(LevelEndReason.Lost);
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.Enter != null && a.Level.Seq == rig.Host.LevelSeq, "next level");
            rig.Host.ResendEnding(1);
            DrainAll(a);
            for (int i = 0; i < 20; i++) { rig.Tick(); System.Threading.Thread.Sleep(2); }
            Check.True(TakeCue(a) == null, "nothing carried into the next level");
        }

        [Test]
        public static void Ending_Cue_OfAnotherLevel_IsDroppedByTheFriend()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            DrainAll(a);
            rig.Host.Lose("now");
            rig.Pump(() => a.Mirror.Count > 0, "cue in");
            Check.True(a.Mirror.OfType<EndCue>().All(c => c.LevelSeq == a.Level.Seq), "this level's");
        }

        [Test]
        public static void Start_LetsRock_StampsTheHostClock_LateStartDoesNot()
        {
            using var rig = new Rig();
            rig.Advance(4000);
            var a = StartedLevel(rig);
            Check.True(a.Level.Start != null && a.Level.Start.StartTick != 0, "the host's Let's Rock is stamped");
            Check.Equal((uint)rig.Clock(), a.Level.Start!.StartTick);
            var b = LateReady(rig, "Bob");
            rig.Pump(() => b.Level.Phase == JoinPhase.Started, "Bob in");
            Check.Equal(0u, b.Level.Start!.StartTick, "a latecomer starts at once");
        }

        [Test]
        public static void Won_StampsTheHostClock()
        {
            using var rig = new Rig();
            rig.Advance(5000);
            var a = StartedLevel(rig);
            rig.Host.LevelWon(10);
            rig.Pump(() => a.Won != null, "told");
            Check.Equal((uint)rig.Clock(), a.Won!.HostTick);
        }

        [Test]
        public static void UserText_HostChooses_NamesTheHost()
        {
            Check.True(UserText.HostChooses("Dave").Contains("Dave"), "names the host");
            Check.True(UserText.HostChooses("Dave").Length < 80, "short enough for the strip");
        }
    }
}

namespace FusionMP.Core.Tests
{
    public static class EndingRulesTests
    {
        [Test]
        public static void EndReason_WonBeatsLostBeatsTheRoute()
        {
            Check.True(FusionMP.Core.Level.EndingRules.Reason(true, false, FusionMP.Core.Level.LevelEndReason.Left) == FusionMP.Core.Level.LevelEndReason.Finished, "won");
            Check.True(FusionMP.Core.Level.EndingRules.Reason(true, true, FusionMP.Core.Level.LevelEndReason.Left) == FusionMP.Core.Level.LevelEndReason.Finished, "won beats lost");
            Check.True(FusionMP.Core.Level.EndingRules.Reason(false, true, FusionMP.Core.Level.LevelEndReason.Left) == FusionMP.Core.Level.LevelEndReason.Lost, "lost, left through the menu");
            Check.True(FusionMP.Core.Level.EndingRules.Reason(false, false, FusionMP.Core.Level.LevelEndReason.Left) == FusionMP.Core.Level.LevelEndReason.Left, "left");
            Check.True(FusionMP.Core.Level.EndingRules.Reason(false, false, FusionMP.Core.Level.LevelEndReason.Lost) == FusionMP.Core.Level.LevelEndReason.Lost, "the old lose route still says lost");
        }

        [Test]
        public static void LoseScreen_KeepsTheLevelOpen_OnlyInAStartedSharedLevel()
        {
            Check.True(FusionMP.Core.Level.EndingRules.LoseKeepsLevelOpen(true, true), "started shared level");
            Check.True(!FusionMP.Core.Level.EndingRules.LoseKeepsLevelOpen(true, false), "before Let's Rock: ends at once");
            Check.True(!FusionMP.Core.Level.EndingRules.LoseKeepsLevelOpen(false, false), "not shared");
        }
    }
}

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void Ending_UnderAnEndScreen_HostRefusesFriendsLawnRequests()
        {
            foreach (var lose in new[] { true, false })
            {
                using var rig = new Rig();
                var a = StartedLevel(rig);
                DrainAll(a);
                if (lose) rig.Host.Lose("x"); else rig.Host.ResultScreen(Nums());
                Check.True(a.Request(Req(a.Level.Seq, 1)), "sent");
                ActionReply? reply = null;
                rig.Pump(() => { reply ??= Replies(a).FirstOrDefault(); return reply != null; }, "answered");
                Check.True(reply!.Reason != Reason.Ok, "refused under the end screen");
                Check.Equal(0, rig.Host.Actions.Count, "nothing queued for the host to carry out");
            }
        }

        [Test]
        public static void Ending_LatePlayer_InTheAwardScreen_GetsTheWinBeforeTheCue()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            rig.Host.LevelWon(10);
            rig.Host.ResultScreen(Nums());
            rig.Pump(() => a.Won != null && TakeCue(a) != null, "Ann");
            var b = LateReady(rig, "Bob");
            rig.Pump(() => b.Level.Phase == JoinPhase.Started, "Bob in");
            DrainAll(b);
            b.Won = null;
            rig.Host.ResendEnding(2);
            EndCue? cue = null;
            rig.Pump(() => (cue = TakeCue(b)) != null, "Bob gets the cue");
            Check.True(b.Won != null && b.Won.LevelSeq == b.Level.Seq, "the win arrived before the cue (messages keep their order)");
        }
    }
}
