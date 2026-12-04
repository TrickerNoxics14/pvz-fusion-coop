using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using FusionMP.Core.Net;

namespace FusionMP.Core.Tests
{
    public static class TransportTests
    {
        static readonly Func<long> Clock = () => Environment.TickCount64;

        static List<NetEvent> Pump(Action<List<NetEvent>> drain, Func<List<NetEvent>, bool> done, int timeoutMs = 5000)
        {
            var all = new List<NetEvent>();
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                drain(all);
                if (done(all)) return all;
                Thread.Sleep(2);
            }
            throw new CheckFailedException("timeout waiting for events; got " + string.Join(", ", all.Take(10)));
        }

        static JoinClient ConnectClient(HostServer host, out List<NetEvent> evs)
        {
            var c = new JoinClient(Clock);
            c.BeginConnect("127.0.0.1", host.Port, TimeSpan.FromSeconds(3));
            evs = Pump(c.Drain, l => l.Any(e => e is Connected));
            return c;
        }

        [Test]
        public static void Transport_HostAndThreeClients_AllConnect()
        {
            using var host = new HostServer(Clock);
            host.Start(0);
            var clients = new List<JoinClient>();
            try
            {
                for (int i = 0; i < 3; i++) { clients.Add(ConnectClient(host, out _)); }
                var evs = Pump(host.Drain, l => l.Count(e => e is Connected) == 3);
                var ids = evs.OfType<Connected>().Select(e => e.ConnId).OrderBy(x => x).ToArray();
                Check.Equal("1,2,3", string.Join(",", ids));
                Check.True(host.Get(2) != null, "Get(2)");
                host.Broadcast(new Ping(5), 9, exceptConn: 2);
                var got = new int[4];
                for (int i = 0; i < 3; i++)
                {
                    if (i == 1) continue;
                    var r = Pump(clients[i].Drain, l => l.Any(e => e is Received));
                    got[i] = r.OfType<Received>().Count();
                }
                Thread.Sleep(100);
                var none = new List<NetEvent>();
                clients[1].Drain(none);
                Check.True(!none.Any(e => e is Received), "excepted conn got broadcast");
                Check.Equal(1, got[0]);
            }
            finally { foreach (var c in clients) c.Dispose(); }
        }

        [Test]
        public static void Transport_FramesArriveInOrder()
        {
            using var host = new HostServer(Clock);
            host.Start(0);
            using var client = ConnectClient(host, out _);
            Pump(host.Drain, l => l.Any(e => e is Connected));
            var conn = host.Get(1)!;
            for (int i = 0; i < 1000; i++) conn.Send(new Ping(i), (uint)i);
            var got = new List<NetEvent>();
            Pump(client.Drain, l => { got.AddRange(l); l.Clear(); return got.Count(e => e is Received) == 1000; });
            var frames = got.OfType<Received>().Select(r => r.Frame).ToList();
            for (int i = 0; i < 1000; i++)
            {
                Check.Equal((uint)(i + 1), frames[i].Seq, "seq");
                Check.Equal((uint)i, frames[i].HostTick, "tick");
            }
            Check.True(client.Conn!.BytesIn >= 1000 * 22, "byte counters");
        }

        [Test]
        public static void Transport_LargeFrame_1MB_Arrives()
        {
            using var host = new HostServer(Clock);
            host.Start(0);
            using var client = ConnectClient(host, out _);
            Pump(host.Drain, l => l.Any(e => e is Connected));
            var payload = new byte[1024 * 1024];
            new Random(1).NextBytes(payload);
            host.Get(1)!.SendPayload(MsgType.Ping, payload, 3);
            var r = Pump(client.Drain, l => l.Any(e => e is Received)).OfType<Received>().First();
            Check.Equal(payload.Length, r.Frame.Payload.Length);
            Check.True(payload.AsSpan().SequenceEqual(r.Frame.Payload), "payload mismatch");
        }

