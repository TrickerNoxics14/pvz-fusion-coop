using System;

namespace FusionMP.Core.Play
{
    [Flags]
    public enum HotkeyActions { None = 0, PlantHealth = 1, ZombieHealth = 2, BulletDamage = 4, HideUi = 8 }

    /// <summary>The keys held this frame, plus the board mode (<paramref name="altMode"/>: any of the eight board-mode flags is set).</summary>
    public readonly struct HotkeyInput
    {
        public readonly bool PlantKey, ZombieKey, BulletKey, HideKey, AltZombieKey, AltMode, Blocked;
        public HotkeyInput(bool plantKey, bool zombieKey, bool bulletKey, bool hideKey, bool altZombieKey, bool altMode, bool blocked)
        { PlantKey = plantKey; ZombieKey = zombieKey; BulletKey = bulletKey; HideKey = hideKey; AltZombieKey = altZombieKey; AltMode = altMode; Blocked = blocked; }
    }

    /// <summary>
    /// The game's own Board.Update hotkeys, for a friend whose Board.Update is blocked (co-op menus, goal 5): Q plant health,
    /// W zombie health else T bullet damage (W wins), F1 hide UI. In the alternate board modes only the raw R key shows
    /// zombie health. Pure: the game side applies the actions.
    /// </summary>
    public static class FriendHotkeys
    {
        public static HotkeyActions Step(HotkeyInput i)
        {
            if (i.Blocked) return HotkeyActions.None;
            var a = HotkeyActions.None;
            if (i.PlantKey) a |= HotkeyActions.PlantHealth;
            if (i.HideKey) a |= HotkeyActions.HideUi;
            if (!i.AltMode)
            {
                if (i.ZombieKey) a |= HotkeyActions.ZombieHealth;
                else if (i.BulletKey) a |= HotkeyActions.BulletDamage;
            }
            else if (i.AltZombieKey) a |= HotkeyActions.ZombieHealth;
            return a;
        }
    }
}
