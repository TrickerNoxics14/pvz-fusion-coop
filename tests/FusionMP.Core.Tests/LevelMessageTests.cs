using System;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static class LevelMessageTests
    {
        static IMessage RoundTrip(IMessage m) => MessageCodec.Decode(new Frame(m.Type, 1, 2, MessageCodec.ToPayload(m)));

        static (int, int)[][] Waves(int n, int per) => Enumerable.Range(0, n).Select(w => Enumerable.Range(0, per).Select(i => (w * 10 + i, i % 5 - 1)).ToArray()).ToArray();

        internal static LevelEnter SampleEnter() => new LevelEnter(7, 0, 12, -123456, 20, Waves(20, 5), new[] { 0, 2, 5, 31 }, 10,
            new (byte, byte)[] { (0, 4), (1, 3), (2, 3) }, new (byte, int)[] { (0, 44), (1, 9) }, 2, 1);

        static PlayerPicks PP(byte id, params int[] plants) => new PlayerPicks(id, 3, true, id % 2 == 0, plants.Select(p => new Pick(p, p % 2 == 1)).ToArray(), new[] { 99 });

        [Test]
        public static void LevelMessage_RoundTrip_LevelEnter()
        {
            var m = SampleEnter();
            var r = (LevelEnter)RoundTrip(m);
            Check.Equal(MsgType.LevelEnter, r.Type);
            Check.Equal(7u, r.LevelSeq); Check.Equal(0, r.LevelType); Check.Equal(12, r.LevelNumber);
            Check.Equal(-123456, r.Seed); Check.Equal(20, r.MaxWave); Check.Equal(10, (int)r.TotalSlots);
            Check.Equal(20, r.Waves.Length);
            Check.True(m.Waves.Zip(r.Waves).All(z => z.First.SequenceEqual(z.Second)), "waves equal");
            Check.True(m.ZombieTypes.SequenceEqual(r.ZombieTypes), "types in order");
            Check.True(m.Shares.SequenceEqual(r.Shares), "shares");
            Check.True(m.Forced.SequenceEqual(r.Forced), "forced");
            Check.Equal(2, r.Difficulty); Check.Equal(1, r.Round);
        }

        [Test]
        public static void LevelMessage_RoundTrip_Others()
        {
            var l = (LevelLoaded)RoundTrip(new LevelLoaded(3, false, "board busy", new[] { 1, 2, 1000 }));
            Check.Equal(3u, l.LevelSeq); Check.True(!l.Ok, "ok"); Check.Equal("board busy", l.Reason); Check.True(l.Unlocked.SequenceEqual(new[] { 1, 2, 1000 }), "unlocked");

            var p = (MyPicks)RoundTrip(new MyPicks(3, new[] { new Pick(5, false), new Pick(5, true) }, true));
            Check.True(p.Picks.SequenceEqual(new[] { new Pick(5, false), new Pick(5, true) }), "picks"); Check.True(p.Ready, "ready");

            var s = (PickState)RoundTrip(new PickState(3, new[] { PP(0, 1, 2), PP(1) }, "Waiting for Ann to load."));
            Check.Equal(2, s.Players.Length); Check.Equal("Waiting for Ann to load.", s.Waiting);
            Check.True(s.Players[0].Picks.SequenceEqual(new[] { new Pick(1, true), new Pick(2, false) }), "picks of 0");
            Check.True(s.Players[0].Forced.SequenceEqual(new[] { 99 }) && s.Players[0].Loaded && s.Players[0].Ready && s.Players[0].Share == 3, "fields of 0");
            Check.True(!s.Players[1].Ready && s.Players[1].Picks.Length == 0, "fields of 1");

            var st = (LevelStart)RoundTrip(new LevelStart(3, new[] { PP(0, 4) }));
            Check.Equal(4, st.Players[0].Picks[0].Plant);

            var e = (LevelEnd)RoundTrip(new LevelEnd(3, LevelEndReason.StartedWithoutYou));
            Check.True(e.Reason == LevelEndReason.StartedWithoutYou, "reason");

            var so = (LevelSolo)RoundTrip(new LevelSolo(4, "a tutorial level"));
            Check.Equal(4u, so.LevelSeq); Check.Equal("a tutorial level", so.Why);
        }

        // Hand-written payloads: the writers refuse over-cap messages, so the read caps are tested with raw bytes.
        static void RawThrows(MsgType t, Action<System.IO.BinaryWriter> write, string field)
        {
            var ms = new System.IO.MemoryStream();
            using (var w = new System.IO.BinaryWriter(ms)) write(w);
            try { MessageCodec.Decode(new Frame(t, 1, 2, ms.ToArray())); }
            catch (FrameException ex) { Check.True(ex.Message.Contains(field), "error names " + field + ": " + ex.Message); return; }
            throw new CheckFailedException("no FrameException for " + field);
        }

        static void EnterHead(System.IO.BinaryWriter w) { w.Write(1u); w.Write(0); w.Write(1); w.Write(5); w.Write(10); }
        static void U16(System.IO.BinaryWriter w, int n) => w.Write((ushort)n);
        static void Bytes(System.IO.BinaryWriter w, int n) { U16(w, n); w.Write(new byte[n]); }

        [Test]
        public static void LevelMessage_Caps_RefusedOnRead()
        {
            RawThrows(MsgType.LevelEnter, w => { EnterHead(w); U16(w, LevelCaps.MaxWaves + 1); }, "waves");
            RawThrows(MsgType.LevelEnter, w => { EnterHead(w); U16(w, 1); U16(w, LevelCaps.MaxPerWave + 1); }, "wave entries");
            RawThrows(MsgType.LevelEnter, w => { EnterHead(w); U16(w, 0); U16(w, LevelCaps.MaxZombieTypes + 1); }, "zombie types");
            RawThrows(MsgType.LevelEnter, w => { EnterHead(w); U16(w, 0); U16(w, 0); w.Write((byte)(LevelCaps.MaxSlots + 1)); }, "total slots");
            RawThrows(MsgType.LevelEnter, w => { EnterHead(w); U16(w, 0); U16(w, 0); w.Write((byte)10); U16(w, LevelCaps.MaxPlayers + 1); }, "shares");
            RawThrows(MsgType.LevelEnter, w => { EnterHead(w); U16(w, 0); U16(w, 0); w.Write((byte)10); U16(w, 1); w.Write((byte)0); w.Write((byte)(LevelCaps.MaxSlots + 1)); }, "share");
            RawThrows(MsgType.LevelEnter, w => { EnterHead(w); U16(w, 0); U16(w, 0); w.Write((byte)10); U16(w, 0); U16(w, LevelCaps.MaxForced + 1); }, "forced");
            RawThrows(MsgType.LevelLoaded, w => { w.Write(1u); w.Write((byte)1); U16(w, 0); U16(w, LevelCaps.MaxUnlocked + 1); }, "unlocked");
            RawThrows(MsgType.LevelLoaded, w => { w.Write(1u); w.Write((byte)1); Bytes(w, LevelCaps.MaxTextBytes + 1); }, "string");
            RawThrows(MsgType.MyPicks, w => { w.Write(1u); U16(w, LevelCaps.MaxPicks + 1); }, "picks");
            RawThrows(MsgType.PickState, w => { w.Write(1u); U16(w, LevelCaps.MaxPlayers + 1); }, "players");
            RawThrows(MsgType.PickState, w => { w.Write(1u); U16(w, 1); w.Write((byte)0); w.Write((byte)(LevelCaps.MaxSlots + 1)); }, "share");
            RawThrows(MsgType.LevelSolo, w => { w.Write(1u); Bytes(w, LevelCaps.MaxTextBytes + 1); }, "string");
        }
        // Worked out by hand from the wire format; tools/bot/test_fakepeer.py asserts the same strings for the Python encoder.
        internal const string GoldenMyPicks = "05000000" + "0200" + "07000000" + "00" + "2c010000" + "01" + "01" + "0000";   // + Rev (play run 2)
        internal const string GoldenLoaded = "05000000" + "01" + "0200" + "6f6b" + "0200" + "01000000" + "02000000";
        internal const string GoldenEnter = "03000000" + "00000000" + "0c000000" + "feffffff" + "01000000"
            + "0100" + "0100" + "04000000" + "ffffffff"     // one wave: zombie 4, row -1
            + "0100" + "04000000"                           // zombie types [4]
            + "0e"                                          // 14 slots
            + "0200" + "00" + "07" + "01" + "07"            // shares 0:7, 1:7
            + "0100" + "01" + "09000000"                    // forced: player 1 gets plant 9
            + "02000000" + "01000000"                       // difficulty 2, round 1
            + "0000"                                         // no plant pool
            + "0000"                                        // no host plants
            + "00";                                          // PanHold off (protocol 21)

        static string Hex(IMessage m) => Convert.ToHexString(MessageCodec.ToPayload(m)).ToLowerInvariant();

        [Test]
        public static void LevelMessage_GoldenBytes()
        {
            Check.Equal(GoldenMyPicks, Hex(new MyPicks(5, new[] { new Pick(7, false), new Pick(300, true) }, true)));
            Check.Equal(GoldenLoaded, Hex(new LevelLoaded(5, true, "ok", new[] { 1, 2 })));
            Check.Equal(GoldenEnter, Hex(new LevelEnter(3, 0, 12, -2, 1, new[] { new[] { (4, -1) } }, new[] { 4 }, 14,
                new (byte, byte)[] { (0, 7), (1, 7) }, new (byte, int)[] { (1, 9) }, 2, 1)));
        }

        [Test]
        public static void LevelMessage_BadEndReason_Refused()
        {
            foreach (byte bad in new byte[] { 0, 5 })
            {
                var payload = MessageCodec.ToPayload(new LevelEnd(1, LevelEndReason.Left));
                payload[payload.Length - 1] = bad;
                try { MessageCodec.Decode(new Frame(MsgType.LevelEnd, 1, 2, payload)); throw new CheckFailedException("reason " + bad + " accepted"); }
                catch (FrameException ex) { Check.True(ex.Message.Contains("level end reason"), ex.Message); }
            }
        }

        [Test]
        public static void LevelMessage_TrailingByte_Refused()
        {
            var payload = MessageCodec.ToPayload(new MyPicks(1, new[] { new Pick(1, false) }, false)).Concat(new byte[] { 0 }).ToArray();
            try { MessageCodec.Decode(new Frame(MsgType.MyPicks, 1, 2, payload)); throw new CheckFailedException("trailing byte accepted"); }
            catch (FrameException ex) { Check.True(ex.Message.Contains("trailing"), ex.Message); }
        }

        [Test]
        public static void LevelMessage_Protocol1Hello_Refused()
        {
            Check.True(Protocol.Version >= 3, "protocol 3 or later (stage 3 mirror messages)");
            var files = new[] { new BuildFile("GameAssembly.dll", "aa") };
            var ctx = new HostRulesContext("H", files, "", 1, false, new[] { "Host" });
            var (reason, _) = JoinRules.Check(new Hello(1, "H", files, "Ann", ""), ctx);
            Check.True(reason == RefuseReason.BadHello, "old protocol refused, was " + reason);
        }
    }
}
