using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    /// <summary>The in-level tools for friends (owner 2026-12-09: "they don't work for the guest, only the host"; "make each
    /// player have their own cooldown"): each player's own tool timers, each player's own wheelbarrow load, and the
    /// messages that carry them.</summary>
    public static class GuestToolTests
    {
        static IMessage RoundTrip(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));
        static IMessage Raw(MsgType t, string hex) => MessageCodec.Decode(new Frame(t, 1, 2, Convert.FromHexString(hex)));
        static string Hex(IMessage m) => Convert.ToHexString(MessageCodec.ToPayload(m)).ToLowerInvariant();
        static float Plus(ToolKind _, float cd) => cd + 4f;   // a frame worth 4 s of recharge

        // ---------------------------------------------------------------- each player's own tool timers

        [Test]
        public static void ToolTimer_NoneStarted_EveryToolReady()
        {
            var t = new ToolTimers();
            foreach (ToolKind k in Enum.GetValues(typeof(ToolKind))) Check.True(t.Ready(1, k), k + " ready with no timer");
            Check.True(!t.TryGet(1, ToolKind.Glove, out _, out _), "no running timer");
        }

        [Test]
        public static void ToolTimer_RunsAsTheGamesCDUpdate_ThenReady()
        {
            var t = new ToolTimers();
            t.Start(1, ToolKind.Glove, 10f, 0f);
            Check.True(!t.Ready(1, ToolKind.Glove), "recharging right after the use");
            Check.True(t.TryGet(1, ToolKind.Glove, out float cd, out float full) && cd == 0f && full == 10f, $"0 of 10 ({cd} of {full})");
            t.Tick(Plus);
            Check.True(t.TryGet(1, ToolKind.Glove, out cd, out _) && cd == 4f, "4 s on: " + cd);
            t.Tick(Plus);
            Check.True(!t.Ready(1, ToolKind.Glove), "8 of 10: still recharging");
            t.Tick(Plus);   // 12: stops at full, as CDUpdate sets CD = fullCD
            Check.True(t.Ready(1, ToolKind.Glove), "full after 12 s of 10");
            Check.True(!t.TryGet(1, ToolKind.Glove, out _, out _) && t.Count == 0, "a full timer is gone");
        }

        [Test]
        public static void ToolTimer_OnePlayersUse_LeavesOtherPlayersAndToolsReady()
        {
            var t = new ToolTimers();
            t.Start(1, ToolKind.Hammer, 60f, 0f);
            Check.True(!t.Ready(1, ToolKind.Hammer), "player 1's hammer recharges");
            Check.True(t.Ready(2, ToolKind.Hammer), "player 2's hammer is its own: ready");
            Check.True(t.Ready(1, ToolKind.Glove) && t.Ready(1, ToolKind.Wheel), "player 1's other tools ready");
            t.Start(2, ToolKind.Hammer, 60f, 30f);
            t.Tick(Plus);
            t.TryGet(1, ToolKind.Hammer, out float a, out _); t.TryGet(2, ToolKind.Hammer, out float b, out _);
            Check.True(a == 4f && b == 34f, $"each moves on by itself ({a}, {b})");
        }

        [Test]
        public static void ToolTimer_PartialStartAndNoRecharge()
        {
            var t = new ToolTimers();
            t.Start(3, ToolKind.Glove, 10f, 5f);   // the game's partial start (a Puff-shroom, a pot, a lily, a flying plant)
            Check.True(t.TryGet(3, ToolKind.Glove, out float cd, out _) && cd == 5f, "starts half charged: " + cd);
            t.Start(4, ToolKind.Glove, 10f, 10f);  // started full: no recharge
            Check.True(t.Ready(4, ToolKind.Glove) && !t.TryGet(4, ToolKind.Glove, out _, out _), "a start at full is ready");
        }

        [Test]
        public static void ToolTimer_BoardModeWithoutRecharge_FillsAtOnce()
        {
            var t = new ToolTimers();
            t.Start(1, ToolKind.Wheel, 30f, 0f);
            t.Start(1, ToolKind.Glove, 10f, 0f);
            t.Tick((_, cd) => cd + 0.1f, k => k == ToolKind.Wheel);   // as CDUpdate: CD = fullCD in that mode
            Check.True(t.Ready(1, ToolKind.Wheel), "wheelbarrow filled by the mode");
            Check.True(!t.Ready(1, ToolKind.Glove), "the glove still recharges");
        }

        [Test]
        public static void ToolTimer_AdvanceIsAskedPerTool()
        {
            var t = new ToolTimers();
            t.Start(1, ToolKind.Glove, 10f, 0f);
            t.Start(1, ToolKind.Hammer, 10f, 0f);
            t.Tick((k, cd) => cd + (k == ToolKind.Hammer ? 2f : 1f));   // the game's own extra gain differs per tool
            t.TryGet(1, ToolKind.Glove, out float g, out _); t.TryGet(1, ToolKind.Hammer, out float h, out _);
            Check.True(g == 1f && h == 2f, $"glove {g}, hammer {h}");
        }

        [Test]
        public static void ToolTimer_ForgetAndClear()
        {
            var t = new ToolTimers();
            t.Start(1, ToolKind.Glove, 10f, 0f); t.Start(2, ToolKind.Glove, 10f, 0f);
            t.Forget(1);
            Check.True(t.Ready(1, ToolKind.Glove) && !t.Ready(2, ToolKind.Glove), "only the player who left is forgotten");
            t.Clear();
            Check.True(t.Ready(2, ToolKind.Glove) && t.Count == 0, "level over: none left");
        }

        [Test]
        public static void ToolTimer_BadNumbers_Refused()
        {
            var t = new ToolTimers();
            Check.Throws<ArgumentException>(() => t.Start(1, ToolKind.Glove, float.NaN, 0f));
            Check.Throws<ArgumentException>(() => t.Start(1, ToolKind.Glove, 10f, float.PositiveInfinity));
            Check.Throws<ArgumentException>(() => t.Start(1, ToolKind.Glove, -1f, 0f));
            Check.Throws<ArgumentException>(() => t.Start(1, (ToolKind)9, 10f, 0f));
            Check.True(t.Count == 0, "nothing kept from a refused start");
        }

        // ---------------------------------------------------------------- each player's own wheelbarrow

        [Test]
        public static void WheelStore_LoadThenUnload_PerPlayer()
        {
            var s = new WheelStore<string>();
            Check.True(!s.Loaded(1) && !s.TryGet(1, out _), "empty at first");
            Check.True(s.Load(1, new WheelCarry<string>(3, 1, 5, 0, "nut")), "player 1 lifts a Wall-nut");
            Check.True(s.Loaded(1) && !s.Loaded(2), "only player 1 carries");
            Check.True(s.TryGet(1, out var c) && c.Type == 3 && c.FromRow == 1 && c.FromCol == 5 && c.Data == "nut", "what it carries");
            Check.True(!s.Load(1, new WheelCarry<string>(0, 2, 2, 0, "pea")), "a second lift while carrying is refused");
            Check.True(s.TryGet(1, out c) && c.Data == "nut", "and changes nothing");
            Check.True(s.Load(2, new WheelCarry<string>(0, 2, 2, 1, "pea")), "player 2 has its own barrow");
            Check.True(s.Unload(1) && !s.Loaded(1) && s.Loaded(2), "player 1 set it down");
            Check.True(!s.Unload(1), "nothing to set down");
        }

        [Test]
        public static void WheelStore_PlayerGone_LoadTakenOutForPutBack()
        {
            var s = new WheelStore<string>();
            s.Load(1, new WheelCarry<string>(3, 1, 5, 0, "nut"));
            s.Load(2, new WheelCarry<string>(0, 2, 2, 2, "pea"));
            var gone = s.Gone(p => p != 2);
            Check.True(gone.Count == 1 && gone[0].Player == 2 && gone[0].Carry.Data == "pea", "player 2 left with a load");
            Check.True(!s.Loaded(2) && s.Loaded(1), "taken out; player 1 keeps its own");
            Check.True(s.Gone(_ => true).Count == 0, "nobody else gone");
            var all = s.TakeAll();
            Check.True(all.Count == 1 && all[0].Player == 1 && s.Count == 0, "level over: every load out");
        }

        [Test]
        public static void WheelStore_PlayerGone_LoadKeptWhileItCannotGoBackYet()
        {
            // Review 2026-12-09: the host held its own barrow when a friend left; the put-back would have put the host's
            // barrow down under its hand, and the load was already out of the store. Now it waits for a later frame.
            var s = new WheelStore<string>();
            s.Load(2, new WheelCarry<string>(0, 2, 2, 2, "pea"));
            Check.True(s.Gone(p => p != 2, () => false).Count == 0, "the host's barrow is busy: nothing taken");
            Check.True(s.Loaded(2), "the load stays for a later frame");
            var gone = s.Gone(p => p != 2, () => true);
            Check.True(gone.Count == 1 && gone[0].Carry.Data == "pea" && !s.Loaded(2), "taken once it can go back");
        }

        // ---------------------------------------------------------------- the friend's requests

        [Test]
        public static void Pending_OneWheelbarrowRequestAtATime()
        {
            var p = new FriendPending();
            var load = p.WheelLoad(1, 12, 1, 5, 0);
            Check.True(load != null && load.Kind == ActionKind.WheelLoad && load.EntityId == 12 && load.Row == 1 && load.Col == 5, "the lift");
            Check.True(p.WheelLoad(1, 13, 2, 2, 0) == null && p.WheelUnload(1, 1, 7, 0) == null, "nothing else while the lift is open");
            p.OnReply(new ActionReply(1, load!.ReqId, Reason.Ok, 12));
            var down = p.WheelUnload(1, 1, 7, 0);
            Check.True(down != null && down.Kind == ActionKind.WheelUnload && down.Row == 1 && down.Col == 7 && down.EntityId == 0, "the set-down");
            Check.True(p.WheelUnload(1, 1, 8, 0) == null, "one set-down open");
        }

        [Test]
        public static void Rules_ToolOfEachRequest()
        {
            Check.Equal((ToolKind?)ToolKind.Glove, PlayRules.ToolOf(ActionKind.Move));
            Check.Equal((ToolKind?)ToolKind.Hammer, PlayRules.ToolOf(ActionKind.Hammer));
            Check.Equal((ToolKind?)ToolKind.Wheel, PlayRules.ToolOf(ActionKind.WheelLoad));
            Check.Equal((ToolKind?)null, PlayRules.ToolOf(ActionKind.WheelUnload));   // the load was lifted with a ready barrow
            Check.Equal((ToolKind?)null, PlayRules.ToolOf(ActionKind.Shovel));        // 4.2's shovel has no recharge
            Check.Equal((ToolKind?)null, PlayRules.ToolOf(ActionKind.Plant));
        }

        [Test]
        public static void Rules_ToolRechargingForThisPlayerOnly_Cooling()
        {
            var lawn = new PlayRulesTests.FakeBoard();
            lawn.Plants.Add(7);
            var bank = PacketBank.Build(Array.Empty<Pick>(), Array.Empty<int>(), new HashSet<int>(), (_, _) => (0, 1f, 1));
            var tools = new ToolTimers();
            tools.Start(1, ToolKind.Glove, 10f, 0f);
            tools.Start(1, ToolKind.Hammer, 60f, 0f);
            tools.Start(1, ToolKind.Wheel, 30f, 0f);
            var move = new ActionRequest(1, 1, ActionKind.Move, 0, false, 2, 3, 7);
            var swing = new ActionRequest(1, 2, ActionKind.Hammer, 0, false, 100, 250, 0);
            var lift = new ActionRequest(1, 3, ActionKind.WheelLoad, 0, false, 1, 1, 7);
            var down = new ActionRequest(1, 4, ActionKind.WheelUnload, 0, false, 1, 2, 0);
            Check.Equal(Reason.Cooling, PlayRules.Handle(bank, lawn, move, 1, null, tools).Reason);
            Check.Equal(Reason.Cooling, PlayRules.Handle(bank, lawn, swing, 1, null, tools).Reason);
            Check.Equal(Reason.Cooling, PlayRules.Handle(bank, lawn, lift, 1, null, tools).Reason);
            Check.True(lawn.Moves.Count == 0 && lawn.Hits.Count == 0 && lawn.Commands.Count == 0, "the lawn untouched by the refusals");
            Check.Equal(Reason.Ok, PlayRules.Handle(bank, lawn, down, 1, null, tools).Reason);   // a set-down is no new pick-up
            Check.Equal(Reason.Ok, PlayRules.Handle(bank, lawn, move, 2, null, tools).Reason);   // player 2's own glove is ready
            Check.Equal(Reason.Ok, PlayRules.Handle(bank, lawn, swing, 2, null, tools).Reason);
            Check.Equal(Reason.Ok, PlayRules.Handle(bank, lawn, lift, 2, null, tools).Reason);
            Check.True(lawn.Moves.SequenceEqual(new[] { "7->2,3:2" }) && lawn.Hits.SequenceEqual(new[] { "2.50,1.00:2" }), $"player 2 acted ({string.Join(" ", lawn.Moves)} / {string.Join(" ", lawn.Hits)})");
        }

        // ---------------------------------------------------------------- the wire

        [Test]
        public static void ToolState_RoundTripAndGoldenBytes()
        {
            var s = new ToolState(5, ToolKind.Glove, 7.5f, 3.75f, -1);
            Check.Equal(s, (ToolState)RoundTrip(s));
            Check.Equal("05000000" + "02" + "0000f040" + "00007040" + "ffffffff", Hex(s));
            var w = new ToolState(5, ToolKind.Wheel, 30f, 30f, 3);
            Check.Equal(w, (ToolState)RoundTrip(w));
            Check.Equal((ushort)38, (ushort)MsgType.ToolState);
        }

        [Test]
        public static void ToolState_HostileValues_RefusedBothWays()
        {
            const string ok = "05000000" + "02" + "0000f040" + "00007040" + "ffffffff";
            Check.True(Raw(MsgType.ToolState, ok) is ToolState, "the good one reads");
            Check.Throws<FrameException>(() => Raw(MsgType.ToolState, "05000000" + "00" + ok.Substring(10)));                 // tool 0
            Check.Throws<FrameException>(() => Raw(MsgType.ToolState, "05000000" + "05" + ok.Substring(10)));                 // tool 5
            Check.Throws<FrameException>(() => Raw(MsgType.ToolState, ok.Replace("0000f040", "0000c07f")));                    // NaN full
            Check.Throws<FrameException>(() => Raw(MsgType.ToolState, ok.Replace("00007040", "000080bf")));                    // -1 cd
            Check.Throws<FrameException>(() => Raw(MsgType.ToolState, ok.Replace("ffffffff", "feffffff")));                   // carried -2
            Check.Throws<FrameException>(() => Raw(MsgType.ToolState, ok.Substring(0, 16)));                                    // truncated
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new ToolState(5, ToolKind.Glove, float.NaN, 0f, -1)));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new ToolState(5, (ToolKind)7, 1f, 0f, -1)));
        }

        [Test]
        public static void WheelUnload_IsAKindOnTheWire()
        {
            var q = new ActionRequest(3, 9, ActionKind.WheelUnload, 0, false, 2, 6, 0);
            Check.Equal(q, (ActionRequest)RoundTrip(q));
            var l = new ActionRequest(3, 10, ActionKind.WheelLoad, 0, false, 2, 6, 44);
            Check.Equal(l, (ActionRequest)RoundTrip(l));
        }

        [Test]
        public static void ToolSwing_VisualRoundTrip()
        {
            var b = new VisualBatch(4, 99, new[] { VisualEvent.ToolSwing(2, 2.5f, -0.6f) });
            var back = (VisualBatch)RoundTrip(b);
            var e = back.Events.Single();
            Check.True(e.Kind == VisualKind.ToolSwing && e.A == 2 && e.X == 2.5f && e.Y == -0.6f, $"swing of player {e.A} at ({e.X},{e.Y})");
            Check.Throws<FrameException>(() => RoundTrip(new VisualBatch(4, 99, new[] { VisualEvent.ToolSwing(2, float.NaN, 0f) })));
        }

        [Test]
        public static void Protocol_BumpedForTheToolMessages()
        {
            Check.Equal((ushort)27, Protocol.Version, "protocol 21 (20 before the opening pan) (19 before the end screens): special belt cards (after FlushMark, AnimBatch, AnimFull)");
        }
    }
}
