using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FusionMP.Core.Net;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    /// <summary>Special cards on a conveyor belt (Element levels, 2026-12-10): the host's belt numbers them and sends what they are,
    /// a friend draws them from the pose and asks the host to use one, the host uses each once. Their click changes the plants on
    /// the belt, so the host's cards keep their plant in the deal.</summary>
    public static class BeltSpecialTests
    {
        static IMessage RoundTrip(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));
        static BeltPose Pose(uint tick, params BeltPoseCard[] cards) => new BeltPose(3, tick, 0f, 0f, cards);
        static BeltPoseCard Plant(uint id, float x, byte slot) => new BeltPoseCard(id, x, slot);
        static BeltPoseCard Special(uint id, float x, byte slot, byte kind = 10, float y = 0.5f, float sx = 0.9f, float sy = 1f, float sz = 1f) => new BeltPoseCard(id, x, slot, false, 0, kind, y, sx, sy, sz);
        static byte[] Raw(Action<BinaryWriter> f) { var ms = new MemoryStream(); using (var w = new BinaryWriter(ms)) f(w); return ms.ToArray(); }
        static void Rejects(byte[] payload, string what)
        {
            try { MessageCodec.Decode(new Frame(MsgType.BeltPose, 1, 2, payload)); }
            catch (FrameException) { return; }
            throw new CheckFailedException("accepted " + what);
        }
        static byte[] OneSpecial(byte slotByte, byte flags, byte kind, float y, float sx, float sy, float sz, float x = 1f) => Raw(w =>
        {
            w.Write(1u); w.Write(1u); w.Write(0f); w.Write(0f); w.Write((ushort)1);
            w.Write(5u); w.Write(x); w.Write(slotByte); w.Write(flags); w.Write(kind); w.Write(y); w.Write(sx); w.Write(sy); w.Write(sz);
        });

        // ------------------------------------------------------------ the pose says what a special card is

        [Test]
        public static void Pose_SpecialCard_RoundTripsWithItsKindAndLook()
        {
            var m = Pose(1000, Plant(1, -230f, 0), Special(2, 61.25f, 1, 11, 2f, 0.8f, 1.1f, 1.2f), Plant(3, 290f, 2));
            var back = (BeltPose)RoundTrip(m);
            Check.True(back.Cards.SequenceEqual(m.Cards), "cards, with the special's kind, y and scale");
            Check.Equal((byte)11, back.Cards[1].Kind); Check.Equal(2f, back.Cards[1].Y); Check.Equal(0.8f, back.Cards[1].Sx);
            Check.Equal((byte)0, back.Cards[0].Kind);
        }

        [Test]
        public static void Pose_SpecialCard_GoldenBytes_AndPlantCardsKeepTheirBytes()
        {
            string hex = BitConverter.ToString(MessageCodec.ToPayload(Pose(1000, Plant(5, 2f, 3), Special(6, 4f, 4, 12, 1f, 0.5f, 2f, 3f)))).Replace("-", "");
            // seq 3, tick 1000, scroll 0, speed 0, count 2; plant: id 5, x 2.0, slot 3, flags 0 (10 bytes as before);
            // special: id 6, x 4.0, slot 4 | 0x20 (special), flags 0, kind 12, y 1.0, scale 0.5 2.0 3.0
            Check.Equal("03000000" + "E8030000" + "00000000" + "00000000" + "0200"
                + "05000000" + "00000040" + "03" + "00"
                + "06000000" + "00008040" + "24" + "00" + "0C" + "0000803F" + "0000003F" + "00000040" + "00004040", hex);
        }

        [Test]
        public static void Pose_SpecialCard_HostileValues_Refused()
        {
            var good = OneSpecial(0x20 | 1, 0, 10, 0.5f, 1f, 1f, 1f);
            Check.Equal(1, ((BeltPose)MessageCodec.Decode(new Frame(MsgType.BeltPose, 1, 2, good))).Cards.Length);
            Rejects(OneSpecial(0x20 | 1, 0, 0, 0.5f, 1f, 1f, 1f), "a special marked card with kind 0");
            Rejects(OneSpecial(0x20 | 1, 0, 20, 0.5f, 1f, 1f, 1f), "a kind past the game's last card type");
            Rejects(OneSpecial(0x20 | 1, 0, 10, float.NaN, 1f, 1f, 1f), "NaN y");
            Rejects(OneSpecial(0x20 | 1, 0, 10, 1e7f, 1f, 1f, 1f), "huge y");
            Rejects(OneSpecial(0x20 | 1, 0, 10, 0f, float.PositiveInfinity, 1f, 1f), "infinite scale");
            Rejects(OneSpecial(0x20 | 1, 0, 10, 0f, 1f, float.NaN, 1f), "NaN scale");
            Rejects(OneSpecial(0x20 | 1, 0, 10, 0f, 1f, 1f, 1e6f), "huge scale");
            Rejects(OneSpecial(0x20 | 1, 0x81, 10, 0f, 1f, 1f, 1f), "a special that is held");
            Rejects(OneSpecial(0x40 | 1, 0, 10, 0f, 1f, 1f, 1f), "an unknown slot bit");
            Rejects(OneSpecial(0x80 | 1, 0, 10, 0f, 1f, 1f, 1f), "an unknown slot bit (high)");
            Rejects(good.Take(good.Length - 3).ToArray(), "a truncated special");
            Rejects(Raw(w => { w.Write(1u); w.Write(1u); w.Write(0f); w.Write(0f); w.Write((ushort)1); w.Write(5u); w.Write(1f); w.Write((byte)1); w.Write((byte)0); w.Write((byte)10); }), "a plain card with a trailing kind");
        }

        [Test]
        public static void Pose_SpecialCard_WriterRefusesWhatReaderRefuses()
        {
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(Pose(1, Special(1, 0f, 0, 20))));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(Pose(1, Special(1, 0f, 0, 10, float.NaN))));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(Pose(1, Special(1, 0f, 0, 10, 0f, float.NaN))));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(Pose(1, Special(1, 0f, 0, 10, 0f, 1f, 1f, BeltPose.MaxScale * 2f))));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(Pose(1, new BeltPoseCard(1, 0f, 0, true, 2, 10, 0f, 1f, 1f, 1f))));   // a special is never held
            RoundTrip(Pose(1, Special(1, -BeltPose.MaxX, BeltPose.MaxSlot, (byte)BeltPose.MaxKind, BeltPose.MaxX, BeltPose.MaxScale, -BeltPose.MaxScale, 0f)));   // the limits themselves are fine
        }

        // ------------------------------------------------------------ a friend's timeline lists the specials

        [Test]
        public static void Timeline_Specials_AreListedWhileOnTheHostsBelt_WithTheirLook()
        {
            var t = new BeltTimeline();
            t.Take(Pose(1000, Plant(1, 0f, 0)));
            t.Take(Pose(1050, Plant(1, 0f, 0), Special(2, 300f, 1, 13, 0.25f, 0.9f)));
            t.Take(Pose(1100, Plant(1, 0f, 0), Special(2, 290f, 1, 13, 0.25f, 0.9f)));
            Check.Equal(0, t.Specials(1100).Count, "first seen in the 1050 pose: not there at display 1000");
            var now = t.Specials(1160);
            Check.Equal(1, now.Count);
            Check.True(now[0].Id == 2 && now[0].Kind == 13 && now[0].Y == 0.25f && now[0].Sx == 0.9f, "its kind and look");
            Check.Equal(290f, now[0].X, "the newest pose's x (the lawn's delayed x comes from X())");
            t.Take(Pose(1150, Plant(1, 0f, 0)));   // used on the host
            Check.Equal(1, t.Specials(1200).Count, "still shown at display 1100");
            Check.Equal(0, t.Specials(1260).Count, "gone at display 1160");
        }

        [Test]
        public static void Timeline_Specials_PlantsAreNeverListed_ForbidHidesAUsedOne()
        {
            var t = new BeltTimeline();
            t.Take(Pose(1000, Plant(1, 0f, 0), Special(2, 5f, 1)));
            Check.True(t.Specials(1500).Select(c => c.Id).SequenceEqual(new uint[] { 2 }), "only the special");
            t.Forbid(2);
            Check.Equal(0, t.Specials(1500).Count, "used here: gone before the host's pose says so");
            t.Clear();
            Check.Equal(0, t.Specials(1500).Count, "cleared");
        }

        // ------------------------------------------------------------ the host's registry of its special cards

        [Test]
        public static void Specials_TheHostsOwnClick_SpendsIt_AndAFailedFriendUse_GivesItBack()
        {
            var s = new BeltSpecials<string>();
            s.Add("a", 7, 10);
            s.MarkSpent("a");   // the host clicked it itself: the object lives until the frame ends
            Check.True(!s.TryUse(7, 10, out _), "a friend's request in that frame is refused");
            s.MarkSpent("a");   // idempotent
            s.Add("b", 8, 12);
            Check.True(s.TryUse(8, 12, out var key) && key == "b", "a friend uses it");
            s.Restore(key, 8, 12);   // the click threw: still on the host's belt
            Check.True(s.IdOf("b") == 8 && s.KindOf("b") == 12, "listed again with its number and kind");
            Check.True(s.TryUse(8, 12, out _), "and usable again");
        }

        [Test]
        public static void Specials_AreNumberedOnce_AndUsedOnce()
        {
            var s = new BeltSpecials<string>();
            Check.True(s.Add("a", 7, 10), "new");
            Check.True(!s.Add("a", 8, 10), "the same object is not numbered twice");
            Check.Equal(7u, s.IdOf("a")); Check.Equal((byte)10, s.KindOf("a")); Check.Equal(0u, s.IdOf("zz"));
            Check.True(!s.TryUse(7, 11, out _), "another kind than it is: refused");
            Check.True(!s.TryUse(8, 10, out _), "no such number");
            Check.True(s.TryUse(7, 10, out var key) && key == "a", "used");
            Check.True(!s.TryUse(7, 10, out _), "a second use (the object lives to the end of the frame) is refused");
            Check.Equal(0, s.All.Count, "a used card is no longer on the belt for the pose");
            Check.True(!s.Add("a", 9, 10), "and the same still-living object is not numbered again");
        }

        [Test]
        public static void Specials_Known_CoversOnTheBeltAndSpent()
        {
            var s = new BeltSpecials<string>();
            Check.True(!s.Known("a"), "never seen");
            s.Add("a", 1, 10);
            Check.True(s.Known("a"), "on the belt");
            s.TryUse(1, 10, out _);
            Check.True(s.Known("a"), "used, the object still lives: not a new card");
            s.Prune(new HashSet<string>());
            Check.True(!s.Known("a"), "gone");
        }

        [Test]
        public static void Specials_Prune_ForgetsGoneObjects_UsedOrNot()
        {
            var s = new BeltSpecials<string>();
            s.Add("a", 1, 10); s.Add("b", 2, 11); s.Add("c", 3, 12);
            s.TryUse(3, 12, out _);
            s.Prune(new HashSet<string> { "b" });
            Check.True(s.All.Select(x => x.Id).SequenceEqual(new uint[] { 2 }), "only b is still there");
            Check.True(s.Add("c", 4, 12), "c is a new object now");
            s.Clear();
            Check.Equal(0, s.All.Count);
        }

        [Test]
        public static void Specials_All_InTheOrderTheyCame()
        {
            var s = new BeltSpecials<string>();
            s.Add("x", 5, 10); s.Add("y", 6, 13);
            Check.Equal("5:10:x,6:13:y", string.Join(",", s.All.Select(a => $"{a.Id}:{a.Kind}:{a.Key}")));
        }

        // ------------------------------------------------------------ plants change under a special card

        [Test]
        public static void Deal_Retype_ChangesTheCardsPlant_Shared()
        {
            var d = new BeltDeal { Shared = true }; d.Join(0);
            d.Deal(1, 5); d.Deal(2, 6);
            Check.True(d.Retype(2, 9), "changed");
            Check.True(!d.Retype(2, 9), "already that plant");
            Check.True(!d.Retype(77, 9), "no such card");
            Check.True(d.TryGet(0, 2, out int t) && t == 9, "the deal has the new plant");
            Check.True(d.TryGet(0, 1, out t) && t == 5, "the other card is as it was");
        }

        [Test]
        public static void Deal_Retype_ChangesTheCardsPlant_PerPlayer()
        {
            var d = new BeltDeal(); d.Join(0); d.Join(1);
            d.Deal(1, 5); d.Deal(2, 6);
            Check.True(d.Retype(2, 9), "changed");
            Check.True(d.TryGet(1, 2, out int t) && t == 9, "player 1's card");
        }

        [Test]
        public static void Deal_Signature_ChangesWithThePlant_NotOnlyTheNumber()
        {
            var a = BeltDeal.Signature(new[] { new BeltCard(1, 5), new BeltCard(2, 6) });
            var b = BeltDeal.Signature(new[] { new BeltCard(1, 5), new BeltCard(2, 9) });
            Check.True(a != b, "a retyped card is a different belt to send");
            Check.Equal(a, BeltDeal.Signature(new[] { new BeltCard(1, 5), new BeltCard(2, 6) }));
        }

        // ------------------------------------------------------------ a friend's click on a special card

        [Test]
        public static void Pending_Special_OnePerCard_ClearedByTheReply()
        {
            var p = new FriendPending();
            var q = p.Special(4, 12, 11, 1000);
            Check.True(q != null && q.Kind == ActionKind.Special && q.EntityId == 12 && q.PlantType == 11 && q.LevelSeq == 4, "the request names the card and its kind");
            Check.True(p.Special(4, 12, 11, 1001) == null, "the same card while the host has not answered: no second request");
            Check.True(p.Special(4, 13, 11, 1001) != null, "another card");
            Check.True(p.Plant(4, 0, false, 1, 1, 1002, 12) != null, "a plant request for the same number is a different kind");
            Check.True(p.OnReply(new ActionReply(4, q!.ReqId, Reason.Refused, 12)) != null, "answered");
            Check.True(p.Special(4, 12, 11, 1100) != null, "free to click again after a refusal");
        }

        [Test]
        public static void Request_Special_OverTheWire()
        {
            var q = new FriendPending().Special(9, 31, 12, 5)!;
            var back = (ActionRequest)RoundTrip(q);
            Check.True(back.Kind == ActionKind.Special && back.EntityId == 31 && back.PlantType == 12, "over the wire");
            Check.Equal((byte)15, (byte)ActionKind.Special);
        }

        [Test]
        public static void Rules_Special_TheHostUsesTheCardOnce_AndSaysSo()
        {
            var lawn = new PlayRulesTests.FakeBoard();
            var deal = new BeltDeal { Shared = true }; deal.Join(0);
            var bank = PacketBank.Build(Array.Empty<Core.Level.Pick>(), Array.Empty<int>(), new HashSet<int>(), (_, _) => (0, 1f, 1));
            ActionRequest Req(uint id, int kind) => new ActionRequest(1, 1, ActionKind.Special, kind, false, 0, 0, id);
            var ok = PlayRules.Handle(bank, lawn, Req(12, 11), 2, deal);
            Check.Equal(Reason.Ok, ok.Reason); Check.Equal(12u, ok.EntityId);
            Check.Equal("special 12:11:2", string.Join(";", lawn.Commands));
            lawn.SpecialAnswer = Reason.Refused;
            Check.Equal(Reason.Refused, PlayRules.Handle(bank, lawn, Req(12, 11), 2, deal).Reason);
            Check.Equal(Reason.Refused, PlayRules.Handle(bank, lawn, Req(0, 11), 2, deal).Reason);
            Check.Equal(Reason.Refused, PlayRules.Handle(bank, lawn, Req(BeltDeal.FirstDropId + 1, 11), 2, deal).Reason);
            Check.Equal(Reason.Refused, PlayRules.Handle(bank, lawn, Req(12, 0), 2, deal).Reason);
            Check.Equal(Reason.Refused, PlayRules.Handle(bank, lawn, Req(12, 200), 2, deal).Reason);
            Check.Equal(2, lawn.Commands.Count, "the refused ones never reached the lawn");
            Check.Equal(Reason.Unsupported, PlayRules.Handle(bank, lawn, Req(12, 11), 2, null).Reason, "no belt on this level");
        }
    }
}
