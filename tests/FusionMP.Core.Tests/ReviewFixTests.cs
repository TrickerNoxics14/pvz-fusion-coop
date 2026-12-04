using System;
using System.Linq;
using System.Text;
using FusionMP.Core.Level;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    /// <summary>Findings of the 2026-12-02 review of 84d4ede..baa90a5, each pinned by a test.</summary>
    public static class ReviewFixTests
    {
        // 16 grapheme clusters (what CleanName allows), each a letter with 20 combining marks: about 650 UTF-8 bytes.
        static readonly string LongName = string.Concat(Enumerable.Repeat("a" + new string('́', 20), 16));

        [Test]
        public static void Review_LongNames_WaitingStaysDecodable()
        {
            Check.True(JoinRules.CleanName(LongName, "x") == LongName, "the long name is a legal name");
            var order = new byte[] { 0, 1, 2 };
            var shares = SlotSplit.Shares(10, order);
            var enter = LevelMessageTests.SampleEnter() with { LevelSeq = 1, Shares = order.Select(id => (id, (byte)shares[id])).ToArray(), Forced = Array.Empty<(byte, int)>() };
            var l = new HostLevel(1, enter, order, 0, id => id == 0 ? "Host" : LongName + id);
            var s = l.State();
            Check.True(Encoding.UTF8.GetByteCount(s.Waiting) <= LevelCaps.MaxTextBytes, "waiting fits: " + Encoding.UTF8.GetByteCount(s.Waiting));
            Check.True(s.Waiting.StartsWith("Waiting for "), "still the waiting text");
            var back = (PickState)MessageCodec.Decode(new Frame(MsgType.PickState, 1, 2, MessageCodec.ToPayload(s)));
            Check.Equal(s.Waiting, back.Waiting);
            var v = l.TryStart(0);
            Check.True(Encoding.UTF8.GetByteCount(v.Refusal!) <= LevelCaps.MaxTextBytes, "refusal fits");
        }

        [Test]
        public static void Review_Utf8Cap_NeverSplitsACharacter()
        {
            string s = new string('é', 300);              // 2 bytes each
            string c = TextLimit.Utf8(s, 101);
            Check.True(Encoding.UTF8.GetByteCount(c) <= 101, "fits");
            Check.Equal(50, c.Length);
            Check.Equal("abc", TextLimit.Utf8("abc", 512));
            string emoji = string.Concat(Enumerable.Repeat("\U0001F331", 10)); // 4 bytes, a surrogate pair each
            string ce = TextLimit.Utf8(emoji, 10);
            Check.Equal(4, ce.Length);                     // two whole emoji
        }

        [Test]
        public static void Review_Write_RefusesWhatReadWouldRefuse()
        {
            var b = LevelMessageTests.SampleEnter();
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(b with { Waves = new (int, int)[LevelCaps.MaxWaves + 1][].Select(_ => Array.Empty<(int, int)>()).ToArray() }));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(b with { TotalSlots = LevelCaps.MaxSlots + 1 }));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new MyPicks(1, new Pick[LevelCaps.MaxPicks + 1], false)));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new LevelLoaded(1, true, "", new int[LevelCaps.MaxUnlocked + 1])));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new LevelSolo(1, new string('x', LevelCaps.MaxTextBytes + 1))));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new PickState(1, Array.Empty<PlayerPicks>(), new string('x', LevelCaps.MaxTextBytes + 1))));
        }

        [Test]
        public static void Review_StartWithout_KeepsOthersReady()
        {
            var order = new byte[] { 0, 1, 2 };
            var shares = SlotSplit.Shares(10, order);
            var enter = LevelMessageTests.SampleEnter() with { LevelSeq = 1, Shares = order.Select(id => (id, (byte)shares[id])).ToArray(), Forced = Array.Empty<(byte, int)>() };
            var l = new HostLevel(1, enter, order, 0, id => new[] { "Host", "Ann", "Bob" }[id]);
            l.OnLoaded(1, new LevelLoaded(1, true, "", new[] { 1 }));
            l.OnPicks(1, new MyPicks(1, new[] { new Pick(1, false) }, true));
            l.TryStart(30_000);
            Check.True(l.TryStart(31_000).Start, "started without Bob");
            Check.True(l.State().Players.Single(p => p.Id == 1).Ready, "Ann still ready in LevelStart");
        }

        // Driver review 2026-12-02: a player's bank holds their own dealt (forced) cards; sending the bank as picks must not count them twice.
        [Test]
        public static void Review_OwnForcedCardInBank_NotCountedTwice()
        {
            var order = new byte[] { 0, 1 };
            var enter = LevelMessageTests.SampleEnter() with { LevelSeq = 1, TotalSlots = 8, Shares = new (byte, byte)[] { (0, 4), (1, 4) }, Forced = new (byte, int)[] { (0, 40), (1, 41) } };
            var l = new HostLevel(1, enter, order, 0, id => id == 0 ? "Host" : "Ann");
            l.SetHostPicks(new[] { new Pick(40, false), new Pick(1, false), new Pick(2, false), new Pick(3, false) }, true);
            Check.Equal("1,2,3", string.Join(",", l.State().Players.Single(p => p.Id == 0).Picks.Select(p => p.Plant)));
            l.OnLoaded(1, new LevelLoaded(1, true, "", new[] { 3, 4, 5, 6 }));
            Check.True(!l.OnPicks(1, new MyPicks(1, new[] { new Pick(3, false) }, false)), "Ann cannot take the host's plant 3");
            Check.True(l.OnPicks(1, new MyPicks(1, new[] { new Pick(41, false), new Pick(4, false), new Pick(5, false), new Pick(6, false) }, false)), "Ann's own dealt card is not a pick");
            Check.Equal("4,5,6", string.Join(",", l.State().Players.Single(p => p.Id == 1).Picks.Select(p => p.Plant)));
        }

        [Test]
        public static void Review_After30s_NotLoadedShownWithNotReady()
        {
            var order = new byte[] { 0, 1, 2 };
            var shares = SlotSplit.Shares(10, order);
            var enter = LevelMessageTests.SampleEnter() with { LevelSeq = 1, Shares = order.Select(id => (id, (byte)shares[id])).ToArray(), Forced = Array.Empty<(byte, int)>() };
            var l = new HostLevel(1, enter, order, 0, id => new[] { "Host", "Ann", "Bob" }[id]);
            l.OnLoaded(1, new LevelLoaded(1, true, "", new[] { 1 }));   // Ann loaded, not ready; Bob never loads
            Check.Equal("Waiting for Ann to be ready.", l.TryStart(10_000).Refusal);
            Check.Equal("Waiting for Ann to be ready. Waiting for Bob to load.", l.TryStart(30_000).Refusal);
            Check.Equal("Waiting for Ann to be ready. Waiting for Bob to load.", l.State().Waiting);
        }
    }
}
