using System;
using System.Collections.Generic;
using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    public static class FrameTests
    {
        static void SameFrame(Frame e, Frame a)
        {
            Check.Equal(e.Type, a.Type, "type");
            Check.Equal(e.Seq, a.Seq, "seq");
            Check.Equal(e.HostTick, a.HostTick, "tick");
            Check.True(e.Payload.AsSpan().SequenceEqual(a.Payload), "payload differs");
        }

        static Frame ReadOne(FrameReader r)
        {
            Check.True(r.TryRead(out var f), "expected a frame");
            return f;
        }

        [Test]
        public static void Frame_RoundTrip()
        {
            var bytes = FrameCodec.Encode(MsgType.Pong, 0xDEADBEEF, 0xCAFEBABE, new byte[] { 1, 2, 3, 4, 5 });
            var r = new FrameReader();
            r.Feed(bytes);
            SameFrame(new Frame(MsgType.Pong, 0xDEADBEEF, 0xCAFEBABE, new byte[] { 1, 2, 3, 4, 5 }), ReadOne(r));
            Check.True(!r.TryRead(out _), "no second frame");
        }

        [Test]
        public static void Frame_HeaderLayout()
        {
            var b = FrameCodec.Encode(MsgType.Ping, 3, 9, new byte[] { 0xAA });
            Check.Equal(15, b.Length);
            var exp = new byte[] { 11, 0, 0, 0, 6, 0, 3, 0, 0, 0, 9, 0, 0, 0, 0xAA };
            Check.True(b.AsSpan().SequenceEqual(exp), "layout " + BitConverter.ToString(b));
        }

        [Test]
        public static void Frame_SplitByteByByte()
        {
            var a = FrameCodec.Encode(MsgType.Ping, 1, 2, new byte[] { 7, 8 });
            var b = FrameCodec.Encode(MsgType.Bye, 3, 4, new byte[] { 9 });
            var all = new List<byte>(); all.AddRange(a); all.AddRange(b);
            var r = new FrameReader();
            var got = new List<Frame>();
            foreach (var x in all)
            {
                r.Feed(new[] { x });
                while (r.TryRead(out var f)) got.Add(f);
            }
            Check.Equal(2, got.Count);
            SameFrame(new Frame(MsgType.Ping, 1, 2, new byte[] { 7, 8 }), got[0]);
            SameFrame(new Frame(MsgType.Bye, 3, 4, new byte[] { 9 }), got[1]);
        }

        [Test]
        public static void Frame_TwoInOneFeed()
        {
            var a = FrameCodec.Encode(MsgType.Ping, 1, 2, new byte[] { 7, 8 });
            var b = FrameCodec.Encode(MsgType.Bye, 3, 4, Array.Empty<byte>());
            var all = new byte[a.Length + b.Length];
            a.CopyTo(all, 0); b.CopyTo(all, a.Length);
            var r = new FrameReader();
            r.Feed(all);
            SameFrame(new Frame(MsgType.Ping, 1, 2, new byte[] { 7, 8 }), ReadOne(r));
            SameFrame(new Frame(MsgType.Bye, 3, 4, Array.Empty<byte>()), ReadOne(r));
            Check.True(!r.TryRead(out _), "no third");
        }

        [Test]
        public static void Frame_EmptyPayload()
        {
            var r = new FrameReader();
            r.Feed(new byte[] { 10, 0, 0, 0, 6, 0, 1, 0, 0, 0, 2, 0, 0, 0 });
            var f = ReadOne(r);
            Check.Equal(0, f.Payload.Length);
            Check.Equal(MsgType.Ping, f.Type);
        }

        [Test]
        public static void Frame_LengthTooLarge_Throws()
        {
            var r = new FrameReader();
            int bad = FrameCodec.MaxFrameBytes - 3;
            // rejected as soon as the 4 length bytes arrive
            Check.Throws<FrameException>(() => r.Feed(BitConverter.GetBytes(bad)));
        }

        [Test]
        public static void Frame_LengthMaxAccepted()
        {
            var r = new FrameReader();
            r.Feed(BitConverter.GetBytes((uint)(FrameCodec.MaxFrameBytes - 4)));
            Check.True(!r.TryRead(out _), "incomplete");
        }

        [Test]
        public static void Frame_LengthTooSmall_Throws()
        {
            var r = new FrameReader();
            Check.Throws<FrameException>(() => r.Feed(BitConverter.GetBytes(9)));
            var r2 = new FrameReader();
            Check.Throws<FrameException>(() => r2.Feed(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }));
        }

        [Test]
        public static void Frame_LengthRejectedWhenSplit()
        {
            var r = new FrameReader();
            r.Feed(new byte[] { 0xFF, 0xFF });
            Check.Throws<FrameException>(() => r.Feed(new byte[] { 0xFF, 0x7F }));
        }

        [Test]
        public static void Frame_Encode_TooLarge_Throws()
        {
            Check.Throws<ArgumentException>(() =>
                FrameCodec.Encode(MsgType.Ping, 0, 0, new byte[FrameCodec.MaxFrameBytes]));
        }

        static byte[] Pattern(int len, uint seq)
        {
            var b = new byte[len];
            for (int i = 0; i < len; i++) b[i] = (byte)((i * 31 + (int)seq) & 0xFF);
            return b;
        }

        static void CheckPattern(Frame f, uint seq, int len)
        {
            Check.Equal(seq, f.Seq, "seq");
            Check.Equal(len, f.Payload.Length, "payload length of seq " + seq);
            Check.True(f.Payload.AsSpan().SequenceEqual(Pattern(len, seq)), "payload bytes of seq " + seq);
        }

        [Test]
        public static void Frame_RandomChunks_ManySizes()
        {
            var sizes = new[] { 0, 1, 200, 300, 5000, 70000, 1024 * 1024, 255, 256, 242, 243, 0, 3, 600, 1 };
            var all = new List<byte>();
            for (int i = 0; i < sizes.Length; i++)
                all.AddRange(FrameCodec.Encode(MsgType.Ping, (uint)i, (uint)i * 7, Pattern(sizes[i], (uint)i)));
            var data = all.ToArray();
            var rnd = new Random(12345);
            var r = new FrameReader();
            int next = 0, pos = 0;
            while (pos < data.Length)
            {
                int n = Math.Min(rnd.Next(1, rnd.Next(0, 4) == 0 ? 20000 : 400), data.Length - pos);
                r.Feed(data.AsSpan(pos, n));
                pos += n;
                while (r.TryRead(out var f))
                {
                    CheckPattern(f, (uint)next, sizes[next]);
                    Check.Equal((uint)next * 7, f.HostTick, "tick");
                    next++;
                }
            }
            Check.Equal(sizes.Length, next, "frames read");
        }

        [Test]
        public static void Frame_CompactionThenGrowthThenContinue()
        {
            var r = new FrameReader();
            var a = FrameCodec.Encode(MsgType.Ping, 1, 0, Pattern(86, 1));    // 100 bytes
            var b = FrameCodec.Encode(MsgType.Ping, 2, 0, Pattern(190, 2));   // 204 bytes
            var buf = new List<byte>(a); buf.AddRange(b.AsSpan(0, 100).ToArray()); // a + partial b, 200 bytes buffered
            r.Feed(buf.ToArray());
            CheckPattern(ReadOne(r), 1, 86);          // consumed a: partial b now at non-zero start
            Check.True(!r.TryRead(out _), "b incomplete");
            // 200 + 104 > 256 but live data (100 + 104) fits: compaction path
            r.Feed(b.AsSpan(100).ToArray());
            CheckPattern(ReadOne(r), 2, 190);
            // drained; next frame bigger than the buffer: growth path, fed with a partial at non-zero start
            var c = FrameCodec.Encode(MsgType.Ping, 3, 0, Pattern(5000, 3));
            var d = FrameCodec.Encode(MsgType.Ping, 4, 0, Pattern(70000, 4));
            var e = FrameCodec.Encode(MsgType.Ping, 5, 0, Pattern(0, 5));
            var f1 = new List<byte>(c); f1.AddRange(d.AsSpan(0, 1000).ToArray());
            r.Feed(f1.ToArray());
            CheckPattern(ReadOne(r), 3, 5000);
            Check.True(!r.TryRead(out _), "d incomplete");
            var rest = new List<byte>(d.AsSpan(1000).ToArray()); rest.AddRange(e);
            r.Feed(rest.ToArray());
            CheckPattern(ReadOne(r), 4, 70000);
            CheckPattern(ReadOne(r), 5, 0);
            Check.True(!r.TryRead(out _), "drained");
            // keep working after draining
            for (uint s = 6; s < 40; s++)
            {
                int len = (int)(s * 37 % 400);
                r.Feed(FrameCodec.Encode(MsgType.Ping, s, 0, Pattern(len, s)));
                CheckPattern(ReadOne(r), s, len);
            }
        }
    }
}
