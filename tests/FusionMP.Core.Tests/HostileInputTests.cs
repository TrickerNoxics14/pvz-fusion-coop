using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    /// <summary>Decoding, rules and logger against input made to hurt. No sockets.</summary>
    public static class HostileInputTests
    {
        static byte[] Payload(Action<BinaryWriter> write)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms)) { write(w); w.Flush(); }
            return ms.ToArray();
        }

        static void Str(BinaryWriter w, int bytes)
        {
            w.Write((ushort)bytes);
            w.Write(Encoding.ASCII.GetBytes(new string('a', bytes)));
        }

        static FrameException Rejected(MsgType type, byte[] payload)
            => Check.Throws<FrameException>(() => MessageCodec.Decode(new Frame(type, 1, 0, payload)));

        static byte[] HelloBytes(int hash = 4, int files = 0, int fileName = 1, int name = 1, int password = 0)
            => Payload(w =>
            {
                w.Write(Protocol.Version);
                Str(w, hash);
                w.Write((ushort)files);
                for (int i = 0; i < files; i++) { Str(w, fileName); Str(w, 2); }
                Str(w, name);
                Str(w, password);
            });

        [Test]
        public static void Msg_Hello_AtTheCaps_Decodes()
        {
            var h = (Hello)MessageCodec.Decode(new Frame(MsgType.Hello, 1, 0,
                HelloBytes(hash: Hello.MaxHashBytes, files: Hello.MaxBuildFiles, fileName: 40, name: Hello.MaxTextBytes, password: Hello.MaxTextBytes)));
            Check.Equal(Hello.MaxBuildFiles, h.BuildFiles.Length);
        }

        [Test]
        public static void Msg_Hello_OverTheCaps_Throws()
        {
            Check.True(Rejected(MsgType.Hello, HelloBytes(files: Hello.MaxBuildFiles + 1)).Message.Contains("too many build files"), "file count");
            Rejected(MsgType.Hello, HelloBytes(hash: Hello.MaxHashBytes + 1));
            Rejected(MsgType.Hello, HelloBytes(files: 1, fileName: Hello.MaxTextBytes + 1));
            Rejected(MsgType.Hello, HelloBytes(name: Hello.MaxTextBytes + 1));
            Rejected(MsgType.Hello, HelloBytes(password: Hello.MaxTextBytes + 1));
            // a forged count with nothing behind it is refused before anything is sized from it
            Rejected(MsgType.Hello, Payload(w => { w.Write(Protocol.Version); Str(w, 0); w.Write((ushort)65535); }));
        }

        [Test]
        public static void Msg_PlayerCount_OverTheCap_Throws()
        {
            Check.True(Rejected(MsgType.PlayerList, new byte[] { 0xFF, 0xFF }).Message.Contains("too many players"), "list");
            Rejected(MsgType.Welcome, Payload(w => { Str(w, 1); w.Write((byte)1); w.Write((ushort)65535); }));
        }

        [Test]
        public static void Msg_Hello_EveryTruncation_Throws()
        {
            var full = MessageCodec.ToPayload(new Hello(1, "abc", new[] { new BuildFile("GameAssembly.dll", "00") }, "Kai", "pw"));
            for (int n = 0; n < full.Length; n++) Rejected(MsgType.Hello, full.Take(n).ToArray());
        }

        [Test]
        public static void Msg_OverlongUtf8_Throws()
        {
            Rejected(MsgType.Bye, new byte[] { 2, 0, 0xC0, 0xAF }); // "/" in two bytes
            Rejected(MsgType.Bye, new byte[] { 3, 0, 0xED, 0xA0, 0x80 }); // a lone surrogate
        }

        [Test]
        public static void Frame_LowerLimit_AndFaultedReaderKeepsThrowing()
        {
            var r = new FrameReader { MaxLength = 100 };
            r.Feed(FrameCodec.Encode(MsgType.Ping, 1, 0, new byte[90]));
            Check.True(r.TryRead(out _), "exactly at the limit");
            Check.Throws<FrameException>(() => r.Feed(FrameCodec.Encode(MsgType.Ping, 2, 0, new byte[91])));
            Check.Throws<FrameException>(() => r.Feed(new byte[] { 0 }));
            Check.Throws<FrameException>(() => r.TryRead(out _));
        }

        [Test]
        public static void Frame_BadSecondFrame_FirstStillReadable()
        {
            var good = FrameCodec.Encode(MsgType.Ping, 1, 0, new byte[8]);
            var bytes = good.Concat(new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }).ToArray();
            var r = new FrameReader();
            r.Feed(bytes);
            Check.Throws<FrameException>(() => { if (r.TryRead(out _)) r.TryRead(out _); });
        }

        [Test]
        public static void JoinRules_VersionMismatch_DetailIsBounded()
        {
            var theirs = Enumerable.Range(0, 250).Select(i => new BuildFile(i.ToString("000") + new string('x', 65000), "00")).ToArray();
            var hello = new Hello(Protocol.Version, "other", theirs, "Kai", "");
            var ctx = new HostRulesContext("H", new[] { new BuildFile("GameAssembly.dll", "aa") }, "", 1, false, new[] { "Host" });
            var (reason, detail) = JoinRules.Check(hello, ctx);
            Check.Equal(RefuseReason.VersionMismatch, reason!.Value);
            Check.True(detail.Length < JoinRules.MaxDetailChars + 200, "detail length " + detail.Length);
            Check.True(detail.Contains(" more"), "says how many files were left out: " + detail.Substring(detail.Length - 40));
            MessageCodec.ToPayload(new Refuse(reason.Value, detail)); // must encode
        }

        [Test]
        public static void JoinRules_VersionMismatch_ManyShortNames_NamesTheRest()
        {
            var theirs = Enumerable.Range(0, 30).Select(i => new BuildFile("m" + i.ToString("00") + ".dll", "00")).ToArray();
            var ctx = new HostRulesContext("H", Array.Empty<BuildFile>(), "", 1, false, new[] { "Host" });
            var (_, detail) = JoinRules.Check(new Hello(Protocol.Version, "other", theirs, "Kai", ""), ctx);
            Check.True(detail.StartsWith("m00.dll, m01.dll, "), detail);
            Check.True(detail.EndsWith("m19.dll, " + UserText.MoreFiles(10)), detail);
        }

        [Test]
        public static void TextLimit_NeverSplitsSurrogates_AndOneLine()
        {
            string s = "a\U0001F33Bb"; // a, surrogate pair, b
            string c = TextLimit.Cap(s, 2);
            Check.True(c.StartsWith("a...[cut "), c);
            Check.Equal("a?b?c", TextLimit.OneLine("a\nb\u0000c", 100));
            Check.Equal("abc", TextLimit.Cap("abc", 3));
        }

        static string TempDir()
        {
            var d = Path.Combine(Path.GetTempPath(), "fmp_hostile_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(d);
            return d;
        }

        [Test]
        public static void Log_LongMessageAndData_AreCut()
        {
            var dir = TempDir();
            var log = new MpLog();
            try
            {
                log.Configure(dir, "Kai", LogLevel.Info, () => DateTime.Now, () => -1, () => 0, () => 0);
                log.Info(LogCat.NET, new string('m', 5_000_000), new { big = new string('d', 5_000_000) });
                log.Flush();
                var e = log.SnapshotRing().Single();
                Check.True(e.Message.Length < MpLog.MaxMessageChars + 100, "message " + e.Message.Length);
                Check.True(e.DataJson!.Length < 100, "data replaced: " + e.DataJson.Length);
                long written = new DirectoryInfo(dir).GetFiles().Sum(f => f.Length);
                Check.True(written < 64 * 1024, "bytes on disk " + written);
            }
            finally { log.Dispose(); try { Directory.Delete(dir, true); } catch { } }
        }

        [Test]
        public static void Ring_CapsEntriesAndChars()
        {
            var t0 = new DateTime(2026, 12, 2);
            LogEntry E(string m) => new LogEntry(t0, 0, 0, 0, LogCat.NET, LogLevel.Info, m, null);

            var byCount = new RingBuffer(TimeSpan.FromSeconds(30), maxEntries: 3);
            int dropped = 0;
            for (int i = 0; i < 5; i++) dropped += byCount.Add(E("m" + i));
            Check.Equal(2, dropped);
            Check.Equal("m2,m3,m4", string.Join(",", byCount.Snapshot().Select(x => x.Message)));

            var bySize = new RingBuffer(TimeSpan.FromSeconds(30), maxEntries: 1000, maxChars: 1000);
            for (int i = 0; i < 10; i++) bySize.Add(E(new string('x', 400)));
            Check.Equal(2, bySize.Snapshot().Count);
        }

        [Test]
        public static void Log_RingCapHit_IsLogged_Throttled()
        {
            var clock = new DateTime(2026, 12, 2);
            var dir = TempDir();
            var log = new MpLog();
            try
            {
                log.Configure(dir, "Kai", LogLevel.Info, () => clock, () => -1, () => 0, () => 0);
                var notes = new List<LogEntry>();
                log.Written += e => { if (e.Message.StartsWith("limit hit (log ring)")) notes.Add(e); };
                string big = new string('x', 8000);
                for (int i = 0; i < 2000; i++) log.Trace(LogCat.NET, big); // far over the ring's character cap
                Check.Equal(1, notes.Count, "one report per interval");
                Check.Equal(LogLevel.Warn, notes[0].Level);
                clock = clock.AddSeconds(11);
                log.Trace(LogCat.NET, big);
                for (int i = 0; i < 600; i++) log.Trace(LogCat.NET, big);
                Check.Equal(2, notes.Count, "again after the interval");
                Check.True(log.SnapshotRing().Sum(e => (long)e.Message.Length) <= 4_100_000, "ring stays bounded");
            }
            finally { log.Dispose(); try { Directory.Delete(dir, true); } catch { } }
        }
    }
}

namespace FusionMP.Core.Tests
{
    public static class LimitLogTests
    {
        [Test]
        public static void LimitLog_NeverThrows_FirstThenOnePerInterval()
        {
            // network threads call it: even a broken clock must not escape
            new FusionMP.Core.Logging.LimitLog(new FusionMP.Core.Logging.MpLog(), () => throw new System.InvalidOperationException()).Hit("x", "y");

            long now = 0;
            var log = new FusionMP.Core.Logging.MpLog();
            var limits = new FusionMP.Core.Logging.LimitLog(log, () => now);
            for (int i = 0; i < 100; i++) limits.Hit("frame rate", "conn=1");
            Check.Equal(1, log.SnapshotRing().Count);
            now = 10_000;
            limits.Hit("frame rate", "conn=2");
            var lines = log.SnapshotRing();
            Check.Equal(2, lines.Count);
            Check.True(lines[1].Message.Contains("99 more since the last report"), lines[1].Message);
        }
    }
}
