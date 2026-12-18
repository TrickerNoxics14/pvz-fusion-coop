using System;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    /// <summary>The opening camera pan on the host's clock (2026-12-10): every copy holds its time after EnterGame and is let go
    /// at one host-clock moment.</summary>
    public static partial class SessionTests
    {
        // ---------------------------------------------------------------- the gate (host side rules)

        [Test]
        public static void PanGate_Releases_WhenEveryoneIsReady_AtNowPlusTheLead()
        {
            var g = new PanGate(4, new byte[] { 1, 2 }, 1000);
            Check.True(!g.Poll(1000), "nobody ready");
            g.Ready(1);
            Check.True(!g.Poll(1100), "one of two");
            g.Ready(2);
            Check.True(g.Poll(1200), "both ready: it releases");
            Check.True(g.Released, "released");
            Check.Equal(1200u + (uint)PanGate.LeadMs, g.Tick, "tick is the release moment plus the lead");
            Check.True(!g.Poll(1300), "it releases only once");
            Check.Equal(1200u + (uint)PanGate.LeadMs, g.Tick, "tick stays");
        }

        [Test]
        public static void PanGate_NoOneToWaitFor_ReleasesAtOnce()
        {
            var g = new PanGate(4, Array.Empty<byte>(), 5000);
            Check.True(g.Poll(5000), "nobody is expected");
            Check.Equal(5000u + (uint)PanGate.LeadMs, g.Tick);
        }

        [Test]
        public static void PanGate_TimesOut_AndGoesOnWithoutTheStragglers()
        {
            var g = new PanGate(4, new byte[] { 1, 2 }, 1000);
            g.Ready(1);
            Check.True(!g.Poll(1000 + PanGate.TimeoutMs - 1), "just under the timeout");
            Check.True(g.Poll(1000 + PanGate.TimeoutMs), "at the timeout");
            Check.True(g.TimedOut, "marked as a timeout");
            Check.True(g.Late(2) && !g.Late(1), "player 2 is the straggler");
            Check.True(PanGate.TimeoutMs >= 8000 && PanGate.TimeoutMs <= 12000, "about ten seconds");
        }

        [Test]
        public static void PanGate_ADroppedPlayer_IsNotWaitedFor_AndStrangersAreIgnored()
        {
            var g = new PanGate(4, new byte[] { 1, 2 }, 0);
            g.Ready(1);
            g.Ready(9);   // not expected: ignored
            Check.True(!g.Poll(10), "player 2 still to come");
            g.Drop(2);
            Check.True(g.Poll(20), "the dropped one is not waited for");
            Check.True(!g.TimedOut, "no timeout");
        }

        [Test]
        public static void PanGate_TickSurvivesTheWrapOf32BitMilliseconds()
        {
            var g = new PanGate(1, Array.Empty<byte>(), (double)uint.MaxValue - 100);
            Check.True(g.Poll((double)uint.MaxValue - 100), "released");
            Check.Equal(unchecked((uint)((long)((double)uint.MaxValue - 100) + PanGate.LeadMs)), g.Tick, "wrapped, not clamped");
        }

        [Test]
        public static void EndingTiming_PanDue_NoDelay_AndSurvivesTheWrap()
        {
            Check.True(EndingTiming.PanDue(0, 0), "no tick: at once");
            Check.True(!EndingTiming.PanDue(999, 1000), "before");
            Check.True(EndingTiming.PanDue(1000, 1000), "at the tick itself, with no mirror delay");
            Check.True(!EndingTiming.PanDue((double)uint.MaxValue - 10, 20), "just before, over the wrap");
            Check.True(EndingTiming.PanDue(30.0, uint.MaxValue - 50), "after the wrap");
            Check.True(EndingTiming.PanDue(5000, 1000), "long after");
        }

        [Test]
        public static void PanSync_Eligible_OnlyWhereTheHostCanDecideFromTheBoardRightAfterEnterGame()
        {
            Check.True(LevelEligibility.PanSync(0, 2), "adventure");
            Check.True(LevelEligibility.PanSync(3, 5), "survival");
            Check.True(!LevelEligibility.PanSync(1, 100), "challenges read their cards from the bank: later");
            Check.True(LevelEligibility.PanSync(3, 37), "Odyssey Investment is together since 2026-12-10: its pan too");
        }

        // ---------------------------------------------------------------- the wire

        [Test]
        public static void Protocol_Is21_PanMessages()
        {
            Check.Equal((ushort)27, Protocol.Version, "protocol 21: PanReady, PanAt, LevelEnter.PanHold");
            Check.Equal((ushort)44, (ushort)MsgType.PanReady);
            Check.Equal((ushort)45, (ushort)MsgType.PanAt);
            var ready = (PanReady)EndTrip(new PanReady(9));
            Check.Equal(9u, ready.LevelSeq); Check.Equal(MsgType.PanReady, ready.Type);
            var at = (PanAt)EndTrip(new PanAt(9, 123456));
            Check.Equal(9u, at.LevelSeq); Check.Equal(123456u, at.Tick); Check.Equal(MsgType.PanAt, at.Type);
        }

        [Test]
        public static void LevelEnter_CarriesPanHold_DefaultOff()
        {
            Check.True(!((LevelEnter)EndTrip(LevelMessageTests.SampleEnter())).PanHold, "off by default");
            Check.True(((LevelEnter)EndTrip(LevelMessageTests.SampleEnter() with { PanHold = true })).PanHold, "on");
        }

        [Test]
        public static void PanMessages_Hostile_Truncated_Trailing()
        {
            EndRaw(MsgType.PanReady, w => { w.Write((ushort)1); }, "PanReady");
            EndRaw(MsgType.PanAt, w => { w.Write(1u); }, "PanAt");
            EndRaw(MsgType.PanAt, w => { w.Write(1u); w.Write(2u); w.Write((byte)3); }, "PanAt");
        }

        // ---------------------------------------------------------------- the session

        static JoinSession PanLevel(Rig rig, string name, bool hold = true)
        {
            var a = rig.Join(name);
            rig.Host.BeginLevel(seq => Enter(rig)(seq) with { PanHold = hold });
            rig.Pump(() => a.Level.Enter != null, name + " gets the level");
            return a;
        }

        static PanAt? TakePan(Rig rig, JoinSession j, string what, int ms = 3000)
        {
            PanAt? got = null;
            try { rig.Pump(() => (got = j.Pan) != null, what, ms); } catch (CheckFailedException) { return null; }
            return got;
        }

        [Test]
        public static void PanHold_HostWaitsForTheFriend_ThenBothGetTheSameTick()
        {
            using var rig = new Rig();
            rig.Advance(7000);
            var a = PanLevel(rig, "Ann");
            rig.Host.BeginPanHold();
            Check.True(!rig.Host.PanReleased, "waiting for Ann");
            for (int i = 0; i < 10; i++) { rig.Tick(); System.Threading.Thread.Sleep(2); }
            Check.True(a.Pan == null, "nothing sent before Ann is ready");
            rig.Advance(800);
            a.SendPanReady();
            rig.Pump(() => rig.Host.PanReleased, "the host releases when Ann is ready");
            var at = TakePan(rig, a, "Ann gets the tick")!;
            Check.Equal(rig.Host.LevelSeq, at.LevelSeq);
            Check.Equal(rig.Host.PanTick, at.Tick, "the host holds the same tick it sent");
            Check.Equal((uint)rig.Clock() + (uint)PanGate.LeadMs, at.Tick, "release moment plus the lead");
        }

        [Test]
        public static void PanHold_HostGoesOnAfterTheTimeout_AndALateFriendIsToldTheOldTick()
        {
            using var rig = new Rig();
            var a = PanLevel(rig, "Ann");
            rig.Host.BeginPanHold();
            for (int s = 0; s < 11; s++) { rig.Advance(1000); rig.Tick(); System.Threading.Thread.Sleep(5); }
            rig.Pump(() => rig.Host.PanReleased, "released by the timeout");
            uint tick = rig.Host.PanTick;
            var at = TakePan(rig, a, "Ann is told anyway")!;
            Check.Equal(tick, at.Tick);
            Check.True(Has(rig.HostLog, "waited"), "the log says the host went on");
            a.Pan = null;
            a.SendPanReady();   // she finally loaded
            Check.Equal(tick, TakePan(rig, a, "Ann is told the old tick")!.Tick, "a straggler gets the tick that has passed");
        }

        [Test]
        public static void PanHold_AFriendWhoCannotLoad_IsNotWaitedFor()
        {
            using var rig = new Rig();
            var a = PanLevel(rig, "Ann");
            rig.Host.BeginPanHold();
            a.SendLoaded(false, "not at the main menu", Array.Empty<int>());
            rig.Pump(() => rig.Host.PanReleased, "released without waiting ten seconds");
        }

        [Test]
        public static void PanHold_AFriendWhoLeaves_IsNotWaitedFor()
        {
            using var rig = new Rig();
            var a = PanLevel(rig, "Ann");
            rig.Host.BeginPanHold();
            a.Dispose();
            rig.Pump(() => rig.Host.PanReleased, "released when she is gone");
        }

        [Test]
        public static void PanHold_WithoutAGate_TheHostLetsAReadyFriendGoAtOnce_TickZero()
        {
            using var rig = new Rig();
            var a = PanLevel(rig, "Ann", hold: false);
            a.SendPanReady();
            Check.Equal(0u, TakePan(rig, a, "Ann is let go")!.Tick, "tick 0 means now");
        }

        [Test]
        public static void PanHold_NoFriends_ReleasesAtOnce()
        {
            using var rig = new Rig();
            rig.Host.BeginLevel(Enter(rig));
            rig.Host.BeginPanHold();
            Check.True(rig.Host.PanReleased, "alone: nothing to wait for");
        }

        [Test]
        public static void PanHold_ReadyForAnotherLevel_IsIgnored_AndANewLevelStartsAFreshGate()
        {
            using var rig = new Rig();
            var a = PanLevel(rig, "Ann");
            rig.Host.BeginPanHold();
            a.SendPanReady();
            rig.Pump(() => rig.Host.PanReleased, "first level released");
            rig.Host.EndLevel(LevelEndReason.Left);
            Check.True(!rig.Host.PanReleased && !rig.Host.PanWaiting, "no gate outside a level");
            rig.Host.BeginLevel(seq => Enter(rig)(seq) with { PanHold = true });
            rig.Pump(() => a.Level.Seq == rig.Host.LevelSeq && a.Level.Enter != null, "second level");
            Check.True(a.Pan == null, "the old tick is gone for the new level");
            rig.Host.BeginPanHold();
            Check.True(rig.Host.PanWaiting, "a fresh gate");
            a.SendPanReady();
            rig.Pump(() => rig.Host.PanReleased, "second release");
        }
    }
}

