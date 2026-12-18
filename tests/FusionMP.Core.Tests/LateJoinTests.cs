using System;
using System.Collections.Generic;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    /// <summary>Stage 3e: joining a running level. A new player gets extra slots (the smallest share anyone has), picks,
    /// and starts alone; a dropped player comes back with its cards; the host waits for them, or continues without.</summary>
    public static partial class SessionTests
    {
        static PlayerPicks Entry(Rig rig, byte id) => rig.Host.Level!.State().Players.Single(p => p.Id == id);

        static JoinSession LateReady(Rig rig, string name, params Pick[] picks)
        {
            var j = rig.Join(name);
            rig.Pump(() => j.Level.Enter != null, name + " gets the running level");
            j.SendLoaded(true, "", All50);
            j.SendPicks(picks, true);
            return j;
        }

        [Test]
        public static void Late_NewPlayer_GetsExtraSlots_PicksAndStartsAlone()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            int hostShare = Entry(rig, 0).Share, annShare = Entry(rig, 1).Share;
            var b = rig.Join("Bob");
            rig.Pump(() => b.Level.Enter != null, "Bob gets the running level");
            Check.Equal(Math.Min(hostShare, annShare), (int)Entry(rig, 2).Share);
            Check.Equal(hostShare, (int)Entry(rig, 0).Share);   // nobody loses slots
            Check.Equal(annShare, (int)Entry(rig, 1).Share);
            Check.Equal("Bob", string.Join(",", rig.Host.WaitingFor));
            Check.True(!rig.Host.MirrorsTo(2), "no mirror before Bob starts");
            Check.True(a.Level.Phase == JoinPhase.Started, "Ann stays in the level");
            b.SendLoaded(true, "", All50);
            b.SendPicks(new[] { new Pick(5, false) }, true);
            rig.Pump(() => b.Level.Phase == JoinPhase.Started, "Bob starts");
            rig.Pump(() => rig.Host.LateStarted.Count == 1, "the host is told");
            Check.Equal((byte)2, rig.Host.LateStarted.Dequeue());
            Check.True(rig.Host.MirrorsTo(2), "mirrored after the start");
            Check.Equal(0, rig.Host.WaitingFor.Count);
            Check.Equal("5", string.Join(",", rig.Host.Level!.Cards(2)!.Value.Picks.Select(p => p.Plant)));
        }

        [Test]
        public static void Late_DroppedPlayer_RejoinsWithItsCards()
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
            int share = Entry(rig, 1).Share;
            rig.Joiners.Remove(a); a.Dispose();   // a lost connection (no Bye) still waits
            rig.Pump(() => rig.Host.WaitingFor.Count == 1, "the host waits for Ann");
            Check.Equal("Ann", rig.Host.WaitingFor[0]);

            var again = rig.Join("Ann");
            rig.Pump(() => again.Level.Enter != null, "Ann gets the level again");
            byte id = again.MyId;
            Check.Equal(share, (int)Entry(rig, id).Share);
            // Her old picks come back as her dealt cards, so her game puts them in her bank by itself.
            Check.Equal("7,8", string.Join(",", again.Level.Enter!.Forced.Where(f => f.Id == id).Select(f => f.Plant)));
            again.SendLoaded(true, "", All50);
            again.SendPicks(Array.Empty<Pick>(), true);
            rig.Pump(() => again.Level.Phase == JoinPhase.Started, "Ann back in");
            Check.Equal(0, rig.Host.WaitingFor.Count);
        }

        [Test]
        public static void Late_ContinueWithout_StopsWaiting_LostStaysRejoinable()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            var b = rig.Join("Bob");
            rig.Pump(() => b.Level.Enter != null, "Bob joining");
            rig.Host.ContinueWithout();
            rig.Pump(() => b.Level.Ended != null, "Bob told the level goes on without him");
            Check.Equal(0, rig.Host.WaitingFor.Count);
            Check.True(rig.Host.Level!.State().Players.All(p => p.Id != 2), "Bob no longer in the level");
            rig.Joiners.Remove(a); a.Dispose();
            rig.Pump(() => rig.Host.WaitingFor.Count == 1, "waiting for Ann");
            rig.Host.ContinueWithout();
            Check.Equal(0, rig.Host.WaitingFor.Count);
            var again = rig.Join("Ann");
            rig.Pump(() => again.Level.Enter != null, "Ann can still come back later");
        }

        [Test]
        public static void Late_StartedLevel_NoCardPick_FriendsJoinIt()
        {
            // Stage 3f: a level without a card pick (hammer) starts on the host at once; friends in the session are
            // brought in like latecomers and the host waits for them.
            using var rig = new Rig();
            var a = rig.Join("Ann");
            rig.Host.BeginStartedLevel(Enter(rig));
            rig.Pump(() => a.Level.Enter != null, "enter");
            Check.True(rig.Host.LevelStarted, "started on the host");
            Check.Equal("Ann", string.Join(",", rig.Host.WaitingFor));
            Check.True(!rig.Host.MirrorsTo(1), "no mirror before Ann is in");
            a.SendLoaded(true, "", All50);
            a.SendPicks(Array.Empty<Pick>(), true);
            rig.Pump(() => a.Level.Phase == JoinPhase.Started, "Ann starts");
            rig.Pump(() => rig.Host.LateStarted.Count == 1, "host told");
            Check.Equal(0, rig.Host.WaitingFor.Count);
        }

        [Test]
        public static void Late_FriendsSeeWhoTheHostWaitsFor()
        {
            using var rig = new Rig();
            var a = StartedLevel(rig);
            var b = LateReady(rig, "Bob");
            rig.Pump(() => b.Level.Phase == JoinPhase.Started, "Bob in");
            rig.Pump(() => a.Level.State != null && a.Level.State.Waiting == "", "nobody awaited");
            rig.Joiners.Remove(b); b.Dispose();
            rig.Pump(() => a.Level.State!.Waiting == UserText.WaitingFor("Bob"), "Ann sees the host wait for Bob");
            rig.Host.ContinueWithout();
            rig.Pump(() => a.Level.State!.Waiting == "", "cleared after Continue without");
        }

        [Test]
        public static void Late_SoloLevel_StillRefused_MaxPlayersStill()
        {
            using var rig = new Rig();
            rig.Join("Ann");
            rig.Host.BeginSolo("conveyor");
            var b = rig.NewJoiner("Bob");
            rig.Pump(() => b.State == JoinState.Refused, "a level the host plays alone refuses joiners");
        }
    }
}
