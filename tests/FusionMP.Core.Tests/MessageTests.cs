using System;
using System.IO;
using System.Linq;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static class MessageTests
    {
        const string Zh = "玩家小明\U0001F331\U0001F9DF";

        static IMessage RoundTrip(IMessage m)
        {
            var payload = MessageCodec.ToPayload(m);
            return MessageCodec.Decode(new Frame(m.Type, 1, 2, payload));
        }

        static void SameArr<T>(T[] e, T[] a)
        {
            Check.True(e.SequenceEqual(a), "arrays differ");
        }

        [Test]
        public static void Msg_RoundTrip_Hello()
        {
            var m = new Hello(1, Zh, new[] { new BuildFile(Zh + ".dll", "ab"), new BuildFile("b", "") }, Zh, Zh + "pw");
            var r = (Hello)RoundTrip(m);
            Check.Equal(m.ProtocolVersion, r.ProtocolVersion);
            Check.Equal(m.BuildHash, r.BuildHash);
            SameArr(m.BuildFiles, r.BuildFiles);
            Check.Equal(m.Name, r.Name);
            Check.Equal(m.Password, r.Password);
            Check.Equal(MsgType.Hello, r.Type);
        }

        [Test]
        public static void Msg_RoundTrip_Welcome()
        {
            var m = new Welcome(Zh, 2, new[] { new PlayerEntry(0, Zh, true), new PlayerEntry(2, "x", false) });
            var r = (Welcome)RoundTrip(m);
            Check.Equal(m.SessionId, r.SessionId);
            Check.Equal((byte)2, r.YourId);
            SameArr(m.Players, r.Players);
        }

        [Test]
        public static void Msg_RoundTrip_Refuse()
        {
            foreach (RefuseReason reason in Enum.GetValues(typeof(RefuseReason)))
            {
                var r = (Refuse)RoundTrip(new Refuse(reason, Zh));
                Check.Equal(reason, r.Reason);
                Check.Equal(Zh, r.Detail);
            }
        }

        [Test]
        public static void Msg_RoundTrip_PlayerList()
        {
            var m = new PlayerList(new[] { new PlayerEntry(1, Zh, true) });
            SameArr(m.Players, ((PlayerList)RoundTrip(m)).Players);
            Check.Equal(0, ((PlayerList)RoundTrip(new PlayerList(new PlayerEntry[0]))).Players.Length);
        }

        [Test]
        public static void Msg_RoundTrip_SetReady()
        {
            Check.Equal(true, ((SetReady)RoundTrip(new SetReady(true))).Ready);
            Check.Equal(false, ((SetReady)RoundTrip(new SetReady(false))).Ready);
        }

        [Test]
        public static void Msg_RoundTrip_PingPong()
        {
            Check.Equal(-5L, ((Ping)RoundTrip(new Ping(-5))).SentMs);
            var p = (Pong)RoundTrip(new Pong(long.MaxValue, long.MinValue));
            Check.Equal(long.MaxValue, p.PingSentMs);
            Check.Equal(long.MinValue, p.HostMs);
        }

        [Test]
        public static void Msg_RoundTrip_Bye()
        {
            Check.Equal(Zh, ((Bye)RoundTrip(new Bye(Zh))).Reason);
        }

        [Test]
        public static void Msg_Truncated_Throws()
        {
            var full = MessageCodec.ToPayload(new Welcome(Zh, 2, new[] { new PlayerEntry(0, Zh, true) }));
            for (int n = 0; n < full.Length; n++)
            {
                var cut = full.Take(n).ToArray();
                Check.Throws<FrameException>(() => MessageCodec.Decode(new Frame(MsgType.Welcome, 0, 0, cut)));
            }
            Check.Throws<FrameException>(() => MessageCodec.Decode(new Frame(MsgType.Ping, 0, 0, new byte[7])));
        }

        [Test]
        public static void Msg_TrailingBytes_Throws()
        {
            var p = MessageCodec.ToPayload(new Ping(1)).Concat(new byte[] { 0 }).ToArray();
            Check.Throws<FrameException>(() => MessageCodec.Decode(new Frame(MsgType.Ping, 0, 0, p)));
        }

        [Test]
        public static void Msg_UnknownType_Throws()
        {
            Check.Throws<FrameException>(() => MessageCodec.Decode(new Frame((MsgType)0, 0, 0, new byte[0])));
            Check.Throws<FrameException>(() => MessageCodec.Decode(new Frame((MsgType)99, 0, 0, new byte[0])));
        }

        [Test]
        public static void Msg_BadEnumAndBool_Throw()
        {
            Check.Throws<FrameException>(() => MessageCodec.Decode(new Frame(MsgType.Refuse, 0, 0, new byte[] { 0, 0, 0 })));
            Check.Throws<FrameException>(() => MessageCodec.Decode(new Frame(MsgType.Refuse, 0, 0, new byte[] { 99, 0, 0 })));
            Check.Throws<FrameException>(() => MessageCodec.Decode(new Frame(MsgType.SetReady, 0, 0, new byte[] { 2 })));
            // PlayerEntry ready byte = 2
            Check.Throws<FrameException>(() => MessageCodec.Decode(new Frame(MsgType.PlayerList, 0, 0,
                new byte[] { 1, 0, 1, 0, 0, 2 })));
        }

        [Test]
        public static void Msg_InvalidUtf8_Throws()
        {
            // Bye with string length 1, byte 0xFF
            Check.Throws<FrameException>(() => MessageCodec.Decode(new Frame(MsgType.Bye, 0, 0, new byte[] { 1, 0, 0xFF })));
        }

        [Test]
        public static void Msg_Encode_Limits_Throw()
        {
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new Bye(new string('a', 65536))));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(new Bye(new string('\u4e2d', 21846)))); // 65538 bytes
            MessageCodec.ToPayload(new Bye(new string('a', 65535)));
            Check.Throws<ArgumentException>(() => MessageCodec.ToPayload(
                new PlayerList(Enumerable.Range(0, 65536).Select(i => new PlayerEntry(0, "", false)).ToArray())));
        }

        [Test]
        public static void Msg_HelloGolden()
        {
            var m = new Hello(1, "abc", new[] { new BuildFile("GameAssembly.dll", "00") }, "Kai", "");
            var frame = FrameCodec.Encode(m.Type, 1, 0, MessageCodec.ToPayload(m));
            var path = GoldenPath("hello_v1.bin");
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, frame);
                throw new CheckFailedException("golden written, re-run");
            }
            var golden = File.ReadAllBytes(path);
            Check.True(golden.SequenceEqual(frame), "golden mismatch: " + BitConverter.ToString(frame));
        }

        static string GoldenPath(string name, [System.Runtime.CompilerServices.CallerFilePath] string src = "")
            => Path.Combine(Path.GetDirectoryName(src)!, "golden", name);
    }
}
