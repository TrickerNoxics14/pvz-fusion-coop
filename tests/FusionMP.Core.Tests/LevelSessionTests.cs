using System;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Threading;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        // A level with `total` slots split over the host's current order, as the host driver will build it.
        static Func<uint, LevelEnter> Enter(Rig rig, int total = 10) => seq =>
        {
            var order = new[] { (byte)0 }.Concat(rig.Host.JoinOrder).ToArray();
            var shares = SlotSplit.Shares(total, order);
            return LevelMessageTests.SampleEnter() with
            {
                LevelSeq = seq, TotalSlots = (byte)total,
                Shares = order.Select(id => (id, (byte)shares[id])).ToArray(),
                Forced = Array.Empty<(byte, int)>(),
            };
        };

        // Moves the fake clock a second at a time with real pauses, so heartbeats keep everyone alive.
        static void AdvanceAlive(Rig rig, long ms)
        {
            for (long t = 0; t < ms; t += 1000)
            {
                rig.Advance(1000);
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 40) { rig.Tick(); Thread.Sleep(2); }
            }
        }

        static readonly int[] All50 = Enumerable.Range(1, 50).ToArray();
        static string Shares(PickState? s) => s == null ? "" : string.Join(",", s.Players.Select(p => p.Id + ":" + p.Share));

        [Test]
        public static void Level_EnterReachesAllJoiners()
        {
            using var rig = new Rig();
            var js = new[] { rig.Join("Ann"), rig.Join("Bob"), rig.Join("Cy") };
            uint seq = rig.Host.BeginLevel(Enter(rig));
            Check.Equal(1u, seq);
            Check.True(rig.Host.InLevel, "host in level");
            rig.Pump(() => js.All(j => j.Level.Enter?.LevelSeq == 1 && j.Level.Phase == JoinPhase.Loading), "all got LevelEnter 1");
            rig.Pump(() => js.All(j => Shares(j.Level.State) == "0:3,1:3,2:2,3:2"), "everyone sees the same shares");
        }

        [Test]
        public static void Level_PicksFlowAndState()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.Enter != null, "enter");
            a.SendLoaded(true, "", All50);
            a.SendPicks(new[] { new Pick(3, false) }, false);
            rig.Pump(() => a.Level.State?.Players.Single(p => p.Id == 1).Picks.Length == 1, "Ann's pick visible to Ann");
            Check.True(a.Level.Phase == JoinPhase.Picking, "picking, was " + a.Level.Phase);
            Check.Equal(3, rig.Host.Level!.State().Players.Single(p => p.Id == 1).Picks[0].Plant);
            rig.Host.SetHostPicks(new[] { new Pick(3, true), new Pick(4, false) });
            rig.Pump(() => a.Level.State?.Players.Single(p => p.Id == 0).Picks.Length == 2, "host's picks visible");
            Check.Equal("3x,4", string.Join(",", a.Level.State!.Players.Single(p => p.Id == 0).Picks.Select(x => x.Plant + (x.IsExtra ? "x" : ""))));
        }

        [Test]
        public static void JoinLevel_StaleSeq_Ignored()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.Seq == 1, "enter 1");
            rig.Host.BeginLevel(Enter(rig));          // a restart; Ann has not read it yet
            a.SendPicks(new[] { new Pick(1, false) }, true);   // still for level 1
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 300) { rig.Host.Tick(); Thread.Sleep(5); }
            Check.True(Has(rig.HostLog, "stale MyPicks seq=1 current=2 from player 1"), "host logged the stale message");

            var l = new JoinLevel();
            l.OnEnter(LevelMessageTests.SampleEnter() with { LevelSeq = 5 });
            Check.True(!l.OnState(new PickState(4, Array.Empty<PlayerPicks>(), ""), 1), "old PickState refused");
            Check.True(!l.OnEnd(new LevelEnd(4, LevelEndReason.Left)), "old LevelEnd refused");
            Check.True(l.Ended == null && l.Phase == JoinPhase.Loading, "unchanged");
            Check.True(l.OnEnd(new LevelEnd(5, LevelEndReason.Finished)), "current LevelEnd taken");
            Check.True(l.Ended == LevelEndReason.Finished && l.Phase == JoinPhase.None, "ended");
        }

        [Test]
        public static void Level_LeaveWhilePicking_Resplits()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann"); var b = rig.Join("Bob");
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.State != null, "state");
            Check.Equal("0:4,1:3,2:3", Shares(a.Level.State));
            b.Leave();
            rig.Pump(() => Shares(a.Level.State) == "0:5,1:5", "re-split after leave");
        }

        [Test]
        public static void Level_DropWhilePicking_Resplits()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann"); var b = rig.Join("Bob");
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.State != null, "state");
            rig.Joiners.Remove(b);
            b.Dispose();                               // socket closed, no Bye
            rig.Pump(() => Shares(a.Level.State) == "0:5,1:5", "re-split after drop");
        }

        [Test]
        public static void Level_StartWithoutUnloaded_SendsStartedWithoutYou()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann"); var b = rig.Join("Bob");
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.Enter != null && b.Level.Enter != null, "enter");
            a.SendLoaded(true, "", All50);
            a.SendPicks(Array.Empty<Pick>(), true);
            rig.Pump(() => rig.Host.Level!.State().Players.Single(p => p.Id == 1).Ready, "Ann ready");
            Check.True(!rig.Host.TryStart().Start, "Bob still loading");
            AdvanceAlive(rig, 30_000);
            var w = rig.Host.TryStart();
            Check.Equal("Bob still hasn't loaded. Press Let's Rock again to start without them.", w.Refusal);
            Check.True(rig.Host.TryStart().Start, "second press starts");
            rig.Pump(() => b.Level.Ended == LevelEndReason.StartedWithoutYou, "Bob told");
            rig.Pump(() => a.Level.Phase == JoinPhase.Started, "Ann started");
            Check.True(rig.Host.LevelStarted, "host started");
            rig.Pump(() => a.Level.State!.Players.All(p => p.Id != 2), "Ann's picks no longer count Bob");
        }

        [Test]
        public static void Level_EndClearsInLevelAndReady()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            a.SetReady(true);
            rig.Pump(() => rig.Host.Players.Any(p => p.Id == 1 && p.Ready), "lobby ready");
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.Enter != null, "enter");
            rig.Host.EndLevel(LevelEndReason.Finished);
            Check.True(!rig.Host.InLevel && rig.Host.Level == null, "host out of level");
            rig.Pump(() => a.Level.Ended == LevelEndReason.Finished, "Ann told");
            rig.Pump(() => a.Players.All(p => !p.Ready), "lobby ready marks cleared");
        }

        [Test]
        public static void Level_Solo_ReachesJoiners()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            rig.Host.BeginSolo("a tutorial level");
            Check.True(rig.Host.InLevel, "host in level");
            rig.Pump(() => a.Level.Phase == JoinPhase.Solo, "solo");
            Check.Equal("a tutorial level", a.Level.SoloWhy);
            rig.Host.EndLevel(LevelEndReason.Finished);
            rig.Pump(() => a.Level.Ended == LevelEndReason.Finished, "solo ended");
        }

        [Test]
        public static void Level_JoinWhileInLevel_RefusedLevelRunning()
        {
            using var rig = new Rig();
            rig.Join("Ann");
            rig.Host.BeginLevel(Enter(rig));
            var late = rig.NewJoiner("Bob");
            rig.Pump(() => late.State == JoinState.Refused, "refused");
            Check.Equal(UserText.Refused(RefuseReason.LevelRunning, ""), late.StatusText);
        }

        [Test]
        public static void Level_HostileMyPicksCounts_DropsPeer()
        {
            using var rig = new Rig();
            using var raw = new TcpClient();
            raw.Connect("127.0.0.1", rig.Host.Port);
            var s = raw.GetStream();
            var hello = MessageCodec.ToPayload(new Hello(Protocol.Version, Hash, Files, "Raw", ""));
            s.Write(FrameCodec.Encode(MsgType.Hello, 1, 0, hello));
            rig.Pump(() => rig.Host.Players.Count == 2, "raw peer welcomed");
            rig.Host.BeginLevel(Enter(rig));
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms))
            {
                w.Write(1u); w.Write((ushort)(LevelCaps.MaxPicks + 1));
                for (int i = 0; i <= LevelCaps.MaxPicks; i++) { w.Write(i); w.Write((byte)0); }
                w.Write((byte)0);
            }
            s.Write(FrameCodec.Encode(MsgType.MyPicks, 2, 0, ms.ToArray()));
            rig.Pump(() => rig.Host.Players.Count == 1, "raw peer dropped");
            Check.True(Has(rig.HostLog, "protocol violation: too many picks"), "logged as protocol violation");
        }
    }
}