        [Test]
        public static void Transport_ConnectToClosedPort_FailsWithin5s()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            using var client = new JoinClient(Clock);
            var sw = Stopwatch.StartNew();
            client.BeginConnect("127.0.0.1", port, TimeSpan.FromSeconds(4));
            Check.True(sw.ElapsedMilliseconds < 50, "BeginConnect blocked " + sw.ElapsedMilliseconds + "ms");
            var evs = Pump(client.Drain, x => x.Any(e => e is Closed), 5000);
            var c = evs.OfType<Closed>().Single();
            Check.Equal(0, c.ConnId);
            Check.True(c.Reason.StartsWith("unreachable"), "reason: " + c.Reason);
        }

        [Test]
        public static void Transport_PortInUse_Throws()
        {
            using var a = new HostServer(Clock);
            a.Start(0);
            using var b = new HostServer(Clock);
            Check.Throws<SocketException>(() => b.Start(a.Port));
        }

        [Test]
        public static void Transport_GarbageBytes_ClosesThatConnOnly()
        {
            using var host = new HostServer(Clock);
            host.Start(0);
            using var good = ConnectClient(host, out _);
            using var raw = new Socket(SocketType.Stream, ProtocolType.Tcp);
            raw.Connect(IPAddress.Loopback, host.Port);
            var garbage = new byte[64];
            for (int i = 0; i < garbage.Length; i++) garbage[i] = 0xFF; // length 0xFFFFFFFF
            raw.Send(garbage);
            var evs = Pump(host.Drain, l => l.Any(e => e is Closed));
            var closed = evs.OfType<Closed>().Single();
            Check.True(closed.Reason.StartsWith("bad frame"), "reason: " + closed.Reason);
            var goodId = evs.OfType<Connected>().Select(e => e.ConnId).Except(new[] { closed.ConnId }).Single();
            host.Get(goodId)!.Send(new Ping(1), 1);
            Pump(good.Drain, l => l.Any(e => e is Received));
            good.Conn!.Send(new Ping(2), 2);
            var back = Pump(host.Drain, l => l.Any(e => e is Received r && r.ConnId == goodId));
            Check.True(host.Get(goodId) != null, "good conn alive");
        }

        [Test]
        public static void Transport_ClientDispose_HostSeesClosed()
        {
            using var host = new HostServer(Clock);
            host.Start(0);
            var client = ConnectClient(host, out _);
            Pump(host.Drain, l => l.Any(e => e is Connected));
            client.Dispose();
            var evs = Pump(host.Drain, l => l.Any(e => e is Closed));
            Check.Equal(1, evs.OfType<Closed>().Count());
            Check.True(host.Get(1) == null, "removed after Closed drained");
        }

        [Test]
        public static void Transport_Close_IsIdempotent_SendAfterCloseIsNoop()
        {
            using var host = new HostServer(Clock);
            host.Start(0);
            using var client = ConnectClient(host, out _);
            Pump(host.Drain, l => l.Any(e => e is Connected));
            var conn = host.Get(1)!;
            conn.Close("a"); conn.Close("b"); conn.Dispose();
            conn.Send(new Ping(1), 1);
            var evs = Pump(host.Drain, l => l.Any(e => e is Closed));
            Thread.Sleep(100);
            host.Drain(evs);
            Check.Equal(1, evs.OfType<Closed>().Count());
            Check.Equal("a", evs.OfType<Closed>().Single().Reason);
        }

        [Test]
        public static void Transport_Stop_ClosesAllConnections()
        {
            var host = new HostServer(Clock);
            host.Start(0);
            using var c1 = ConnectClient(host, out _);
            using var c2 = ConnectClient(host, out _);
            Pump(host.Drain, l => l.Count(e => e is Connected) == 2);
            host.Stop();
            Pump(c1.Drain, l => l.Any(e => e is Closed));
            Pump(c2.Drain, l => l.Any(e => e is Closed));
        }

        [Test]
        public static void Transport_LastHeardUsesInjectedClock()
        {
            long now = 1000;
            using var host = new HostServer(() => Interlocked.Read(ref now));
            host.Start(0);
            using var client = ConnectClient(host, out _);
            Pump(host.Drain, l => l.Any(e => e is Connected));
            var conn = host.Get(1)!;
            Check.Equal(1000L, conn.LastHeardMs);
            Interlocked.Exchange(ref now, 5000);
            client.Conn!.Send(new Ping(1), 1);
            Pump(host.Drain, l => l.Any(e => e is Received));
            Check.Equal(5000L, conn.LastHeardMs);
        }

        [Test]
        public static void Transport_SendQueueOverflow_ClosesWithoutBlocking()
        {
            using var host = new HostServer(Clock);
            host.Start(0);
            using var raw = new Socket(SocketType.Stream, ProtocolType.Tcp);
            raw.Connect(IPAddress.Loopback, host.Port); // never reads
            Pump(host.Drain, l => l.Any(e => e is Connected));
            var conn = host.Get(1)!;
            var payload = new byte[1024 * 1024];
            var all = new List<NetEvent>();
            long worst = 0;
            for (int i = 0; i < 80; i++)
            {
                var sw = Stopwatch.StartNew();
                conn.SendPayload(MsgType.Ping, payload, 1);
                worst = Math.Max(worst, sw.ElapsedMilliseconds);
            }
            Check.True(worst < 50, "Send blocked for " + worst + "ms");
            Pump(host.Drain, l => { all.AddRange(l); l.Clear(); return all.Any(e => e is Closed); });
            conn.SendPayload(MsgType.Ping, payload, 1); // no-op
            conn.Send(new Ping(1), 1);
            Thread.Sleep(100);
            host.Drain(all);
            var closed = all.OfType<Closed>().ToList();
            Check.Equal(1, closed.Count);
            Check.Equal("send queue overflow", closed[0].Reason);
        }

        [Test]
        public static void Transport_CloseRaces_ExactlyOneClosed_NoReceivedAfterClosed()
        {
            var rng = new Random(12345);
            for (int iter = 0; iter < 200; iter++)
            {
                var host = new HostServer(Clock);
                host.Start(0);
                var client = new JoinClient(Clock);
                try
                {
                    client.BeginConnect("127.0.0.1", host.Port, TimeSpan.FromSeconds(3));
                    var hostEvs = new List<NetEvent>();
                    var cliEvs = new List<NetEvent>();
                    var sw = Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 3000)
                    {
                        host.Drain(hostEvs); client.Drain(cliEvs);
                        if (hostEvs.Any(e => e is Connected) && cliEvs.Any(e => e is Connected)) break;
                        Thread.Sleep(1);
                    }
                    var hc = host.Get(1); var cc = client.Conn;
                    Check.True(hc != null && cc != null, "connect failed iter " + iter);
                    for (int k = 0; k < 5; k++) { cc!.Send(new Ping(k), 1); hc!.Send(new Ping(k), 1); }
                    int d1 = rng.Next(0, 300), d2 = rng.Next(0, 300), d3 = rng.Next(0, 300);
                    using var go = new ManualResetEventSlim(false);
                    Thread T(Action a, int spin) => new Thread(() => { go.Wait(); Thread.SpinWait(spin); a(); }) { IsBackground = true };
                    var ts = new[]
                    {
                        T(() => client.Dispose(), d1),
                        T(() => hc!.Close("local"), d2),
                        T(() => host.Stop(), d3),
                    };
                    foreach (var t in ts) t.Start();
                    go.Set();
                    foreach (var t in ts) t.Join();
                    sw.Restart();
                    while (sw.ElapsedMilliseconds < 3000)
                    {
                        host.Drain(hostEvs); client.Drain(cliEvs);
                        if (hostEvs.Any(e => e is Closed) && cliEvs.Any(e => e is Closed)) break;
                        Thread.Sleep(1);
                    }
                    Thread.Sleep(15);
                    host.Drain(hostEvs); client.Drain(cliEvs);
                    foreach (var evs in new[] { hostEvs, cliEvs })
                    {
                        Check.Equal(1, evs.Count(e => e is Closed), "Closed count iter " + iter);
                        int ci = evs.FindIndex(e => e is Closed);
                        Check.True(!evs.Skip(ci + 1).Any(e => e is Received), "Received after Closed iter " + iter);
                    }
                }
                finally { client.Dispose(); host.Dispose(); }
            }
        }

        [Test]
        public static void Transport_CloseAfterFlush_PeerGetsAllFramesThenClosed()
        {
            using var host = new HostServer(Clock);
            host.Start(0);
            using var client = ConnectClient(host, out _);
            Pump(host.Drain, l => l.Any(e => e is Connected));
            var conn = host.Get(1)!;
            for (int i = 0; i < 100; i++) conn.Send(new Ping(i), (uint)i);
            conn.Send(new Bye("marker"), 999);
            conn.CloseAfterFlush("leaving", TimeSpan.FromMilliseconds(2000));
            conn.Send(new Ping(1), 1); // rejected
            var all = new List<NetEvent>();
            Pump(client.Drain, l => { all.AddRange(l); l.Clear(); return all.Any(e => e is Closed); });
            var frames = all.OfType<Received>().Select(r => r.Frame).ToList();
            Check.Equal(101, frames.Count);
            for (int i = 0; i < 101; i++) Check.Equal((uint)(i + 1), frames[i].Seq, "seq");
            Check.Equal(MsgType.Bye, frames[100].Type);
            Check.True(all.Last() is Closed c && c.Reason == "remote closed", "peer reason: " + all.Last());
            var hostEvs = new List<NetEvent>();
            Pump(host.Drain, l => { hostEvs.AddRange(l); l.Clear(); return hostEvs.Any(e => e is Closed); });
            Check.Equal("leaving", hostEvs.OfType<Closed>().Single().Reason);
        }

        [Test]
        public static void Transport_CloseAfterFlush_StalledPeer_ReturnsWithinMaxWait()
        {
            using var host = new HostServer(Clock);
            host.Start(0);
            using var raw = new Socket(SocketType.Stream, ProtocolType.Tcp);
            raw.Connect(IPAddress.Loopback, host.Port); // never reads
            Pump(host.Drain, l => l.Any(e => e is Connected));
            var conn = host.Get(1)!;
            var payload = new byte[1024 * 1024];
            for (int i = 0; i < 40; i++) conn.SendPayload(MsgType.Ping, payload, 1);
            var sw = Stopwatch.StartNew();
            conn.CloseAfterFlush("leaving", TimeSpan.FromMilliseconds(300));
            Check.True(sw.ElapsedMilliseconds < 300 + 250, "took " + sw.ElapsedMilliseconds + "ms");
            var evs = Pump(host.Drain, l => l.Any(e => e is Closed));
            Check.Equal(1, evs.OfType<Closed>().Count());
        }

        [Test]
        public static void Transport_StopGraceful_And_CloseGraceful()
        {
            var host = new HostServer(Clock);
            host.Start(0);
            using var c1 = ConnectClient(host, out _);
            using var c2 = ConnectClient(host, out _);
            Pump(host.Drain, l => l.Count(e => e is Connected) == 2);
            host.Broadcast(new Bye("bye"), 1);
            var sw = Stopwatch.StartNew();
            host.StopGraceful(TimeSpan.FromMilliseconds(500));
            Check.True(sw.ElapsedMilliseconds < 750, "StopGraceful took " + sw.ElapsedMilliseconds);
            foreach (var c in new[] { c1, c2 })
            {
                var all = new List<NetEvent>();
                Pump(c.Drain, l => { all.AddRange(l); l.Clear(); return all.Any(e => e is Closed); });
                Check.Equal(1, all.OfType<Received>().Count());
            }
            using var host2 = new HostServer(Clock);
            host2.Start(0);
            var cl = ConnectClient(host2, out _);
            Pump(host2.Drain, l => l.Any(e => e is Connected));
            cl.Conn!.Send(new Bye("leave"), 1);
            cl.CloseGraceful("leaving", TimeSpan.FromMilliseconds(500));
            var got = new List<NetEvent>();
            Pump(host2.Drain, l => { got.AddRange(l); l.Clear(); return got.Any(e => e is Closed); });
            Check.Equal(1, got.OfType<Received>().Count());
        }
    }
}
