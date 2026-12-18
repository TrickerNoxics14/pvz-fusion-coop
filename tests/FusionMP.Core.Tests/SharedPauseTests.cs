using System;
using System.Linq;
using FusionMP.Core.Level;
using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    /// <summary>Anyone can pause everyone (2026-12-10, protocol 23): the host-side rules, the two-click resume, the messages.</summary>
    public static partial class SessionTests
    {
static SharedPauseState Sp(bool menu = false, bool top = true, bool end = false, bool busy = false, bool level = true)
    => new SharedPauseState(level, end, busy, menu, top);

[Test] public static void SharedPause_AFriendsPauseOpensTheHostsMenuAndOwnsIt()
{
    var p = new SharedPause();
    p.Offer(2, PauseOp.Pause, 1000);
    Check.Equal(SharedPauseAction.OpenMenu, p.Step(Sp()), "friend 2 pauses");
    Check.Equal((byte)2, p.Owner, "owner is 2");
    Check.Equal(SharedPauseAction.None, p.Step(Sp(menu: true)), "menu is up: nothing more");
    Check.Equal((byte)2, p.Owner, "still 2");
    Check.Equal(SharedPauseAction.None, p.Step(Sp(menu: false)), "menu gone");
    Check.Equal(SharedPause.None, p.Owner, "nobody owns it any more");
}
[Test] public static void SharedPause_TheHostsOwnMenuMakesTheHostTheOwner()
{
    var p = new SharedPause();
    Check.Equal(SharedPauseAction.None, p.Step(Sp(menu: true)), "host pressed MENU itself");
    Check.Equal(SharedPause.HostId, p.Owner, "owner is the host (0)");
}
[Test] public static void SharedPause_SecondPauseDoesNotStealOwner()
{
    var p = new SharedPause();
    p.Offer(1, PauseOp.Pause, 1000); p.Step(Sp());
    p.Offer(2, PauseOp.Pause, 2000);
    Check.Equal(SharedPauseAction.None, p.Step(Sp(menu: true)), "already paused");
    Check.Equal((byte)1, p.Owner, "still 1");
}
[Test] public static void SharedPause_PauseIgnoredWhenTheHostCannotPause()
{
    foreach (var (name, s) in new[] { ("end screen", Sp(end: true)), ("busy (pan hold, waiting, vote, scratch)", Sp(busy: true)), ("no level", Sp(level: false)) })
    {
        var p = new SharedPause();
        p.Offer(1, PauseOp.Pause, 1000);
        Check.Equal(SharedPauseAction.None, p.Step(s), name);
        Check.Equal(SharedPause.None, p.Owner, name + ": no owner");
        Check.Equal(SharedPauseAction.None, p.Step(Sp()), name + ": the request does not wait and fire later");
    }
}
[Test] public static void SharedPause_ResumeClosesTheMenuForAnyPlayer()
{
    var p = new SharedPause();
    p.Offer(1, PauseOp.Pause, 1000); p.Step(Sp()); p.Step(Sp(menu: true));
    p.Offer(3, PauseOp.Resume, 5000);
    Check.Equal(SharedPauseAction.CloseMenu, p.Step(Sp(menu: true)), "player 3 resumes");
    Check.Equal(SharedPause.None, p.Owner, "owner cleared");
}
[Test] public static void SharedPause_ResumeWaitsForTheTopPage()
{
    var p = new SharedPause();
    p.Step(Sp(menu: true));
    p.Offer(1, PauseOp.Resume, 1000);
    Check.Equal(SharedPauseAction.None, p.Step(Sp(menu: true, top: false)), "host is in Settings");
    Check.Equal(SharedPauseAction.None, p.Step(Sp(menu: true, top: false)), "still in Settings");
    Check.Equal(SharedPauseAction.CloseMenu, p.Step(Sp(menu: true, top: true)), "back at the top page: it closes");
}
[Test] public static void SharedPause_ResumeWithNoMenuDoes_Nothing()
{
    var p = new SharedPause();
    p.Offer(1, PauseOp.Resume, 1000);
    Check.Equal(SharedPauseAction.None, p.Step(Sp(menu: false)), "a game-made pause has no menu to close");
    Check.Equal(SharedPauseAction.None, p.Step(Sp(menu: true)), "and the request did not wait for a later menu");
}
[Test] public static void SharedPause_ResumeNeverClosesAMenuUnderAnEndScreen()
{
    var p = new SharedPause();
    p.Step(Sp(menu: true));
    p.Offer(1, PauseOp.Resume, 1000);
    p.Step(Sp(menu: true, top: false));                          // pending, host is in Settings
    Check.Equal(SharedPauseAction.None, p.Step(Sp(menu: true, top: true, end: true)), "an end screen is up: the game owns the time");
    Check.Equal(SharedPauseAction.None, p.Step(Sp(menu: true, top: true)), "and the old resume is gone, not kept for later");
    p.Offer(1, PauseOp.Resume, 3000);
    Check.Equal(SharedPauseAction.None, p.Step(Sp(menu: true, top: true, end: true)), "a resume that arrives under an end screen does nothing");
}
[Test] public static void SharedPause_ResumeRequestDiesWithTheMenu()
{
    var p = new SharedPause();
    p.Step(Sp(menu: true));
    p.Offer(1, PauseOp.Resume, 1000);
    p.Step(Sp(menu: true, top: false));            // pending, host is in Settings
    p.Step(Sp(menu: false));                       // the menu went away some other way
    p.Step(Sp(menu: true, top: true));             // a new menu: the old click must not close it
    Check.Equal(SharedPause.HostId, p.Owner, "the new menu is the host's own");
    Check.Equal(SharedPauseAction.None, p.Step(Sp(menu: true, top: true)), "the old resume is gone");
}
[Test] public static void SharedPause_RequestsAreRateLimited()
{
    var p = new SharedPause();
    p.Offer(1, PauseOp.Pause, 1000); p.Offer(1, PauseOp.Pause, 1499);   // 499 ms later: dropped
    Check.Equal(SharedPauseAction.OpenMenu, p.Step(Sp()), "first one");
    p.Step(Sp(menu: true)); p.Step(Sp(menu: false));
    p.Offer(1, PauseOp.Pause, 1500);   // 500 ms after the first: honoured
    Check.Equal(SharedPauseAction.OpenMenu, p.Step(Sp()), "the second, 500 ms after the first");
}
[Test] public static void SharedPause_APausersQuickResumeIsNotDropped()
{
    // In game: a friend paused and clicked Resume 45 ms later; the rate limit dropped the resume and the game stayed paused.
    var p = new SharedPause();
    p.Offer(1, PauseOp.Pause, 1000); p.Step(Sp()); p.Step(Sp(menu: true));
    p.Offer(1, PauseOp.Resume, 1045);
    Check.Equal(SharedPauseAction.CloseMenu, p.Step(Sp(menu: true)), "a resume right after one's own pause closes the menu");
}
[Test] public static void SharedPause_WhenThePauserLeavesTheHostOwnsThePause()
{
    var p = new SharedPause();
    p.Offer(2, PauseOp.Pause, 1000); p.Step(Sp()); p.Step(Sp(menu: true));
    p.PlayerLeft(3);
    Check.Equal((byte)2, p.Owner, "another player leaving changes nothing");
    p.PlayerLeft(2);
    Check.Equal(SharedPause.HostId, p.Owner, "the pauser left: the host owns it (one click for the host)");
    Check.Equal(SharedPauseAction.None, p.Step(Sp(menu: true)), "the menu stays up");
    Check.Equal(SharedPause.HostId, p.Owner, "still the host");
}
[Test] public static void SharedPause_APlayerLeavingWithNoPauseChangesNothing()
{
    var p = new SharedPause();
    p.PlayerLeft(2);
    Check.Equal(SharedPause.None, p.Owner, "nobody owns a pause that is not there");
}
[Test] public static void SharedPause_ALevelEndResetsIt()
{
    var p = new SharedPause();
    p.Offer(1, PauseOp.Pause, 1000); p.Step(Sp());
    p.Step(Sp(level: false));
    Check.Equal(SharedPause.None, p.Owner, "no level: no owner");
}

[Test] public static void ResumeGate_ThePauserResumesWithOneClick()
{
    Check.Equal(ResumeClick.Resume, new ResumeGate().Click(true, 1000), "pauser: one click");
}
[Test] public static void ResumeGate_AClickWithinDebounceIsNotCounted()
{   // one Esc can reach BackToGame and EnterPauseMenu in the same frame: that is one click, not two
    var g = new ResumeGate();
    Check.Equal(ResumeClick.Armed, g.Click(false, 1000), "first click arms");
    Check.Equal(ResumeClick.Armed, g.Click(false, 1000), "same frame: not counted");
    Check.Equal(ResumeClick.Armed, g.Click(false, 1249), "249 ms later: not counted");
    Check.Equal(ResumeClick.Armed, g.Click(false, 1250), "250 ms after: the second click (still armed)");
    Check.Equal(ResumeClick.Armed, g.Click(false, 1400), "150 ms after the second: not counted");
    Check.Equal(ResumeClick.Resume, g.Click(false, 1500), "250 ms after the second: the third click resumes");
}
[Test] public static void ResumeGate_AnyoneElseNeedsThreeClicks()
{   // owner 2026-12-10: "make it 3 clicks" (was two)
    var g = new ResumeGate();
    Check.Equal(ResumeClick.Armed, g.Click(false, 1000), "first click arms");
    Check.Equal(ResumeClick.Armed, g.Click(false, 2000), "second click: still armed");
    Check.True(g.Armed(4999), "armed until 3000 ms after the last click");
    Check.Equal(ResumeClick.Resume, g.Click(false, 4999), "third click within 3 s of the second resumes");
    Check.True(!g.Armed(4999), "used up");
}
[Test] public static void ResumeGate_TooSlowStartsOver()
{
    var g = new ResumeGate();
    Check.Equal(ResumeClick.Armed, g.Click(false, 1000), "first");
    Check.Equal(ResumeClick.Armed, g.Click(false, 2000), "second");
    Check.True(!g.Armed(5000), "not armed 3000 ms after the second");
    Check.Equal(ResumeClick.Armed, g.Click(false, 5000), "too late: this is a new first click");
    Check.Equal(ResumeClick.Armed, g.Click(false, 5500), "second");
    Check.Equal(ResumeClick.Resume, g.Click(false, 6000), "third resumes");
    g.Click(false, 9000); g.Reset();
    Check.True(!g.Armed(9000), "reset clears it");
}

[Test] public static void PauseText_NamesTheOneWhoPaused()
{
    var players = new[] { new PlayerEntry(0, "Hana", true), new PlayerEntry(2, "Kai", true) };
    Check.Equal("Hana", PauseText.Who(0, players, "The host"));
    Check.Equal("Kai", PauseText.Who(2, players, "The host"));
    Check.Equal(UserText.SomeonePaused, PauseText.Who(7, players, "The host"), "left the roster");
    Check.Equal("The host", PauseText.Who(0, new PlayerEntry[0], "The host"), "no roster yet: the fallback for the host id");
    Check.Equal("Kai paused the game.", UserText.PausedBy("Kai"));
    Check.Equal("Click Again", UserText.ClickAgainToResume);
}

[Test] public static void SettingKeep_PutsBackWhatASessionChanged()
{
    var k = new SettingKeep();
    Check.True(k.Restore(2.0f) == null, "nothing remembered yet");
    k.Remember(2.0f);
    Check.True(k.Restore(2.0f) == null, "unchanged");
    k.Remember(3.0f);   // asked again every frame: the first value stays
    Check.Equal(2.0f, k.Restore(3.0f)!.Value, "the first remembered value is kept");
    Check.True(k.Restore(2.0004f) == null, "within 0.001: unchanged");
    k.Clear();
    Check.True(k.Restore(3.0f) == null, "cleared");
}

[Test] public static void PauseMessages_Roundtrip_Version_Hostile()
{
    Check.Equal((ushort)27, Protocol.Version, "protocol 23: PauseRequest, BoardState.PausedBy");
    Check.Equal((ushort)47, (ushort)MsgType.PauseRequest);
    var r = (PauseRequest)EndTrip(new PauseRequest(9, PauseOp.Resume));
    Check.Equal(9u, r.LevelSeq); Check.Equal(PauseOp.Resume, r.Op); Check.Equal(MsgType.PauseRequest, r.Type);
    EndRaw(MsgType.PauseRequest, w => { w.Write(1u); w.Write((byte)0); }, "pause op");
    EndRaw(MsgType.PauseRequest, w => { w.Write(1u); w.Write((byte)3); }, "pause op");
    EndRaw(MsgType.PauseRequest, w => { w.Write(1u); }, "PauseRequest");
    EndRaw(MsgType.PauseRequest, w => { w.Write(1u); w.Write((byte)1); w.Write((byte)9); }, "PauseRequest");
}
[Test] public static void BoardState_CarriesWhoPaused_DefaultNobody()
{
    Check.Equal(SharedPause.None, ((BoardState)EndTrip(new BoardState(4, 900, 125, 3, 10, 0, 48, 0))).PausedBy, "default: nobody");
    Check.Equal((byte)2, ((BoardState)EndTrip(new BoardState(4, 900, 125, 3, 10, 0, 48, 0) { PausedBy = 2 })).PausedBy, "player 2");
    var snap = new Snapshot(4, 2000, Array.Empty<EntitySpawn>(), Array.Empty<EntityState>(), new BoardState(4, 2000, 50, 1, 10, 0, 0, 100) { PausedBy = 2 });
    Check.Equal((byte)2, ((Snapshot)EndTrip(snap)).Board.PausedBy, "a Snapshot carries it too (same body)");
}
[Test] public static void PauseRequest_ReachesTheHostQueue_StaleOnesDoNot()
{
    using var rig = new Rig();
    var a = StartedLevel(rig);
    a.SendPause(PauseOp.Pause);
    rig.Pump(() => rig.Host.Pauses.Count == 1, "the request is queued on the host");
    var (who, req) = rig.Host.Pauses.Peek();
    Check.Equal((byte)1, who, "from player 1"); Check.Equal(PauseOp.Pause, req.Op); Check.Equal(rig.Host.LevelSeq, req.LevelSeq);
    for (int i = 0; i < 20; i++) a.SendPause(PauseOp.Resume);
    rig.Pump(() => rig.Host.Pauses.Count == 16, "capped at 16");
    for (int i = 0; i < 20; i++) { rig.Tick(); System.Threading.Thread.Sleep(2); }
    Check.Equal(16, rig.Host.Pauses.Count, "the 17th and later are dropped");
    rig.Host.EndLevel(LevelEndReason.Finished);
    Check.Equal(0, rig.Host.Pauses.Count, "a level end empties the queue");
    a.SendPause(PauseOp.Pause);                      // the friend still has the old level seq: stale
    for (int i = 0; i < 20; i++) { rig.Tick(); System.Threading.Thread.Sleep(2); }
    Check.Equal(0, rig.Host.Pauses.Count, "no running level: not queued");
}
[Test] public static void PauseRequest_AFriendWhoLeaves_TakesHerRequestsWithHer()
{
    using var rig = new Rig();
    var a = StartedLevel(rig);
    a.SendPause(PauseOp.Pause); a.SendPause(PauseOp.Resume);
    rig.Pump(() => rig.Host.Pauses.Count == 2, "two queued");
    a.Dispose();
    rig.Pump(() => rig.Host.Pauses.Count == 0, "gone with her");
}
    }
}
