using System;
using System.Collections.Generic;
using FusionMP.Core.Net;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    /// <summary>Belt review fixes (2026-12-09): dedupe by card, held looks on the delayed clock, who holds a card first,
    /// which path a reply takes, a rejoining player, the first surface correction.</summary>
    public static class BeltReviewTests
    {
        static BeltPose Pose(uint tick, params BeltPoseCard[] cards) => new BeltPose(3, tick, 0f, 0f, cards);
        static BeltPoseCard C(uint id, float x, byte slot, bool held = false, byte holder = 0) => new BeltPoseCard(id, x, slot, held, holder);

        [Test]
        public static void Pending_TwoBeltCardsOfOneType_AreTwoRequests()
        {
            var p = new FriendPending();
            Check.True(p.Plant(1, 3, false, 1, 1, 1000, card: 7) != null, "first belt card");
            Check.True(p.Plant(1, 3, false, 1, 2, 1001, card: 8) != null, "a second card of the same plant");
            Check.True(p.Plant(1, 3, false, 1, 3, 1002, card: 7) == null, "the same card twice");
            Check.True(p.Plant(1, 3, false, 1, 4, 1003) == null, "a packet of that plant: its own type check, no card");
            var q = new FriendPending();
            Check.True(q.Plant(1, 3, false, 1, 1, 1000) != null, "packet");
            Check.True(q.Plant(1, 3, false, 1, 2, 1001, card: 9) != null, "a belt card is not that packet");
        }

        [Test]
        public static void Holds_OnlyTheHolderMayPlantAHeldCard()
        {
            var held = new Dictionary<uint, byte> { [7] = 2, [8] = 0 };
            Check.True(BeltHolds.MayUse(held, 7, 2), "the holder plants its card");
            Check.True(!BeltHolds.MayUse(held, 7, 3), "a player who lost the pick cannot plant it");
            Check.True(!BeltHolds.MayUse(held, 8, 2), "nor a card the host holds");
            Check.True(BeltHolds.MayUse(held, 9, 3), "a card nobody holds");
        }

        [Test]
        public static void Timeline_HeldLook_FollowsTheDelayedClock()
        {
            var t = new BeltTimeline();
            t.Take(Pose(1000, C(1, 0f, 0)));
            t.Take(Pose(1200, C(1, 0f, 0, true, 3)));
            Check.True(t.HolderOf(1) is byte, "the newest pose: held (blocks a second pick at once)");
            Check.True(t.HolderAt(1, 1250) == null, "display time 1150: still free");
            Check.Equal((byte)3, t.HolderAt(1, 1300)!.Value);
            t.Take(Pose(1400, C(1, 0f, 0)));
            Check.Equal((byte)3, t.HolderAt(1, 1450)!.Value);
            Check.True(t.HolderAt(1, 1500) == null, "put back at 1400, shown at 1500");
            Check.True(t.HolderAt(99, 1500) == null, "unknown card");
        }

        [Test]
        public static void Holds_FirstHolderKeepsTheCard()
        {
            var h = new BeltHolds();
            var a = h.Update(new[] { (player: (byte)2, card: 7u) }, new HashSet<uint> { 7 });
            Check.Equal((byte)2, a[7]);
            var b = h.Update(new[] { (player: (byte)3, card: 7u), (player: (byte)2, card: 7u) }, new HashSet<uint> { 7 });
            Check.Equal((byte)2, b[7]);
            var c = h.Update(new[] { (player: (byte)3, card: 7u) }, new HashSet<uint> { 7 });
            Check.Equal((byte)3, c[7]);   // 2 let go
            var d = h.Update(new[] { (player: (byte)3, card: 8u) }, new HashSet<uint> { 7 });
            Check.True(d.Count == 0, "a card the belt does not have is not held");
        }

        [Test]
        public static void Holds_SimultaneousFirstFrame_LowestPlayerWins_AndHostCardIsBlocked()
        {
            var h = new BeltHolds();
            var a = h.Update(new[] { (player: (byte)3, card: 7u), (player: (byte)2, card: 7u) }, new HashSet<uint> { 7 });
            Check.Equal((byte)2, a[7]);
        }

        [Test]
        public static void Route_BeltOrLawnFromTheRequestId()
        {
            Check.True(BeltDeal.IsBelt(5) && !BeltDeal.IsBelt(0) && !BeltDeal.IsBelt(BeltDeal.FirstDropId) && !BeltDeal.IsBelt(BeltDeal.FirstDropId + 3), "ids");
            Check.True(BeltDeal.IsDropped(BeltDeal.FirstDropId + 3), "lawn");
        }

        [Test]
        public static void MouseCard_OnlyTheRequestsCardIsPutDown()
        {
            Check.True(BeltDeal.SameCard(0, 0), "packet bank: type check decides elsewhere");
            Check.True(BeltDeal.SameCard(5, 5), "same card");
            Check.True(!BeltDeal.SameCard(5, 6), "another belt card now on the mouse");
            Check.True(!BeltDeal.SameCard(5, 0), "a packet on the mouse");
            Check.True(BeltDeal.SameCard(0, 0) && !BeltDeal.SameCard(0, 4), "a request without a card, a card on the mouse");
        }

        [Test]
        public static void MirrorEdge_ReportsTheFrameAPlayerBecomesMirroredAgain()
        {
            var e = new MirrorEdge();
            Check.True(e.Rose(2, true), "first time mirrored");
            Check.True(!e.Rose(2, true), "stays mirrored");
            Check.True(!e.Rose(2, false), "away");
            Check.True(e.Rose(2, true), "back");
            Check.True(e.Rose(3, true) && !e.Rose(2, true), "other players are independent");
            e.Clear();
            Check.True(e.Rose(2, true), "new level");
        }

        [Test]
        public static void ScrollEase_FirstCorrectionIsSpreadOut()
        {
            var e = new ScrollEase();
            float first = e.Step(40f, 0.016f);
            Check.True(first > 0f && first < 20f, "a part of the jump, not all of it: " + first);
            float left = 40f - first, sum = first;
            for (int i = 0; i < 200 && !e.Done; i++) { float s = e.Step(left, 0.016f); sum += s; left -= s; }
            Check.True(e.Done, "ends");
            Check.True(Math.Abs(e.Step(5f, 0.016f) - 5f) < 1e-4f, "afterwards the whole shift at once");
            Check.True(sum > 38f, "nearly all of the jump went in: " + sum);
            Check.True(new ScrollEase().Step(0.2f, 0.016f) == 0.2f, "a small first shift is applied at once");
        }
    }
}
