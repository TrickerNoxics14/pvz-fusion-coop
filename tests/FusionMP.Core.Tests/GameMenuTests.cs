using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test]
        public static void GameMenu_PauseOptionsAlmanac_AreMenus_Others_Are_Not()
        {
            Check.True(GameMenu.IsUp(pause: true, openOptions: false, almanac: false), "pause menu");
            Check.True(GameMenu.IsUp(pause: false, openOptions: true, almanac: false), "settings");
            Check.True(GameMenu.IsUp(pause: false, openOptions: false, almanac: true), "almanac");
            Check.True(!GameMenu.IsUp(false, false, false), "in game");
        }

        [Test]
        public static void GameMenu_HostPausedBit_FalseUnderAnEndScreen()
        {
            Check.True(GameMenu.HostPausedBit(menuUp: true, endScreen: false), "menu up: bit");
            Check.True(!GameMenu.HostPausedBit(menuUp: true, endScreen: true), "end screen: no bit");
            Check.True(!GameMenu.HostPausedBit(menuUp: false, endScreen: false), "no menu: no bit");
        }

        [Test]
        public static void WaitHold_NoMenu_BeginsHoldsAndRestores()
        {
            Check.Equal(WaitAction.Begin, WaitHold.Step(waiting: true, hasSaved: false, menuUp: false, endScreen: false), "wait starts");
            Check.Equal(WaitAction.Hold, WaitHold.Step(true, true, false, false), "wait goes on");
            Check.Equal(WaitAction.Restore, WaitHold.Step(false, true, false, false), "wait ends, no menu: time restored");
            Check.Equal(WaitAction.Nothing, WaitHold.Step(false, false, false, false), "idle");
        }

        [Test]
        public static void WaitHold_WaitEndsUnderAMenu_DefersTheRestoreUntilItCloses()
        {
            // The bug: the restore ran with the host's pause menu open and started the lawn behind it.
            Check.Equal(WaitAction.Defer, WaitHold.Step(false, true, true, false), "menu up: keep the saved scale, write nothing");
            Check.Equal(WaitAction.Defer, WaitHold.Step(false, true, true, false), "still up: still deferred");
            Check.Equal(WaitAction.Restore, WaitHold.Step(false, true, false, false), "menu closed: restore once");
        }

        [Test]
        public static void WaitHold_MenuUpWhenWaitBegins_SavesNothing()
        {
            Check.Equal(WaitAction.Nothing, WaitHold.Step(true, false, true, false), "menu's 0 is not 'the old scale'");
            Check.Equal(WaitAction.Nothing, WaitHold.Step(true, true, true, false), "menu opened mid-wait: no zero written over it");
            Check.Equal(WaitAction.Hold, WaitHold.Step(true, true, false, false), "menu closed, still waiting: zero again");
            Check.Equal(WaitAction.Begin, WaitHold.Step(true, false, false, false), "menu closed first: begin with the game's own scale");
        }

        [Test]
        public static void WaitHold_EndScreen_DropsTheSavedScaleEvenWithAMenu()
        {
            Check.Equal(WaitAction.Drop, WaitHold.Step(false, true, false, true), "end screen: drop");
            Check.Equal(WaitAction.Drop, WaitHold.Step(false, true, true, true), "end screen wins over a menu");
        }
    }
}
