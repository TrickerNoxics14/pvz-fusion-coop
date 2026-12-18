using System;
using FusionMP.Core.Level;
using FusionMP.Core.Session;

namespace FusionMP.Core.Tests
{
    public static partial class SessionTests
    {
        [Test] public static void CardMenus_AlmanacTypes_AreRecognised()
        {
            foreach (int t in new[] { 55, 56, 57, 79, 82, 92 }) Check.True(CardScreenMenus.IsAlmanac(t), "almanac screen " + t);
            foreach (int t in new[] { 0, 4, 16, 17, 22, 69 }) Check.True(!CardScreenMenus.IsAlmanac(t), "not an almanac screen " + t);
        }
        [Test] public static void CardMenus_AlmanacUp_LooksAtEveryLayerOfTheStack()
        {
            Check.True(CardScreenMenus.AlmanacUp(new[] { 55, 22 }), "almanac on top");
            Check.True(CardScreenMenus.AlmanacUp(new[] { 56, 55, 22 }), "almanac under its own page");
            Check.True(CardScreenMenus.AlmanacUp(new[] { 22, 55 }), "almanac below the card screen's layer");
            Check.True(!CardScreenMenus.AlmanacUp(new[] { 22 }), "only the in-game UI");
            Check.True(!CardScreenMenus.AlmanacUp(Array.Empty<int>()), "empty stack");
            Check.True(!CardScreenMenus.AlmanacUp(null), "no stack");
        }
        [Test] public static void CardMenus_StartHold_OrderAndNone()
        {
            Check.Equal(StartHold.None, CardScreenMenus.HoldFor(true, false), "card screen, no almanac: start");
            Check.Equal(StartHold.Almanac, CardScreenMenus.HoldFor(true, true), "almanac open: wait");
            Check.Equal(StartHold.NotOnCardScreen, CardScreenMenus.HoldFor(false, false), "not on the card screen");
            Check.Equal(StartHold.NotOnCardScreen, CardScreenMenus.HoldFor(false, true), "off the card screen wins (the existing deferral)");
        }
        [Test] public static void CardMenus_MainMenu_AsksOnTheFriendsCardScreen()
        {
            Check.Equal(MainMenuVerdict.Ask, CardScreenMenus.MainMenu(inSession: true, cardPick: true, teardown: false, ownCall: false, askUp: false), "first press asks");
            Check.Equal(MainMenuVerdict.Swallow, CardScreenMenus.MainMenu(true, true, false, false, askUp: true), "second press while asking: swallowed, no second panel");
        }
        [Test] public static void CardMenus_MainMenu_PassesThroughWhenNotAFriend()
        {
            Check.Equal(MainMenuVerdict.PassThrough, CardScreenMenus.MainMenu(inSession: false, cardPick: true, teardown: false, ownCall: false, askUp: false), "host or alone: the game's own button");
        }
        [Test] public static void CardMenus_MainMenu_PassesThroughDuringTeardownAndOwnCalls()
        {
            Check.Equal(MainMenuVerdict.PassThrough, CardScreenMenus.MainMenu(true, true, teardown: true, ownCall: false, askUp: true), "the mod's own teardown");
            Check.Equal(MainMenuVerdict.PassThrough, CardScreenMenus.MainMenu(true, true, false, ownCall: true, askUp: false), "the mod's own call");
            Check.Equal(MainMenuVerdict.PassThrough, CardScreenMenus.MainMenu(true, cardPick: false, false, false, false), "friend in a running level: the pause-menu path decides, not this rule");
        }
        [Test] public static void CardMenus_KeepAsk_OnlyInTheCardPick()
        {
            Check.True(CardScreenMenus.KeepAsk(true, true), "asking in the card pick");
            Check.True(!CardScreenMenus.KeepAsk(true, false), "level started or torn down: the question goes");
            Check.True(!CardScreenMenus.KeepAsk(false, true), "session gone: the question goes");
        }
        [Test] public static void UserText_WaitingForStart_NamesTheHost()
        {
            Check.Equal("Waiting for Dave to start...", UserText.WaitingForStart("Dave"));
            Check.Equal("Stay", UserText.Stay);
        }
    }
}