namespace FusionMP.Core.Tests
{
    /// <summary>Review fixes of the opening pan (2026-12-10).</summary>
    public static partial class SessionTests
    {
        static LevelFlags PanFlags(bool canSelect, bool convey = false, bool noPickTag = false)
        {
            var tags = new System.Collections.Generic.Dictionary<string, bool>();
            foreach (var t in LevelEligibility.BlockingTags) tags[t] = false;
            if (convey) { tags["isConvey"] = true; tags["disableSelectCard"] = true; }
            if (noPickTag) tags["disableSelectCard"] = true;
            return new LevelFlags(0, canSelect, false, false, tags);
        }

        [Test]
        public static void PanTick_FarInTheFuture_IsRejected()
        {
            Check.True(!EndingTiming.PanTickBad(1000, 0), "tick 0 is fine");
            Check.True(!EndingTiming.PanTickBad(1000, 1300), "the normal lead");
            Check.True(!EndingTiming.PanTickBad(1000, 3000), "2 s ahead is allowed");
            Check.True(EndingTiming.PanTickBad(1000, 3001), "more than 2 s ahead");
            Check.True(EndingTiming.PanTickBad(1000, 400000), "far ahead");
            Check.True(!EndingTiming.PanTickBad(5000, 1000), "past ticks are not bad: they release at once");
            Check.True(EndingTiming.PanTickBad((double)uint.MaxValue - 100, 5000), "far ahead over the wrap");
            Check.True(!EndingTiming.PanTickBad((double)uint.MaxValue - 100, 100), "near ahead over the wrap");
        }

