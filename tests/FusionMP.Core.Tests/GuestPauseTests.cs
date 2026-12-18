using FusionMP.Core.Net;
using FusionMP.Core.Play;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        // The friend's copy, one frame: the host's two bits, then what this copy shows.
        static GuestPauseInput Frame(bool hostMenu, bool hostPaused = false, bool ownScreen = false, bool open = false, bool ours = true, bool sub = false)
            => new GuestPauseInput(hostPaused || hostMenu, hostMenu, ownScreen, open, open && ours, open && sub);

        [Test]
        public static void GuestPause_TheHostsMenuOpensTheGamesMenuOnTheFriend()
        {
            var g = new GuestPauseLogic();
            Check.Equal(GuestPauseAction.Open, g.Step(Frame(hostMenu: true)), "host opened its pause menu");
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: true, open: true)), "open: nothing more to do, no strip over it");
        }

        [Test]
        public static void GuestPause_AGameMadePauseKeepsTheStripAndNeverOpensTheMenu()
        {
            // Blessings and Curses, a vote or a scratch card pause the host's game without its pause menu.
            var g = new GuestPauseLogic();
            Check.Equal(GuestPauseAction.ShowStrip, g.Step(Frame(hostMenu: false, hostPaused: true)), "game-made pause: the strip");
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: false)), "running: nothing");
        }

        [Test]
        public static void GuestPause_NeverOverTheFriendsOwnVoteOrScratchCard()
        {
            // The bit can arrive before the ballot; with the friend's vote screen up nothing opens and no strip covers it.
            var g = new GuestPauseLogic();
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: true, ownScreen: true)), "own vote screen up");
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: false, hostPaused: true, ownScreen: true)), "game pause under the vote: no strip");
            Check.Equal(GuestPauseAction.Open, g.Step(Frame(hostMenu: true)), "vote gone, host still in its menu: open");
        }

        [Test]
        public static void GuestPause_HostResumes_TheMenuClosesByItself()
        {
            var g = new GuestPauseLogic();
            g.Step(Frame(hostMenu: true));
            g.Step(Frame(hostMenu: true, open: true));
            Check.Equal(GuestPauseAction.Close, g.Step(Frame(hostMenu: false, open: true)), "host resumed: close");
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: false)), "closed by the mod: no strip, nothing reopens");
            Check.Equal(GuestPauseAction.Open, g.Step(Frame(hostMenu: true)), "the next pause opens it again");
        }

        [Test]
        public static void GuestPause_InASubScreen_TheMenuWaitsUntilTheFriendComesBack()
        {
            var g = new GuestPauseLogic();
            g.Step(Frame(hostMenu: true));
            g.Step(Frame(hostMenu: true, open: true, sub: true));
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: false, open: true, sub: true)), "host resumed while the friend is in Settings: left alone");
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: false, open: true, sub: true)), "still in Settings");
            Check.Equal(GuestPauseAction.Close, g.Step(Frame(hostMenu: false, open: true, sub: false)), "back at the top menu: close");
        }

        [Test]
        public static void GuestPause_InASubScreen_HostPausesAgain_TheMenuStays()
        {
            var g = new GuestPauseLogic();
            g.Step(Frame(hostMenu: true));
            g.Step(Frame(hostMenu: false, open: true, sub: true));
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: true, open: true, sub: true)), "host paused again: still open");
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: true, open: true)), "back at the top while the host is paused: stays open");
        }

        [Test]
        public static void GuestPause_TheFriendClosesItWhileTheHostIsPaused_TheStripShowsAndNothingReopens()
        {
            var g = new GuestPauseLogic();
            g.Step(Frame(hostMenu: true));
            g.Step(Frame(hostMenu: true, open: true));
            Check.Equal(GuestPauseAction.ShowStrip, g.Step(Frame(hostMenu: true)), "friend pressed Resume: the strip, not the menu again");
            Check.Equal(GuestPauseAction.ShowStrip, g.Step(Frame(hostMenu: true)), "still the strip");
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: true, open: true)), "Esc or MENU reopened it");
            Check.Equal(GuestPauseAction.ShowStrip, g.Step(Frame(hostMenu: true)), "closed again: the strip");
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: false)), "host resumed");
            Check.Equal(GuestPauseAction.Open, g.Step(Frame(hostMenu: true)), "a new pause opens it again");
        }

        [Test]
        public static void GuestPause_AMenuTheModDidNotOpenIsNeverClosedByIt()
        {
            var g = new GuestPauseLogic();
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: false, open: true, ours: false)), "the friend's own menu, host running");
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: true, open: true, ours: false)), "host paused too");
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: false, open: true, ours: false)), "host resumed: still the friend's");
        }

        [Test]
        public static void GuestPause_IfTheMenuCannotOpen_TheStripStandsIn()
        {
            var g = new GuestPauseLogic();
            Check.Equal(GuestPauseAction.Open, g.Step(Frame(hostMenu: true)), "open");
            g.OpenFailed();
            Check.Equal(GuestPauseAction.ShowStrip, g.Step(Frame(hostMenu: true)), "failed: the strip, no retry every frame");
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: false)), "resumed");
            Check.Equal(GuestPauseAction.Open, g.Step(Frame(hostMenu: true)), "tried again at the next pause");
        }

        [Test]
        public static void GuestPause_ResetForgetsTheLastPause()
        {
            var g = new GuestPauseLogic();
            g.Step(Frame(hostMenu: true));
            g.Step(Frame(hostMenu: true, open: true));
            g.Reset();   // a new level
            Check.Equal(GuestPauseAction.Open, g.Step(Frame(hostMenu: true)), "not taken as closed by the friend");
        }

        [Test]
        public static void GuestPause_HostBits_OnlyTheMenuSetsTheMenuBit()
        {
            Check.Equal(0, (int)GuestPauseLogic.HostBits(false, false), "running");
            Check.Equal((int)BoardFlags.HostPaused, (int)GuestPauseLogic.HostBits(true, false), "game-made pause: only the old bit");
            Check.Equal(BoardFlags.HostPaused | BoardFlags.HostPauseMenu, (int)GuestPauseLogic.HostBits(true, true), "pause menu: both");
            Check.Equal((int)BoardFlags.HostPauseMenu, (int)GuestPauseLogic.HostBits(false, true), "menu in the stack while the status is not Pause");
        }

        [Test]
        public static void GuestPause_MenuBitTravelsOnTheBoardAndIsItsOwn()
        {
            var b = new BoardState(4, 900, 125, 3, 10, 0, (ushort)(BoardFlags.HostPaused | BoardFlags.HostPauseMenu), 0);
            var back = (BoardState)MessageCodec.Decode(new Frame(b.Type, 1, 2, MessageCodec.ToPayload(b)));
            Check.True((back.Flags & BoardFlags.HostPauseMenu) != 0, "menu bit arrives");
            Check.Equal(32, (int)BoardFlags.HostPauseMenu);
            Check.Equal("Leave the session?", UserText.LeaveSessionAsk);
        }
    }
}

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void GuestPause_UnderAnEndScreen_NoStripAndNoMenu()
        {
            // The lose screen sets the game status to Pause on both copies: that is not the host pausing.
            var g = new GuestPauseLogic();
            Check.Equal(GuestPauseAction.ShowStrip, g.Step(Frame(hostMenu: false, hostPaused: true)), "a real pause shows the strip");
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: false, hostPaused: true) with { EndScreen = true }), "end screen: no strip");
            Check.Equal(GuestPauseAction.Nothing, g.Step(Frame(hostMenu: true, hostPaused: true) with { EndScreen = true }), "end screen: no menu either");
        }
    }
}
