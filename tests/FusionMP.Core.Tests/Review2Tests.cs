using System;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    /// <summary>Review 2026-12-04.</summary>
    public static partial class SessionTests
    {
        static string BeltOf(BeltDeal b, byte p) => string.Join(",", b.Of(p).Select(c => c.Id));

        [Test]
        public static void Belt_NewcomerOnADroppedPlayersNumber_DoesNotTakeItsCards()
        {
            var b = new BeltDeal(); b.Seat(0, "Host"); b.Seat(1, "Ann");
            b.Deal(1, 10); b.Deal(2, 10);                       // Ann holds card 2, then drops
            b.Seat(1, "Zed");                                   // a newcomer gets her number while the host waits
            Check.Equal("", BeltOf(b, 1));
            Check.Equal(2, b.Total);                            // her card still waits for her
            b.Seat(2, "Ann");                                   // she comes back under another number
            Check.Equal("2", BeltOf(b, 2));
            Check.Equal("", BeltOf(b, 1));
            Check.Equal("Host,Ann,Zed", string.Join(",", b.Players.Select(b.NameOf)));
        }

        [Test]
        public static void Pick_SameCardTwice_CountsOnce()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.Enter != null, "enter");
            a.SendLoaded(true, "", All50);
            a.SendPicks(new[] { new Pick(3, false), new Pick(3, false), new Pick(4, false) }, false);
            rig.Pump(() => Entry(rig, 1).Picks.Length >= 2, "picks");
            Check.Equal("3,4", string.Join(",", Entry(rig, 1).Picks.Select(p => p.Plant)));
        }

        [Test]
        public static void LoadFailureAfterTheStart_ChangesNobody()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            int host = Entry(rig, 0).Share;
            a.SendLoaded(false, "late failure", Array.Empty<int>());
            a.SendPicks(Array.Empty<Pick>(), true);
            var until = System.Diagnostics.Stopwatch.StartNew();
            while (until.ElapsedMilliseconds < 300) { rig.Host.Tick(); System.Threading.Thread.Sleep(5); }
            Check.Equal(2, rig.Host.Level!.State().Players.Length);
            Check.Equal(host, (int)Entry(rig, 0).Share);
        }

        [Test]
        public static void RejoinThatFailsToLoad_KeepsItsCardsForNextTime()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.Enter != null, "enter");
            a.SendLoaded(true, "", All50);
            a.SendPicks(new[] { new Pick(7, false) }, true);
            rig.Pump(() => Entry(rig, 1).Ready, "ready");
            Check.True(rig.Host.TryStart().Start, "started");
            rig.Pump(() => a.Level.Phase == JoinPhase.Started, "Ann started");
            rig.Joiners.Remove(a); a.Dispose();
            rig.Pump(() => rig.Host.WaitingFor.Count == 1, "waiting");
            var again = rig.Join("Ann");
            rig.Pump(() => again.Level.Enter != null, "again");
            again.SendLoaded(false, "failed", Array.Empty<int>());
            rig.Pump(() => rig.Host.Level!.State().Players.Length == 1, "gone again");
            again.Leave();
            rig.Pump(() => rig.Host.Players.Count == 1, "left");
            var third = rig.Join("Ann");
            rig.Pump(() => third.Level.Enter != null, "third");
            Check.Equal("7", string.Join(",", third.Level.Enter!.Forced.Where(f => f.Id == third.MyId).Select(f => f.Plant)));
        }
    }
}
