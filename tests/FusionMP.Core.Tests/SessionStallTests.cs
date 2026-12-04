using System.Linq;
using System.Net.Sockets;
using System.Threading;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        // Ticks only the joiner (real time passes, fake clock does not) so its Hello reaches the host's queue.
        static void TickJoinerOnly(JoinSession j, int ms)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms) { j.Tick(); Thread.Sleep(5); }
        }

        [Test]
        public static void HostSession_StallWithPendingHello_WelcomesAndKeeps()
        {
            using var rig = new Rig();
            var j = rig.NewJoiner("Ann");
            TickJoinerOnly(j, 300);          // connected, Hello sent; the host has not ticked yet
            rig.Advance(6000);               // the host's main thread was stuck for 6 s
            rig.Host.Tick();
            rig.Pump(() => j.State == JoinState.InLobby, "Ann welcomed after the stall");
            for (int i = 0; i < 3; i++)
            {
                rig.Advance(500);
                TickJoinerOnly(j, 60);
                rig.Host.Tick();
            }
            Check.Equal(2, rig.Host.Players.Count, "Ann still in the host's list");
            Check.True(j.State == JoinState.InLobby, "Ann still in the lobby");
        }

        [Test]
        public static void HostSession_StrangerWithoutHello_StillDroppedAfter5s()
        {
            using var rig = new Rig();
            using var raw = new TcpClient();
            raw.Connect("127.0.0.1", rig.Host.Port);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 300) { rig.Host.Tick(); Thread.Sleep(5); }
            rig.Advance(5000);
            rig.Host.Tick();
            Check.True(Has(rig.HostLog, "no Hello within 5 s"), "silent stranger dropped");
        }

        [Test]
        public static void JoinSession_SlowWelcome_WaitsUpTo15s()
        {
            using var rig = new Rig();
            var j = rig.NewJoiner("Ann");
            TickJoinerOnly(j, 300);
            rig.Advance(8000);
            TickJoinerOnly(j, 100);
            Check.True(j.State == JoinState.Connecting, "still connecting after 8 s without a Welcome, was " + j.State);
            rig.Advance(7000);
            TickJoinerOnly(j, 100);
            Check.True(j.State == JoinState.Lost, "gave up at 15 s, was " + j.State);
        }

        [Test]
        public static void HostSession_JoinOrder_IsArrivalNotId()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann"); rig.Join("Bob"); rig.Join("Cy");
            a.Leave();
            rig.Pump(() => rig.Host.Players.Count == 3, "Ann gone");
            rig.Join("Dee");
            rig.Pump(() => rig.Host.Players.Count == 4, "Dee in");
            Check.Equal("2,3,1", string.Join(",", rig.Host.JoinOrder), "join order");
        }
    }
}
