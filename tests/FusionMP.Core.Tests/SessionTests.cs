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
    public static partial class SessionTests
    {
        const string Hash = "HASH";
        static readonly BuildFile[] Files = { new BuildFile("GameAssembly.dll", "aa") };

        sealed class Rig : IDisposable
        {
            long _t = 1000;
            public readonly Func<long> Clock;
            public readonly HostSession Host;
            public readonly List<JoinSession> Joiners = new List<JoinSession>();
            public readonly MpLog HostLog = new MpLog();
            public readonly MpLog JoinLog = new MpLog();

            public Rig(string password = "", bool realClock = false, HostLimits? limits = null)
            {
                Clock = realClock ? (Func<long>)(() => Environment.TickCount64) : () => Interlocked.Read(ref _t);
                Host = new HostSession("Host", password, Hash, Files, Clock, HostLog, limits);
                Check.True(Host.Start(0) == null, "host start");
            }

            public void Advance(long ms) => Interlocked.Add(ref _t, ms);

            public JoinSession NewJoiner(string name, string password = "", string hash = Hash, BuildFile[]? files = null)
            {
                var j = new JoinSession(name, password, hash, files ?? Files, Clock, JoinLog);
                Joiners.Add(j);
                j.Begin("127.0.0.1", Host.Port);
                return j;
            }

            public void Tick() { Host.Tick(); foreach (var j in Joiners.ToArray()) j.Tick(); }

            public void Pump(Func<bool> done, string what, int timeoutMs = 5000)
            {
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < timeoutMs)
                {
                    Tick();
                    if (done()) return;
                    Thread.Sleep(2);
                }
                throw new CheckFailedException("timeout waiting for: " + what);
            }

            public JoinSession Join(string name)
            {
                var j = NewJoiner(name);
                Pump(() => j.State == JoinState.InLobby, name + " in lobby");
                return j;
            }

            public void Dispose()
            {
                foreach (var j in Joiners) j.Dispose();
                Host.Stop("test over");
            }
        }

        static string Names(IReadOnlyList<PlayerEntry> l) => string.Join(",", l.Select(p => p.Id + ":" + p.Name + (p.Ready ? "*" : "")));

        static bool Has(MpLog log, string text) => log.SnapshotRing().Any(e => e.Message.Contains(text));

        static void Agree(Rig rig, string what, params JoinSession[] js)
        {
            string host = Names(rig.Host.Players);
            rig.Pump(() => js.All(j => Names(j.Players) == host), what + ": lists agree with host");
            foreach (var j in js) Check.Equal(host, Names(j.Players), what);
        }

        [Test]
        public static void HostSession_FourPlayers_ListMatchesEverywhere()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann"); var b = rig.Join("Bob"); var c = rig.Join("Cy");
            rig.Pump(() => new[] { a, b, c }.All(j => j.Players.Count == 4), "lists of 4");
            string expected = "0:Host,1:Ann,2:Bob,3:Cy";
            Check.Equal(expected, Names(rig.Host.Players));
            foreach (var j in new[] { a, b, c }) Check.Equal(expected, Names(j.Players));
            Check.Equal(1, (int)a.MyId); Check.Equal(3, (int)c.MyId);
            Check.True(a.SessionId.Length > 0 && a.SessionId == rig.Host.SessionId, "session id");
        }

        [Test]
        public static void HostSession_SeventhRefusedFull()
        {
            using var rig = new Rig();
            rig.Join("A"); rig.Join("B"); rig.Join("C"); rig.Join("D"); rig.Join("F");
            var e = rig.NewJoiner("E");
            rig.Pump(() => e.State == JoinState.Refused, "refused");
            Check.Equal(UserText.Refused(RefuseReason.SessionFull, ""), e.StatusText);
            Check.Equal(6, rig.Host.Players.Count);
        }

        [Test]
        public static void HostSession_WrongPassword_Refused()
        {
            using var rig = new Rig("secret");
            var j = rig.NewJoiner("A", "nope");
            rig.Pump(() => j.State == JoinState.Refused, "refused");
            Check.Equal("Wrong password.", j.StatusText);
            Check.Equal(1, rig.Host.Players.Count);
            var ok = rig.NewJoiner("B", "secret");
            rig.Pump(() => ok.State == JoinState.InLobby, "right password joins");
        }

        [Test]
        public static void HostSession_NameTaken_AndVersionMismatch()
        {
            using var rig = new Rig();
            var a = rig.NewJoiner("hOST");
            rig.Pump(() => a.State == JoinState.Refused, "name taken");
            Check.Equal(UserText.Refused(RefuseReason.NameTaken, "hOST"), a.StatusText);
            var v = rig.NewJoiner("V", hash: "OTHER", files: new[] { new BuildFile("GameAssembly.dll", "aa"), new BuildFile("Extra.dll", "cc") });
            rig.Pump(() => v.State == JoinState.Refused, "version mismatch");
            Check.Equal(UserText.Refused(RefuseReason.VersionMismatch, "Extra.dll"), v.StatusText);
        }

        [Test]
        public static void HostSession_SetReady_PropagatesToAll()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann"); var b = rig.Join("Bob");
            a.SetReady(true);
            rig.Host.SetReady(true);
            rig.Pump(() => Names(a.Players) == "0:Host*,1:Ann*,2:Bob" && Names(b.Players) == "0:Host*,1:Ann*,2:Bob", "ready propagated");
            Check.Equal("0:Host*,1:Ann*,2:Bob", Names(rig.Host.Players));
        }

        [Test]
        public static void HostSession_GarbageBytes_DropsOnlyThatPeer()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann"); var b = rig.Join("Bob");
            using var raw = new Socket(SocketType.Stream, ProtocolType.Tcp);
            raw.Connect(IPAddress.Loopback, rig.Host.Port);
            raw.Send(Enumerable.Repeat((byte)0xFF, 64).ToArray());
            raw.ReceiveTimeout = 4000;
            int got = -1;
            var th = new Thread(() => { try { got = raw.Receive(new byte[16]); } catch { got = 0; } });
            th.Start();
            rig.Pump(() => !th.IsAlive, "garbage socket closed");
            Check.Equal(0, got);
            Check.Equal(3, rig.Host.Players.Count);
            Check.True(a.State == JoinState.InLobby && b.State == JoinState.InLobby, "others still in lobby");
        }

        [Test]
        public static void HostSession_HelloTwice_Dropped()
        {
            using var rig = new Rig();
            var cl = new JoinClient(rig.Clock);
            try
            {
                cl.BeginConnect("127.0.0.1", rig.Host.Port, TimeSpan.FromSeconds(3));
                var evs = new List<NetEvent>();
                rig.Pump(() => { cl.Drain(evs); return evs.Any(e => e is Connected); }, "connected");
                var hello = new Hello(Protocol.Version, Hash, Files, "Raw", "");
                cl.Conn!.Send(hello, 0);
                rig.Pump(() => rig.Host.Players.Count == 2, "raw joined");
                cl.Conn!.Send(hello, 0);
                rig.Pump(() => rig.Host.Players.Count == 1, "raw dropped for second Hello");
            }
            finally { cl.Dispose(); }
        }

        [Test]
        public static void HostSession_PingBeforeHello_Dropped()
        {
            using var rig = new Rig();
            var cl = new JoinClient(rig.Clock);
            try
            {
                cl.BeginConnect("127.0.0.1", rig.Host.Port, TimeSpan.FromSeconds(3));
                var evs = new List<NetEvent>();
                rig.Pump(() => { cl.Drain(evs); return evs.Any(e => e is Connected); }, "connected");
                cl.Conn!.Send(new Ping(1), 0);
                rig.Pump(() => { cl.Drain(evs); return evs.Any(e => e is Closed); }, "closed after Ping before Hello");
            }
            finally { cl.Dispose(); }
        }

        [Test]
        public static void HostSession_NoHelloIn5s_Drops()
        {
            using var rig = new Rig();
            var cl = new JoinClient(rig.Clock);
            try
            {
                cl.BeginConnect("127.0.0.1", rig.Host.Port, TimeSpan.FromSeconds(3));
                var evs = new List<NetEvent>();
                rig.Pump(() => { cl.Drain(evs); return evs.Any(e => e is Connected); }, "connected");
                Thread.Sleep(50); rig.Host.Tick();
                rig.Advance(4900); rig.Host.Tick(); Thread.Sleep(100); cl.Drain(evs);
                Check.True(!evs.Any(e => e is Closed), "must still be open at 4.9 s");
                rig.Advance(100);
                rig.Pump(() => { cl.Drain(evs); return evs.Any(e => e is Closed); }, "dropped at 5 s");
            }
            finally { cl.Dispose(); }
        }

        [Test]
        public static void HostSession_SilentPeer_LostAfter5s()
        {
            using var rig = new Rig();
            var cl = new JoinClient(rig.Clock);
            try
            {
                cl.BeginConnect("127.0.0.1", rig.Host.Port, TimeSpan.FromSeconds(3));
                var evs = new List<NetEvent>();
                rig.Pump(() => { cl.Drain(evs); return evs.Any(e => e is Connected); }, "connected");
                cl.Conn!.Send(new Hello(Protocol.Version, Hash, Files, "Quiet", ""), 0);
                rig.Pump(() => rig.Host.Players.Count == 2, "joined");
                rig.Advance(4900); rig.Host.Tick();
                Check.Equal(2, rig.Host.Players.Count);
                rig.Advance(100); rig.Host.Tick();
                Check.Equal(1, rig.Host.Players.Count);
            }
            finally { cl.Dispose(); }
        }

        [Test]
        public static void HostSession_PortInUse_ReportsText()
        {
            using var blocker = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            blocker.Bind(new IPEndPoint(IPAddress.Any, 0));
            blocker.Listen(1);
            int port = ((IPEndPoint)blocker.LocalEndPoint!).Port;
            using var h = new HostSession("Host", "", Hash, Files, () => 0, new MpLog());
            Check.Equal(UserText.PortInUse(port), h.Start(port));
        }

        [Test]
        public static void HostSession_IdsReused()
        {
            using var rig = new Rig();
            var a = rig.Join("A"); var b = rig.Join("B"); var c = rig.Join("C");
            Check.Equal(2, (int)b.MyId);
            b.Leave();
            rig.Pump(() => rig.Host.Players.Count == 3, "B gone");
            Check.Equal("0:Host,1:A,3:C", Names(rig.Host.Players));
            var d = rig.Join("D");
            Check.Equal(2, (int)d.MyId);
        }

        [Test]
        public static void JoinSession_Unreachable_ReportsText()
        {
            int port;
            using (var s = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
            {
                s.Bind(new IPEndPoint(IPAddress.Loopback, 0));
                port = ((IPEndPoint)s.LocalEndPoint!).Port;
            }
            var log = new MpLog();
            using var j = new JoinSession("A", "", Hash, Files, () => Environment.TickCount64, log);
            j.Begin("127.0.0.1", port);
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && j.State == JoinState.Connecting) { j.Tick(); Thread.Sleep(5); }
            Check.Equal(UserText.Unreachable("127.0.0.1", port), j.StatusText);
            Check.Equal(JoinState.Lost, j.State);
        }

        [Test]
        public static void JoinSession_HostStops_StateLost_Text()
        {
            using var rig = new Rig();
            var a = rig.Join("A");
            rig.Host.Stop("closing");
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && a.State != JoinState.Lost) { a.Tick(); Thread.Sleep(2); }
            Check.Equal(JoinState.Lost, a.State);
            Check.Equal(UserText.HostLost, a.StatusText);
        }


        [Test]
        public static void JoinSession_ClockSync_HasSampleAfterPing()
        {
            using var rig = new Rig();
            var a = rig.Join("A");
            rig.Pump(() => { rig.Advance(1); return a.Clock.HasSample; }, "clock sample");
            Check.True(a.Clock.HasSample, "has sample");
        }

        [Test]
        public static void HostSession_InLevel_RefusesLevelRunning()
        {
            using var rig = new Rig();
            rig.Host.InLevel = true;
            var j = rig.NewJoiner("A");
            rig.Pump(() => j.State == JoinState.Refused, "refused");
            Check.Equal(UserText.Refused(RefuseReason.LevelRunning, ""), j.StatusText);
        }

        // A host that welcomes a joiner and then goes completely silent (no Pong, no Bye).
        sealed class SilentHost : IDisposable
        {
            public readonly HostServer Server;
            public SilentHost(Func<long> clock) { Server = new HostServer(clock); Server.Start(0); }
            public void Welcome(JoinSession j, Func<bool> tickAll)
            {
                var evs = new List<NetEvent>();
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 5000)
                {
                    Server.Drain(evs);
                    foreach (var r in evs.OfType<Received>().Where(r => r.Frame.Type == MsgType.Hello).ToList())
                    { Server.Get(r.ConnId)!.Send(new Welcome("S-1", 1, new[] { new PlayerEntry(0, "Host", false), new PlayerEntry(1, "A", false) }), 0); evs.Clear(); }
                    j.Tick();
                    if (j.State == JoinState.InLobby) return;
                    Thread.Sleep(2);
                }
                throw new CheckFailedException("silent host: joiner never reached lobby");
            }
            public void Dispose() => Server.Dispose();
        }

        [Test]
        public static void JoinSession_HostSilent_LostAfter5s()
        {
            long t = 1000; Func<long> clock = () => Interlocked.Read(ref t);
            var log = new MpLog();
            using var host = new SilentHost(clock);
            using var a = new JoinSession("A", "", Hash, Files, clock, log);
            a.Begin("127.0.0.1", host.Server.Port);
            host.Welcome(a, () => true);
            Interlocked.Add(ref t, 4900); a.Tick();
            Check.Equal(JoinState.InLobby, a.State);
            Interlocked.Add(ref t, 100); a.Tick();
            Check.Equal(JoinState.Lost, a.State);
            Check.Equal(UserText.HostLost, a.StatusText);
            Check.True(Has(log, "lost connection (no Bye)"), "log says no Bye");
        }

        [Test]
        public static void JoinSession_HostKilled_NoBye_Logged()
        {
            var log = new MpLog();
            using var host = new SilentHost(() => Environment.TickCount64);
            using var a = new JoinSession("A", "", Hash, Files, () => Environment.TickCount64, log);
            a.Begin("127.0.0.1", host.Server.Port);
            host.Welcome(a, () => true);
            host.Server.Stop(); // abortive: no Bye
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && a.State != JoinState.Lost) { a.Tick(); Thread.Sleep(2); }
            Check.Equal(JoinState.Lost, a.State);
            Check.Equal(UserText.HostLost, a.StatusText);
            Check.True(Has(log, "lost connection (no Bye)"), "joiner log says no Bye");
            Check.True(!Has(log, "host said Bye"), "must not claim a Bye");
        }

        [Test]
        public static void HostSession_RefuseDoesNotBlockTick_AndPeerIsClosed()
        {
            using var rig = new Rig();
            var cl = new JoinClient(rig.Clock);
            try
            {
                cl.BeginConnect("127.0.0.1", rig.Host.Port, TimeSpan.FromSeconds(3));
                var evs = new List<NetEvent>();
                rig.Pump(() => { cl.Drain(evs); return evs.Any(e => e is Connected); }, "connected");
                cl.Conn!.Send(new Hello(Protocol.Version, Hash, Files, "X", "wrong-password-never-matches-and-peer-never-closes"), 0);
                // password is "" on the host, so this Hello is refused
                var sw = Stopwatch.StartNew();
                long worst = 0;
                var total = Stopwatch.StartNew();
                bool refuseSeen = false;
                while (total.ElapsedMilliseconds < 5000 && !refuseSeen)
                {
                    var one = Stopwatch.StartNew();
                    rig.Host.Tick();
                    worst = Math.Max(worst, one.ElapsedMilliseconds);
                    cl.Drain(evs);
                    refuseSeen = evs.Any(e => e is Received r && r.Frame.Type == MsgType.Refuse);
                    Thread.Sleep(1);
                }
                Check.True(refuseSeen, "client received Refuse");
                Check.True(worst < 20, "Tick blocked for " + worst + " ms");
                // the client never closes; the host must still close within ~600 ms
                sw.Restart();
                while (sw.ElapsedMilliseconds < 1500 && !evs.Any(e => e is Closed)) { rig.Host.Tick(); cl.Drain(evs); Thread.Sleep(2); }
                Check.True(evs.Any(e => e is Closed), "refused peer was closed");
                Check.True(sw.ElapsedMilliseconds < 700, "closed within ~600 ms, took " + sw.ElapsedMilliseconds);
            }
            finally { cl.Dispose(); }
        }

        [Test]
        public static void Session_NoTickFor7s_NobodyDropped()
        {
            using var rig = new Rig(realClock: true);
            var a = rig.Join("A"); var b = rig.Join("B"); var c = rig.Join("C");
            Agree(rig, "before", a, b, c);
            Thread.Sleep(7000); // nobody ticks: simulates a long level load on every machine
            rig.Tick(); rig.Tick();
            rig.Pump(() => true, "resume");
            Check.Equal(4, rig.Host.Players.Count);
            foreach (var j in new[] { a, b, c }) { Check.Equal(JoinState.InLobby, j.State); Check.True(j.Clock.HasSample, "clock sample"); }
            Agree(rig, "after", a, b, c);
            Check.True(!Has(rig.HostLog, "silent for 5 s"), "host dropped nobody for silence");
        }

        [Test]
        public static void Session_LiveOver6s_NobodyDropped_ClockHasSamples()
        {
            using var rig = new Rig(realClock: true);
            var a = rig.Join("A"); var b = rig.Join("B");
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 6500) { rig.Tick(); Thread.Sleep(5); }
            Check.Equal(3, rig.Host.Players.Count);
            foreach (var j in new[] { a, b }) { Check.Equal(JoinState.InLobby, j.State); Check.True(j.Clock.HasSample, "clock sample"); }
        }

        [Test]
        public static void Session_GracefulLeave_HostLogsLeft_NoByeNotLogged()
        {
            using var rig = new Rig();
            var a = rig.Join("A"); var b = rig.Join("B");
            a.Leave();
            rig.Pump(() => rig.Host.Players.Count == 2, "A removed");
            Check.True(Has(rig.HostLog, "left: player left"), "host logs 'left: <reason>'");
            Check.True(!Has(rig.HostLog, "lost connection (no Bye)"), "a leave is not a crash");
            Agree(rig, "after leave", b);
        }

        [Test]
        public static void Session_KilledJoiner_HostLogsNoBye()
        {
            using var rig = new Rig();
            var a = rig.Join("A"); var b = rig.Join("B");
            a.Dispose(); // abortive close, no Bye
            rig.Pump(() => rig.Host.Players.Count == 2, "A removed");
            Check.True(Has(rig.HostLog, "lost connection (no Bye)"), "host logs no-Bye loss");
            Check.True(!Has(rig.HostLog, "left: "), "not logged as a leave");
            Agree(rig, "after kill", b);
        }

        [Test]
        public static void Session_HostStop_JoinerLogsHostSaidBye()
        {
            using var rig = new Rig();
            var a = rig.Join("A");
            rig.Host.Stop("closing");
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && a.State != JoinState.Lost) { a.Tick(); Thread.Sleep(2); }
            Check.Equal(JoinState.Lost, a.State);
            Check.Equal(UserText.HostLost, a.StatusText);
            Check.True(Has(rig.JoinLog, "host said Bye: closing"), "joiner logs host said Bye with reason");
            Check.True(!Has(rig.JoinLog, "lost connection (no Bye)"), "not logged as a crash");
        }

        // Sends a RAW Hello (no JoinSession, so no client-side cleaning) and waits for Welcome or Refuse.
        static IMessage RawHello(Rig rig, List<JoinClient> keep, string name)
        {
            var cl = new JoinClient(rig.Clock);
            keep.Add(cl);
            cl.BeginConnect("127.0.0.1", rig.Host.Port, TimeSpan.FromSeconds(3));
            var evs = new List<NetEvent>();
            rig.Pump(() => { cl.Drain(evs); return evs.Any(e => e is Connected); }, "raw connected");
            cl.Conn!.Send(new Hello(Protocol.Version, Hash, Files, name, ""), 0);
            IMessage? answer = null;
            rig.Pump(() =>
            {
                cl.Drain(evs);
                foreach (var r in evs.OfType<Received>())
                {
                    if (r.Frame.Type == MsgType.Welcome || r.Frame.Type == MsgType.Refuse) { answer = MessageCodec.Decode(r.Frame); return true; }
                }
                return false;
            }, "answer to raw Hello for '" + name + "'");
            return answer!;
        }

        [Test]
        public static void HostSession_NameCleaning_EndToEnd()
        {
            using var rig = new Rig();
            var keep = new List<JoinClient>();
            try
            {
                string emoji = "\U0001F33B";
                Check.Equal("Kai", ((Welcome)RawHello(rig, keep, "  Kai  ")).Players.Single(p => p.Id == 1).Name);
                Check.Equal(new string('x', 16), ((Welcome)RawHello(rig, keep, new string('x', 40))).Players.Single(p => p.Id == 2).Name);
                Check.Equal(string.Concat(Enumerable.Repeat(emoji, 16)),
                    ((Welcome)RawHello(rig, keep, string.Concat(Enumerable.Repeat(emoji, 20)))).Players.Single(p => p.Id == 3).Name);
                Check.Equal("0:Host,1:Kai,2:" + new string('x', 16) + ",3:" + string.Concat(Enumerable.Repeat(emoji, 16)), Names(rig.Host.Players));

                RawHello(rig, keep, "four"); RawHello(rig, keep, "five");
                var full = (Refuse)RawHello(rig, keep, "Z");
                Check.Equal(RefuseReason.SessionFull, full.Reason);
            }
            finally { foreach (var c in keep) c.Dispose(); }

            using var rig2 = new Rig();
            var keep2 = new List<JoinClient>();
            try
            {
                Check.Equal("ab", ((Welcome)RawHello(rig2, keep2, "a\u0001\nb\t")).Players.Single(p => p.Id == 1).Name);
                Check.Equal("Player", ((Welcome)RawHello(rig2, keep2, "   ")).Players.Single(p => p.Id == 2).Name);
                var dupe = (Refuse)RawHello(rig2, keep2, "");   // cleans to "Player", already taken
                Check.Equal(RefuseReason.NameTaken, dupe.Reason);
                Check.Equal("Player", dupe.Detail);
                Check.Equal("植物大战僵尸", ((Welcome)RawHello(rig2, keep2, "植物大战僵尸")).Players.Single(p => p.Id == 3).Name);
            }
            finally { foreach (var c in keep2) c.Dispose(); }

            using var rig3 = new Rig();
            var keep3 = new List<JoinClient>();
            try
            {
                Check.Equal("Kai", ((Welcome)RawHello(rig3, keep3, "Kai")).Players.Single(p => p.Id == 1).Name);
                var r = (Refuse)RawHello(rig3, keep3, "kai");
                Check.Equal(RefuseReason.NameTaken, r.Reason);
                Check.Equal("kai", r.Detail);
                var h = (Refuse)RawHello(rig3, keep3, " HOST ");
                Check.Equal("HOST", h.Detail);
            }
            finally { foreach (var c in keep3) c.Dispose(); }
        }

        [Test]
        public static void HostSession_NameTaken_LowercaseVsExisting_DetailIsRequestedName()
        {
            using var rig = new Rig();
            var k = rig.Join("Kai");
            var dup = rig.NewJoiner("kai");
            rig.Pump(() => dup.State == JoinState.Refused, "refused");
            Check.Equal(UserText.Refused(RefuseReason.NameTaken, "kai"), dup.StatusText);
            Agree(rig, "after refusal", k);
        }

        [Test]
        public static void Session_ListsAgreeAfterEveryChange()
        {
            using var rig = new Rig();
            var a = rig.Join("A"); var b = rig.Join("B"); var c = rig.Join("C");
            Agree(rig, "4 players", a, b, c);
            var f1 = rig.Join("F1"); var f2 = rig.Join("F2");
            var e = rig.NewJoiner("E");
            rig.Pump(() => e.State == JoinState.Refused, "full refusal");
            Agree(rig, "after refusal", a, b, c, f1, f2);
            f1.Leave(); f2.Leave();
            rig.Pump(() => rig.Host.Players.Count == 4, "back to four");
            b.SetReady(true);
            rig.Pump(() => rig.Host.Players[2].Ready, "B ready on host");
            Agree(rig, "after ready", a, b, c);
            b.Leave();
            rig.Pump(() => rig.Host.Players.Count == 3, "B left");
            Agree(rig, "after leave", a, c);
            var d = rig.Join("D");
            Agree(rig, "after rejoin", a, c, d);
            rig.Host.SetReady(true);
            rig.Pump(() => Names(d.Players).StartsWith("0:Host*"), "host ready");
            Agree(rig, "after host ready", a, c, d);
        }
    }
}
