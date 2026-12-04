using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    /// <summary>Owner 2026-12-04: six players (the host and five friends).</summary>
    public static partial class SessionTests
    {
        [Test]
        public static void Six_EveryoneJoins_OwnNumberAndColour_SeventhRefused()
        {
            using var rig = new Rig();
            var five = new[] { "B", "C", "D", "E", "F" }.Select(n => rig.Join(n)).ToArray();
            rig.Pump(() => five.All(j => j.Players.Count == 6), "six on every list");
            Check.Equal("0,1,2,3,4,5", string.Join(",", rig.Host.Players.Select(p => p.Id)));
            Check.Equal(6, rig.Host.Players.Select(p => PlayerColors.Get(p.Id)).Distinct().Count());
            var seventh = rig.NewJoiner("G");
            rig.Pump(() => seventh.State == JoinState.Refused, "seventh refused");
            Check.Equal("This session is full (6 players).", seventh.StatusText);
        }

        [Test]
        public static void Six_LevelStateAndPointersFitOnTheWire()
        {
            static IMessage Trip(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));
            var players = Enumerable.Range(0, 6).Select(i => new PlayerPicks((byte)i, 2, true, true, new[] { new Pick(i, false) }, Array.Empty<int>())).ToArray();
            Check.Equal(6, ((PickState)Trip(new PickState(1, players, ""))).Players.Length);
            Check.Equal(6, ((LevelStart)Trip(new LevelStart(1, players))).Players.Length);
            var enter = LevelMessageTests.SampleEnter() with { Shares = Enumerable.Range(0, 6).Select(i => ((byte)i, (byte)2)).ToArray() };
            Check.Equal(6, ((LevelEnter)Trip(enter)).Shares.Length);
            var cursors = Enumerable.Range(0, 5).Select(i => new CursorPos((byte)i, 1f, 1f, CursorItem.None, 0)).ToArray();
            Check.Equal(5, ((Cursors)Trip(new Cursors(1, cursors))).All.Length);   // the host and four other friends
        }

        [Test]
        public static void Six_CardSlotsSplit()
        {
            var shares = SlotSplit.Shares(14, new byte[] { 0, 1, 2, 3, 4, 5 });
            Check.Equal("3,3,2,2,2,2", string.Join(",", Enumerable.Range(0, 6).Select(i => shares[(byte)i])));
        }
    }
}