        [Test]
        public static void PanHold_DuplicateLevelEnterWithTheSameSeq_KeepsTheReceivedPanAt()
        {
            var pan = new PanAt(7, 1300);
            Check.True(ReferenceEquals(pan, JoinSession.PanAfterEnter(pan, 7)), "a replay of the same level keeps it");
            Check.True(JoinSession.PanAfterEnter(pan, 8) == null, "a new level forgets it");
            Check.True(JoinSession.PanAfterEnter(null, 8) == null, "nothing stays nothing");
        }

        [Test]
        public static void EarlyRead_Rules()
        {
            Check.Equal(EarlyReading.Go, LevelEligibility.EarlyRead(PanFlags(true), 14, false), "card level with slots");
            Check.Equal(EarlyReading.Wait, LevelEligibility.EarlyRead(PanFlags(true), 0, false), "card level, slots not there yet");
            Check.Equal(EarlyReading.Go, LevelEligibility.EarlyRead(PanFlags(false, convey: true), 0, false), "conveyor needs no slots");
            Check.Equal(EarlyReading.Release, LevelEligibility.EarlyRead(PanFlags(false), 0, false), "not a card level, not a known no-pick level: old flow");
            Check.Equal(EarlyReading.Go, LevelEligibility.EarlyRead(PanFlags(false), 0, true), "proven level");
        }

