using System;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    /// <summary>Goals 11/12: a friend who says Bye does not freeze the host; the lobby shows host-lost over stale text.</summary>
    public static partial class SessionTests
    {
        [Test]
        public static void Leave_Bye_MidLevel_HostKeepsRunning_CardsKept_NoticeQueued()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            rig.Host.BeginLevel(Enter(rig));
            rig.Pump(() => a.Level.Enter != null, "enter");
            a.SendLoaded(true, "", All50);
            a.SendPicks(new[] { new Pick(7, false), new Pick(8, false) }, true);
            rig.Pump(() => Entry(rig, 1).Ready, "Ann ready");
            Check.True(rig.Host.TryStart().Start, "started");
            rig.Pump(() => a.Level.Phase == JoinPhase.Started, "Ann started");
            a.Leave();                                                   // sends Bye("player left")
            rig.Pump(() => rig.Host.Players.Count == 1, "host saw Ann go");
            Check.Equal(0, rig.Host.WaitingFor.Count);                   // not frozen
            Check.Equal("Ann", string.Join(",", rig.Host.Left));         // one notice
            Check.Equal("Ann left.", UserText.PlayerLeft("Ann"));
            var again = rig.Join("Ann");                                  // rejoin: her cards are still saved
            rig.Pump(() => again.Level.Enter != null, "Ann gets the level again");
            Check.Equal("7,8", string.Join(",", again.Level.Enter!.Forced.Where(f => f.Id == again.MyId).Select(f => f.Plant)));
        }

        [Test]
        public static void Leave_NoBye_StillWaitsAndQueuesNoNotice()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            rig.Joiners.Remove(a);
            a.Dispose();
            rig.Pump(() => rig.Host.WaitingFor.Count == 1, "host waits for the dropped Ann");
            Check.Equal("Ann", rig.Host.WaitingFor[0]);
            Check.Equal(0, rig.Host.Left.Count);
        }

        [Test]
        public static void Leave_Bye_InTheLobby_QueuesTheNotice_NothingWaits()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            a.Leave();
            rig.Pump(() => rig.Host.Left.Count == 1, "notice for a leave in the lobby");
            Check.Equal(0, rig.Host.WaitingFor.Count);
        }

        [Test]
        public static void Lost_HostBye_SetsHostLostStatus()
        {
            using var rig = new Rig();
            var a = rig.Join("Ann");
            rig.Host.Stop("closing");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000 && a.State != JoinState.Lost) { a.Tick(); System.Threading.Thread.Sleep(2); }
            Check.Equal(JoinState.Lost, a.State);
            Check.Equal(UserText.HostLost, a.StatusText);
        }
    }
}
