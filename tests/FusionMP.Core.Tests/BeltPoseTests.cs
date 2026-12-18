using System;
using System.IO;
using System.Linq;
using FusionMP.Core.Net;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    /// <summary>The belt's exact pose (audit gaps 1 and 16, 2026-12-09): the host's card positions, slots and holders on the wire,
    /// and the guest's timeline that shows them on the same delayed clock as the entities.</summary>
    public static class BeltPoseTests
    {
        static IMessage RoundTrip(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));
        static BeltPose Pose(uint tick, float scroll, float speed, params BeltPoseCard[] cards) => new BeltPose(3, tick, scroll, speed, cards);
        static BeltPoseCard C(uint id, float x, byte slot, bool held = false, byte holder = 0) => new BeltPoseCard(id, x, slot, held, holder);
        static void Near(double want, double got, string what, double tol = 1e-3) => Check.True(Math.Abs(want - got) <= tol, $"{what}: want {want}, got {got}");

        [Test]
        public static void BeltPose_RoundTrip_AndType()
        {
            var m = Pose(1000, -12.5f, -3f, C(1, -230f, 0), C(7, 61.25f, 1, true, 2), C(9, 290f, 2));
            var back = (BeltPose)RoundTrip(m);
            Check.Equal(3u, back.LevelSeq); Check.Equal(1000u, back.HostTick);
            Check.Equal(-12.5f, back.Scroll); Check.Equal(-3f, back.ScrollSpeed);
            Check.True(back.Cards.SequenceEqual(m.Cards), "cards");
            Check.Equal((ushort)39, (ushort)MsgType.BeltPose);
            Check.Equal((ushort)27, Protocol.Version, "protocol 21 (20 before the opening pan) (19 before the end screens): special belt cards (kind and look in the pose) came after the animation messages");
        }

        [Test]
        public static void BeltPose_GoldenBytes()
        {
            var m = new BeltPose(7, 1000, 1.5f, -2f, new[] { C(5, 2f, 3, true, 4) });
            string hex = BitConverter.ToString(MessageCodec.ToPayload(m)).Replace("-", "");
            // seq, tick, scroll 1.5, speed -2, count 1, id 5, x 2.0, slot 3, flags held|holder 4
            Check.Equal("07000000" + "E8030000" + "0000C03F" + "000000C0" + "0100" + "05000000" + "00000040" + "03" + "84", hex);
        }

        static byte[] Raw(Action<BinaryWriter> f) { var ms = new MemoryStream(); using (var w = new BinaryWriter(ms)) f(w); return ms.ToArray(); }
        static void Rejects(byte[] payload, string what)
        {
            try { MessageCodec.Decode(new Frame(MsgType.BeltPose, 1, 2, payload)); }
            catch (FrameException) { return; }
            throw new CheckFailedException("accepted " + what);
        }
        static byte[] One(uint seq, float scroll, float speed, uint id, float x, byte slot, byte flags, int n = 1) => Raw(w =>
        {
            w.Write(seq); w.Write(1u); w.Write(scroll); w.Write(speed); w.Write((ushort)n);
            for (int i = 0; i < n; i++) { w.Write(id + (uint)i); w.Write(x); w.Write(slot); w.Write(flags); }
        });

        [Test]
        public static void BeltPose_HostileValues_Refused()
        {
            Rejects(One(1, float.NaN, 0, 1, 0, 0, 0), "NaN scroll");
            Rejects(One(1, 0, float.PositiveInfinity, 1, 0, 0, 0), "infinite speed");
            Rejects(One(1, 1e9f, 0, 1, 0, 0, 0), "huge scroll");
            Rejects(One(1, 0, 1e6f, 1, 0, 0, 0), "huge speed");
            Rejects(One(1, 0, 0, 1, float.NaN, 0, 0), "NaN x");
            Rejects(One(1, 0, 0, 1, 1e7f, 0, 0), "huge x");
            Rejects(One(1, 0, 0, 1, 0, 200, 0), "slot out of range");
            Rejects(One(1, 0, 0, 1, 0, 0, 0x05), "holder without the held bit");
            Rejects(One(1, 0, 0, 1, 0, 0, 0, n: BeltDeal.Cap + 1), "too many cards");
            Rejects(Raw(w => { w.Write(1u); w.Write(1u); w.Write(0f); w.Write(0f); w.Write((ushort)2); for (int i = 0; i < 2; i++) { w.Write(5u); w.Write(0f); w.Write((byte)i); w.Write((byte)0); } }), "the same card twice");
            Rejects(One(1, 0, 0, 1, 0, 0, 0).Take(10).ToArray(), "truncated");
            var ok = One(1, 0, 0, 1, 0, 0, 0);
            Rejects(ok.Concat(new byte[] { 0 }).ToArray(), "trailing bytes");
        }

        [Test]
        public static void BeltPose_WriterRefusesWhatReaderRefuses()
        {
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(Pose(1, 0, 0, C(1, 0, 0, true, 200))));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(Pose(1, 0, 0, Enumerable.Range(0, BeltDeal.Cap + 1).Select(i => C((uint)i + 1, 0, (byte)i)).ToArray())));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(Pose(1, 0, 0, C(1, float.NaN, 0))));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(Pose(1, 0, 0, C(1, float.PositiveInfinity, 0))));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(Pose(1, 0, 0, C(1, BeltPose.MaxX + 1f, 0))));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(Pose(1, float.NaN, 0)));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(Pose(1, BeltPose.MaxScroll * 2f, 0)));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(Pose(1, 0, float.NegativeInfinity)));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(Pose(1, 0, BeltPose.MaxSpeed * 2f)));
            // Whatever the writer takes, the reader takes (the limits themselves are fine).
            RoundTrip(Pose(1, BeltPose.MaxScroll, -BeltPose.MaxSpeed, C(1, -BeltPose.MaxX, BeltPose.MaxSlot)));
        }

        [Test]
        public static void BeltPose_Ok_MatchesTheReaderLimits()
        {
            Check.True(BeltPose.Ok(0f, 10f) && BeltPose.Ok(-10f, 10f), "in range");
            Check.True(!BeltPose.Ok(float.NaN, 10f) && !BeltPose.Ok(float.NegativeInfinity, 10f) && !BeltPose.Ok(10.5f, 10f), "out");
        }

        [Test]
        public static void Cursor_CarriesTheHeldBeltCard()
        {
            var m = new Cursors(3, new[] { new CursorPos(2, 1f, 2f, CursorItem.Plant, 1179, 4, 77u), new CursorPos(3, 0f, 0f, CursorItem.None, 0) });
            var back = (Cursors)RoundTrip(m);
            Check.Equal(77u, back.All[0].Card); Check.Equal(0u, back.All[1].Card);
            Check.True(back.All[0] == m.All[0], "the rest of the cursor is unchanged");
        }

        // ------------------------------------------------------------ timeline

        [Test]
        public static void Timeline_CardX_InterpolatedOnTheDelayedClock()
        {
            var t = new BeltTimeline();
            t.Take(Pose(1000, 0, 0, C(1, 100f, 0)));
            t.Take(Pose(1050, 0, 0, C(1, 90f, 0)));
            t.Take(Pose(1100, 0, 0, C(1, 80f, 0)));
            Near(95, t.X(1, 1125)!.Value, "between the first two samples (display 1025)");
            Near(85, t.X(1, 1175)!.Value, "between the last two (display 1075)");
            Near(80, t.X(1, 1900)!.Value, "past the newest: holds");
        }

        [Test]
        public static void Timeline_StalePose_Ignored()
        {
            var t = new BeltTimeline();
            Check.True(t.Take(Pose(1000, 0, 0, C(1, 10f, 0))), "first");
            Check.True(!t.Take(Pose(1000, 0, 0, C(1, 99f, 0))), "same tick");
            Check.True(!t.Take(Pose(900, 0, 0, C(1, 99f, 0))), "older tick");
            Near(10, t.X(1, 5000)!.Value, "x");
        }

        [Test]
        public static void Timeline_CardsAppearAndGoOnTheDelayedClock()
        {
            var t = new BeltTimeline();
            t.Take(Pose(1000, 0, 0, C(1, 0f, 0)));
            t.Take(Pose(1050, 0, 0, C(1, 0f, 0), C(2, 300f, 1)));
            t.Take(Pose(1100, 0, 0, C(2, 290f, 0)));   // card 1 used
            Check.True(t.Visible(2, 1100) == false, "card 2 first seen in the 1050 pose: not yet at display 1000");
            Check.True(t.Visible(2, 1150) == true, "at display 1050");
            Check.True(t.Visible(1, 1150) == true, "card 1 still there at display 1050");
            Check.True(t.Visible(1, 1200) == false, "card 1 gone at display 1100");
            Check.True(t.Visible(99, 1200) == null, "never in a pose: unknown");
        }

        [Test]
        public static void Timeline_Forbid_HidesAUsedCardAtOnce()
        {
            var t = new BeltTimeline();
            t.Take(Pose(1000, 0, 0, C(1, 0f, 0)));
            Check.True(t.Visible(1, 1200) == true, "shown");
            t.Forbid(1);
            Check.True(t.Visible(1, 1200) == false, "used here: gone before the host's pose says so");
            Check.True(t.Visible(1, 100) == false, "and not back");
            t.Clear();
            Check.True(t.Visible(1, 1200) == null, "cleared");
        }

        [Test]
        public static void Timeline_Order_FollowsTheHostSlots_UnknownLast()
        {
            var t = new BeltTimeline();
            t.Take(Pose(1000, 0, 0, C(5, 0f, 2), C(3, 0f, 0), C(4, 0f, 1)));
            Check.Equal("3,4,5,9,8", string.Join(",", t.Sorted(new uint[] { 9, 5, 8, 3, 4 })));
        }

        [Test]
        public static void Timeline_Held_ShowsTheHolder()
        {
            var t = new BeltTimeline();
            t.Take(Pose(1000, 0, 0, C(1, 0f, 0), C(2, 40f, 1, true, 3)));
            Check.True(t.HolderOf(1) == null, "free");
            Check.Equal((byte)3, t.HolderOf(2)!.Value);
            t.Take(Pose(1050, 0, 0, C(1, 0f, 0), C(2, 40f, 1)));
            Check.True(t.HolderOf(2) == null, "put back");
        }

        [Test]
        public static void Timeline_Scroll_InterpolatesAndRunsOnWithSpeed()
        {
            var t = new BeltTimeline();
            t.Take(Pose(1000, 100f, -10f));
            t.Take(Pose(1100, 99f, -10f));
            Near(99.5, t.Scroll(1150)!.Value, "between (display 1050)");
            Near(99 - 10 * 0.3, t.Scroll(1500)!.Value, "past the newest: the belt keeps running (display 1400)");
            Check.True(new BeltTimeline().Scroll(0) == null, "none yet");
        }

        // ------------------------------------------------------------ scroll tracking

        [Test]
        public static void Scroll_Cumulative_SurvivesTheBeltsWrap()
        {
            var s = new BeltScrollTracker();
            Near(-40, s.Update(-40f, 100f), "first");
            Near(-48, s.Update(-48f, 100f), "moves left");
            // the leftmost segment wrapped: it reads 100 further right now, the belt itself moved 2 more
            Near(-50, s.Update(50f, 100f), "wrap");
            Near(-51, s.Update(49f, 100f), "keeps going");
        }

        [Test]
        public static void Scroll_Shift_IsTheShortWay()
        {
            Near(2, BeltScrollTracker.Shift(52f, 50f, 100f), "plain");
            Near(0, BeltScrollTracker.Shift(-50f, 50f, 100f), "same place one period apart");
            Near(-2, BeltScrollTracker.Shift(148f, 150f, 100f), "plain back");
            Near(10, BeltScrollTracker.Shift(-90f, -100f, 100f), "plain 10 right");
            Near(-40, BeltScrollTracker.Shift(60f, 100f, 100f), "wraps to the shorter way (+60 is -40 mod 100)", 1e-3);
            Near(0, BeltScrollTracker.Shift(5f, 4f, 0f), "no period: no shift");
            Near(0, BeltScrollTracker.Shift(float.NaN, 4f, 100f), "NaN: no shift");
        }

        [Test]
        public static void Scroll_NewLevel_StartsNearZero_AndTheTotalStaysBounded()
        {
            var old = new BeltScrollTracker();
            old.Update(-40f, 100f);
            float ox = -40f;
            for (int i = 0; i < 20000; i++) { ox -= 0.6f; if (ox < -100f) ox += 100f; old.Update(ox, 100f); }   // a long level
            var fresh = new BeltScrollTracker();
            Near(-40, fresh.Update(-40f, 100f), "a new level starts at the surface's own x, not at the old total");
            // Steady travel left for a very long time: the total never reaches the wire limit and still equals x modulo the period.
            var t = new BeltScrollTracker();
            float x = 0f, total = 0f;
            for (int i = 0; i < 2_000_000; i++)
            {
                x -= 0.6f; if (x < -100f) x += 100f;   // the game's wrap
                total = t.Update(x, 100f);
                if (!BeltPose.Ok(total, BeltPose.MaxScroll)) throw new CheckFailedException("total passed the wire limit at step " + i + ": " + total);
            }
            Near(0, BeltScrollTracker.Shift(total, x, 100f), "still agrees with the surface modulo the period", 0.05);
        }

        [Test]
        public static void Timeline_ScrollRebase_DoesNotSweepTheSurface()
        {
            var t = new BeltTimeline();
            t.Take(Pose(1000, -499990f, -10f));
            t.Take(Pose(1100, 50f, -10f));   // the host's total was rebased by whole periods
            Near(50, t.Scroll(1200)!.Value, "display 1100: the newest value, not a sweep through the middle");
            Near(50, t.Scroll(1150)!.Value, "display 1050: still not interpolated across the rebase");
        }

        // ------------------------------------------------------------ when the host sends

        [Test]
        public static void Sender_20HzWhileMoving_OnChangeOtherwise_HeartbeatWhenStill()
        {
            var s = new BeltPoseSender();
            var a = new[] { C(1, 100f, 0) };
            Check.True(s.Due(0, a, 0f), "the first pose goes");
            Check.True(!s.Due(10, a, 0f), "nothing changed");
            var moved = new[] { C(1, 99.5f, 0) };
            Check.True(!s.Due(20, moved, 0f), "moving, but 50 ms not up");
            Check.True(s.Due(50, moved, 0f), "moving: every 50 ms");
            Check.True(!s.Due(60, moved, 0f), "at rest now: nothing");
            var taken = new[] { C(1, 99.5f, 0, true, 2) };
            Check.True(s.Due(61, taken, 0f), "held by someone: at once");
            Check.True(s.Due(62, new BeltPoseCard[0], 0f), "card gone: at once");
            Check.True(s.Due(63, new[] { C(2, 290f, 0) }, 0f), "new card: at once");
            Check.True(!s.Due(500, new[] { C(2, 290f, 0) }, 0f), "still");
            Check.True(s.Due(1100, new[] { C(2, 290f, 0) }, 0f), "heartbeat after a second");
            Check.True(s.Due(1101, new[] { C(2, 290f, 0) }, -5f), "the belt's speed changed (paused or started): at once");
        }
    }
}
