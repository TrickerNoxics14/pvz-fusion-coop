using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    // The host's limits against broken or hostile peers (loopback TCP).
    public static partial class SessionTests
    {
        static int Count(MpLog log, string text) => log.SnapshotRing().Count(e => e.Message.Contains(text));

        // A raw client with no JoinSession behind it: it sends exactly what the test tells it to.
        sealed class RawPeer : IDisposable
        {
            public readonly JoinClient Client;
            public readonly List<NetEvent> Events = new List<NetEvent>();
            readonly Rig _rig;

            public RawPeer(Rig rig)
            {
                _rig = rig;
                Client = new JoinClient(rig.Clock);
                Client.BeginConnect("127.0.0.1", rig.Host.Port, TimeSpan.FromSeconds(3));
                var sw = Stopwatch.StartNew();
                while (Client.Conn == null && sw.ElapsedMilliseconds < 3000) Thread.Sleep(1);
                Check.True(Client.Conn != null, "raw peer connected");
            }

            public void Send(IMessage m) => Client.Conn!.Send(m, 0);
            public bool Closed() { Client.Drain(Events); return Events.Any(e => e is Closed); }
            public bool Got(MsgType t) { Client.Drain(Events); return Events.Any(e => e is Received r && r.Frame.Type == t); }
            public void Join(string name)
            {
                Send(new Hello(Protocol.Version, Hash, Files, name, ""));
                _rig.Pump(() => Got(MsgType.Welcome), name + " welcomed");
            }
            public void Dispose() => Client.Dispose();
        }

        static bool EndOfStream(Socket s, int timeoutMs = 3000)
        {
            s.ReceiveTimeout = timeoutMs;
            var buf = new byte[4096];
            try { while (true) if (s.Receive(buf) <= 0) return true; }
            catch (SocketException ex) { return ex.SocketErrorCode != SocketError.TimedOut; }
        }

        static Socket RawSocket(Rig rig)
        {
            var s = new Socket(SocketType.Stream, ProtocolType.Tcp);
            s.Connect(IPAddress.Loopback, rig.Host.Port);
            return s;
        }

        [Test]
        public static void HostSession_OversizedHello_Dropped_NothingHugeKept()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            using var s = RawSocket(rig);
            // The finding's attack: one frame of megabytes before any Hello was accepted.
            var frame = FrameCodec.Encode(MsgType.Hello, 1, 0, new byte[1024 * 1024]);
            try { s.Send(frame); } catch (SocketException) { }
            Check.True(EndOfStream(s), "host closed it");
            rig.Pump(() => Has(rig.HostLog, "limit hit (bad frame)"), "limit logged");
            rig.Pump(() => true, "tick");
            Check.True(rig.HostLog.SnapshotRing().All(e => e.Message.Length < 1000), "no huge line");
            Check.Equal(2, rig.Host.Players.Count);
            Check.Equal(JoinState.InLobby, a.State);
        }

        [Test]
        public static void HostSession_HelloWithTooManyFiles_Dropped()
        {
            using var rig = new Rig();
            using var p = new RawPeer(rig);
            var files = Enumerable.Range(0, Hello.MaxBuildFiles + 1).Select(i => new BuildFile("f" + i, "00")).ToArray();
            p.Send(new Hello(Protocol.Version, "other", files, "X", ""));
            rig.Pump(() => p.Closed(), "closed");
            rig.Pump(() => Has(rig.HostLog, "too many build files"), "reason logged");
            Check.Equal(1, rig.Host.Players.Count);
        }

        [Test]
        public static void HostSession_SecondFrameBeforeHelloAnswered_Closed_NoPong()
        {
            using var rig = new Rig();
            using var p = new RawPeer(rig);
            p.Send(new Hello(Protocol.Version, Hash, Files, "X", ""));
            p.Send(new Ping(1)); // not allowed to queue anything more before the answer
            var sw = Stopwatch.StartNew(); // do not tick: the reader thread has to act alone
            while (sw.ElapsedMilliseconds < 3000 && !p.Closed()) Thread.Sleep(2);
            Check.True(p.Closed(), "closed by the reader thread");
            Check.True(!p.Got(MsgType.Pong), "no Pong before the Hello was accepted");
            Check.True(Has(rig.HostLog, "limit hit (frames before Hello was accepted)"), "logged");
            rig.Pump(() => rig.Host.Players.Count == 1 && Has(rig.HostLog, "drop conn="), "host forgets it");
        }

        [Test]
        public static void HostSession_ByeBeforeWelcome_IsALeaveNotAnError()
        {
            using var rig = new Rig();
            using var p = new RawPeer(rig);
            p.Send(new Hello(Protocol.Version, Hash, Files, "Early", ""));
            p.Send(new Bye("changed my mind"));
            rig.Pump(() => Has(rig.HostLog, "left: changed my mind"), "logged as a leave");
            Check.Equal(1, rig.Host.Players.Count);
            Check.True(!Has(rig.HostLog, "limit hit"), "no limit hit");

            using var q = new RawPeer(rig);
            q.Send(new Bye("never said hello"));
            rig.Pump(() => Has(rig.HostLog, "left before Hello: never said hello"), "bye before hello");
        }

        [Test]
        public static void HostSession_ConnectionCap_ClosesExtras()
        {
            using var rig = new Rig(limits: new HostLimits { MaxConnections = 3 });
            var socks = new List<Socket>();
            try
            {
                for (int i = 0; i < 3; i++) socks.Add(RawSocket(rig));
                rig.Pump(() => Count(rig.HostLog, "accepted conn=") == 3, "three accepted");
                for (int i = 0; i < 4; i++) socks.Add(RawSocket(rig));
                for (int i = 3; i < 7; i++) Check.True(EndOfStream(socks[i]), "extra " + i + " closed at accept");
                Check.Equal(3, Count(rig.HostLog, "accepted conn="), "no more accepted");
                Check.Equal(1, Count(rig.HostLog, "limit hit (connections)"), "logged once, throttled");
            }
            finally { foreach (var s in socks) s.Dispose(); }
        }

        [Test]
        public static void HostSession_AcceptRate_Limited()
        {
            using var rig = new Rig(limits: new HostLimits { AcceptBurst = 2, AcceptPerSecond = 1 });
            using var a = RawSocket(rig);
            using var b = RawSocket(rig);
            rig.Pump(() => Count(rig.HostLog, "accepted conn=") == 2, "two accepted");
            using var c = RawSocket(rig);
            Check.True(EndOfStream(c), "third closed");
            Check.True(Has(rig.HostLog, "limit hit (accept rate)"), "logged");
            rig.Advance(1000);
            using var d = RawSocket(rig);
            rig.Pump(() => Count(rig.HostLog, "accepted conn=") == 3, "refilled after a second");
        }

        [Test]
        public static void HostSession_FrameFlood_DropsOnlyThatPeer()
        {
            using var rig = new Rig(limits: new HostLimits { FrameBurst = 20 });
            var a = rig.Join("Ann");
            using var p = new RawPeer(rig);
            p.Join("Flood");
            for (int i = 0; i < 100; i++) p.Send(new SetReady(i % 2 == 0));
            rig.Pump(() => p.Closed() && rig.Host.Players.Count == 2, "flooder dropped");
            Check.True(Has(rig.HostLog, "limit hit (frame rate)"), "logged");
            Check.Equal(JoinState.InLobby, a.State);
            Agree(rig, "after flood", a);
        }

        [Test]
        public static void HostSession_ReceiveQueueCap_WhileGameThreadStalls()
        {
            using var rig = new Rig(limits: new HostLimits { MaxQueuedFrames = 10 });
            using var p = new RawPeer(rig);
            p.Join("Busy");
            for (int i = 0; i < 60; i++) p.Send(new SetReady(i % 2 == 0));
            var sw = Stopwatch.StartNew(); // no Tick: the queue only grows
            while (sw.ElapsedMilliseconds < 3000 && !p.Closed()) Thread.Sleep(2);
            Check.True(p.Closed(), "closed without a Tick");
            Check.True(Has(rig.HostLog, "limit hit (receive queue)"), "logged");
            rig.Pump(() => rig.Host.Players.Count == 1, "dropped once ticking resumes");
        }

        [Test]
        public static void HostSession_WorkPerTick_IsBounded_NothingLost()
        {
            using var rig = new Rig(limits: new HostLimits { MaxEventsPerTick = 8 });
            using var p = new RawPeer(rig);
            p.Join("Busy");
            for (int i = 1; i <= 41; i++) p.Send(new SetReady(i % 2 == 1)); // ends ready
            Thread.Sleep(300);
            int before = Count(rig.HostLog, "ready change");
            rig.Host.Tick();
            int one = Count(rig.HostLog, "ready change") - before;
            Check.True(one > 0 && one <= 8, "changes in one tick: " + one);
            Check.True(Has(rig.HostLog, "limit hit (events per tick)"), "logged");
            rig.Pump(() => Count(rig.HostLog, "ready change") - before == 41, "all handled over later ticks");
            Check.True(rig.Host.Players[1].Ready, "last value wins");
        }

        [Test]
        public static void HostSession_RefusalClosers_AreBounded()
        {
            using var rig = new Rig("secret", limits: new HostLimits { MaxRefusalClosers = 0 });
            using var p = new RawPeer(rig);
            p.Send(new Hello(Protocol.Version, Hash, Files, "X", "wrong"));
            rig.Pump(() => p.Closed(), "closed at once");
            Check.True(Has(rig.HostLog, "limit hit (refusal closers)"), "logged");
        }

        // What lobby_4p.py step 5 does against a full lobby, with the default limits.
        [Test]
        public static void HostSession_DefaultLimits_FullLobby_FifthPlayerAndRandomBytes()
        {
            using var rig = new Rig();
            var a = rig.Join("A"); var b = rig.Join("B"); var c = rig.Join("C");
            var d = rig.Join("D"); var f = rig.Join("F");
            var rnd = new Random(7);
            for (int run = 0; run < 3; run++)
            {
                using var fifth = new RawPeer(rig);
                fifth.Send(new Hello(Protocol.Version, Hash, Array.Empty<BuildFile>(), "Eve", ""));
                rig.Pump(() => fifth.Got(MsgType.Refuse), "fifth refused");
                var refuse = (Refuse)MessageCodec.Decode(fifth.Events.OfType<Received>().First().Frame);
                Check.Equal(RefuseReason.SessionFull, refuse.Reason);

                using var garbage = RawSocket(rig);
                var data = new byte[64];
                rnd.NextBytes(data);
                if (run == 1) { data[0] = 40; data[1] = 0; data[2] = 0; data[3] = 0; } // a plausible length
                if (run == 2) { data[0] = 200; data[1] = 0; data[2] = 0; data[3] = 0; } // never completes
                garbage.Send(data);
                var sw = Stopwatch.StartNew();
                bool closed = false;
                var th = new Thread(() => { closed = EndOfStream(garbage, 8000); }) { IsBackground = true };
                th.Start();
                while (th.IsAlive && sw.ElapsedMilliseconds < 10_000)
                {
                    rig.Tick();
                    if (sw.ElapsedMilliseconds > 300) rig.Advance(50); // lets the 5 s no-Hello limit run on the fake clock
                    Thread.Sleep(5);
                }
                Check.True(closed, "random bytes dropped, run " + run);
                Agree(rig, "after run " + run, a, b, c, d, f);
                Check.Equal(6, rig.Host.Players.Count);
            }
        }
    }
}