        [Test]
        public static void EarlyLook_AgreesOnlyWhenTheSameDecisionComesOut()
        {
            var card = PanFlags(true);
            Check.True(LevelEligibility.EarlyLookAgrees(card, PanFlags(true)), "same");
            Check.True(!LevelEligibility.EarlyLookAgrees(card, PanFlags(true, noPickTag: true)), "a tag set later makes it blocking");
            var convey = PanFlags(false, convey: true);
            Check.True(LevelEligibility.EarlyLookAgrees(convey, PanFlags(false, convey: true)), "same belt");
            Check.True(!LevelEligibility.EarlyLookAgrees(convey, PanFlags(true)), "belt became a card level");
        }
    }
}

namespace FusionMP.Core.Tests
{
    /// <summary>The second sync point of the opening pan (2026-12-10, protocol 22): the camera's own first move.</summary>
    public static partial class SessionTests
    {
        [Test]
        public static void PanMove_Message_RoundTrips_AndIsNumber46()
        {
            Check.Equal((ushort)46, (ushort)MsgType.PanMove);
            var m = (PanMove)EndTrip(new PanMove(9, 123456));
            Check.Equal(9u, m.LevelSeq); Check.Equal(123456u, m.Tick); Check.Equal(MsgType.PanMove, m.Type);
        }

        [Test]
        public static void PanMove_Hostile_Truncated_Trailing()
        {
            EndRaw(MsgType.PanMove, w => { w.Write(1u); }, "PanMove");
            EndRaw(MsgType.PanMove, w => { }, "PanMove");
            EndRaw(MsgType.PanMove, w => { w.Write(1u); w.Write(2u); w.Write((byte)3); }, "PanMove");
        }

        [Test]
        public static void PanMoveTick_IsNowPlus350_AndWraps()
        {
            Check.Equal(350, EndingTiming.PanMoveLeadMs);
            Check.Equal(1350u, EndingTiming.PanMoveTick(1000));
            Check.Equal(349u, EndingTiming.PanMoveTick((double)uint.MaxValue - 0), "wraps over 32 bits");
        }

        [Test]
        public static void PanMoveVerdict_Rules()
        {
            Check.Equal(PanMoveVerdict.Wait, EndingTiming.PanMoveCheck(false, true, 1000, 0, 100), "no PanMove yet, not waited long");
            Check.Equal(PanMoveVerdict.GoTimeout, EndingTiming.PanMoveCheck(false, true, 1000, 0, 1500), "no PanMove after 1.5 s");
            Check.Equal(PanMoveVerdict.Wait, EndingTiming.PanMoveCheck(false, true, 1000, 0, 1499), "just under");
            Check.Equal(PanMoveVerdict.Wait, EndingTiming.PanMoveCheck(true, true, 1000, 1350, 100), "tick ahead: wait");
            Check.Equal(PanMoveVerdict.Go, EndingTiming.PanMoveCheck(true, true, 1350, 1350, 100), "at the tick");
            Check.Equal(PanMoveVerdict.Go, EndingTiming.PanMoveCheck(true, true, 2000, 1350, 0), "tick passed: at once");
            Check.Equal(PanMoveVerdict.Go, EndingTiming.PanMoveCheck(true, true, 1000, 0, 0), "tick 0 is now");
            Check.Equal(PanMoveVerdict.GoBadTick, EndingTiming.PanMoveCheck(true, true, 1000, 3001, 0), "more than 2 s ahead is not trusted");
            Check.Equal(PanMoveVerdict.GoTimeout, EndingTiming.PanMoveCheck(true, true, 1000, 1350, 1500), "the wait is capped even with a tick");
            Check.Equal(PanMoveVerdict.GoNoClock, EndingTiming.PanMoveCheck(true, false, 1000, 1350, 0), "no clock estimate: go");
            Check.Equal(PanMoveVerdict.Wait, EndingTiming.PanMoveCheck(false, false, 1000, 0, 10), "no clock but also no tick: the timeout decides");
        }

