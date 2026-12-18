using FusionMP.Core.Play;

namespace FusionMP.Core.Tests
{
    /// <summary>A friend's Q / W / T / F1 hotkeys follow the game's own Board.Update rules (co-op menus, goal 5).</summary>
    public static partial class SessionTests
    {
        static HotkeyInput K(bool q = false, bool w = false, bool t = false, bool f1 = false, bool r = false, bool alt = false, bool blocked = false)
            => new HotkeyInput(q, w, t, f1, r, alt, blocked);

        [Test]
        public static void FriendHotkeys_QWTF1_EachDoesItsOwnThing()
        {
            Check.Equal(HotkeyActions.PlantHealth, FriendHotkeys.Step(K(q: true)), "Q");
            Check.Equal(HotkeyActions.ZombieHealth, FriendHotkeys.Step(K(w: true)), "W");
            Check.Equal(HotkeyActions.BulletDamage, FriendHotkeys.Step(K(t: true)), "T");
            Check.Equal(HotkeyActions.HideUi, FriendHotkeys.Step(K(f1: true)), "F1 hide UI");
            Check.Equal(HotkeyActions.None, FriendHotkeys.Step(K()), "no key");
        }

        [Test]
        public static void FriendHotkeys_WBeatsT_AsInTheGame()
        {
            Check.Equal(HotkeyActions.ZombieHealth, FriendHotkeys.Step(K(w: true, t: true)), "W and T together = W only");
        }

        [Test]
        public static void FriendHotkeys_QIsIndependentOfWAndT()
        {
            Check.Equal(HotkeyActions.PlantHealth | HotkeyActions.ZombieHealth, FriendHotkeys.Step(K(q: true, w: true)), "Q+W");
        }

        [Test]
        public static void FriendHotkeys_AltBoardMode_OnlyRShowsZombieHealth()
        {
            Check.Equal(HotkeyActions.None, FriendHotkeys.Step(K(w: true, alt: true)), "W ignored in alt mode");
            Check.Equal(HotkeyActions.None, FriendHotkeys.Step(K(t: true, alt: true)), "T ignored in alt mode");
            Check.Equal(HotkeyActions.ZombieHealth, FriendHotkeys.Step(K(r: true, alt: true)), "R works in alt mode");
            Check.Equal(HotkeyActions.None, FriendHotkeys.Step(K(r: true)), "R ignored in normal mode");
        }

        [Test]
        public static void FriendHotkeys_BlockedWhenNotInALevelView_DoesNothing()
        {
            Check.Equal(HotkeyActions.None, FriendHotkeys.Step(K(q: true, w: true, t: true, f1: true, r: true, blocked: true)), "not in a level view: no hotkey");
        }

        [Test]
        public static void FriendHotkeys_Step_IsPure()
        {
            var i = K(q: true, f1: true);
            Check.Equal(FriendHotkeys.Step(i), FriendHotkeys.Step(i), "same input, same result");
        }
    }
}