        [Test]
        public static void PanMove_HostSendsOnceAfterTheRelease_AndFriendGetsTheTick()
        {
            using var rig = new Rig();
            var a = PanLevel(rig, "Ann");
            rig.Host.BeginPanHold();
            Check.Equal(0u, rig.Host.SendPanMove(), "nothing before the gate released: no second sync");
            a.SendPanReady();
            rig.Pump(() => rig.Host.PanReleased, "released");
            rig.Advance(500);
            uint tick = rig.Host.SendPanMove();
            Check.Equal((uint)rig.Clock() + (uint)EndingTiming.PanMoveLeadMs, tick, "now plus 350 ms");
            rig.Pump(() => a.Move != null, "Ann gets PanMove");
            Check.Equal(tick, a.Move!.Tick); Check.Equal(rig.Host.LevelSeq, a.Move.LevelSeq);
            Check.Equal(0u, rig.Host.SendPanMove(), "only once per level");
        }

        [Test]
        public static void PanMove_NotHeldOrAlone_SendsNothing()
        {
            using var rig = new Rig();
            rig.Host.BeginLevel(Enter(rig));
            rig.Host.BeginPanHold();
            Check.Equal(0u, rig.Host.SendPanMove(), "alone");
            using var rig2 = new Rig();
            var a = PanLevel(rig2, "Ann", hold: false);
            Check.Equal(0u, rig2.Host.SendPanMove(), "the level was not held");
            Check.True(a.Move == null, "nothing arrived");
        }

        [Test]
        public static void PanMove_AStragglerWhoReportsReadyLate_GetsThePanMoveToo()
        {
            using var rig = new Rig();
            var a = PanLevel(rig, "Ann");
            rig.Host.BeginPanHold();
            for (int s = 0; s < 11; s++) { rig.Advance(1000); rig.Tick(); System.Threading.Thread.Sleep(5); }
            rig.Pump(() => rig.Host.PanReleased, "released by the timeout");
            uint tick = rig.Host.SendPanMove();
            rig.Pump(() => a.Move != null, "Ann is told");
            a.Move = null;
            a.SendPanReady();
            rig.Pump(() => a.Move != null, "the straggler is told the PanMove tick as well");
            Check.Equal(tick, a.Move!.Tick);
        }

        [Test]
        public static void PanMove_StaleSeq_IsIgnored_AndANewLevelForgetsIt()
        {
            var mv = new PanMove(7, 1300);
            Check.True(ReferenceEquals(mv, JoinSession.MoveAfterEnter(mv, 7)), "a replay of the same level keeps it");
            Check.True(JoinSession.MoveAfterEnter(mv, 8) == null, "a new level forgets it");
            using var rig = new Rig();
            var a = PanLevel(rig, "Ann");
            rig.Host.BeginPanHold();
            a.SendPanReady();
            rig.Pump(() => rig.Host.PanReleased, "released");
            rig.Host.SendPanMove();
            rig.Pump(() => a.Move != null, "got it");
            rig.Host.EndLevel(LevelEndReason.Left);
            rig.Host.BeginLevel(seq => Enter(rig)(seq) with { PanHold = true });
            rig.Pump(() => a.Level.Seq == rig.Host.LevelSeq && a.Level.Enter != null, "second level");
            Check.True(a.Move == null, "the old PanMove is gone for the new level");
        }
    }
}
