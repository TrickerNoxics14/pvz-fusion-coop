namespace FusionMP.Core.Play
{
    /// <summary>What the host's wait-for-friends hold does this frame (see <see cref="WaitHold.Step"/>).</summary>
    public enum WaitAction { Nothing, Begin, Hold, Restore, Defer, Drop }

    /// <summary>The single definition of "a game menu is up" (pause menu, settings, almanac). Pure; the game side feeds the status.</summary>
    public static class GameMenu
    {
        public static bool IsUp(bool pause, bool openOptions, bool almanac) => pause || openOptions || almanac;

        /// <summary>The HostPaused board bit: a menu is up and no end screen owns the time.</summary>
        public static bool HostPausedBit(bool menuUp, bool endScreen) => menuUp && !endScreen;
    }

    /// <summary>
    /// Rules for the host's time hold while it waits for friends. A hold or restore never writes the time scale while a game menu
    /// is up (the menu owns it), and the saved scale is never taken from a frame where a menu is up (it would be the menu's 0).
    /// </summary>
    public static class WaitHold
    {
        public static WaitAction Step(bool waiting, bool hasSaved, bool menuUp, bool endScreen)
        {
            if (!waiting)
            {
                if (!hasSaved) return WaitAction.Nothing;
                if (endScreen) return WaitAction.Drop;
                if (menuUp) return WaitAction.Defer;
                return WaitAction.Restore;
            }
            if (menuUp) return WaitAction.Nothing;
            return hasSaved ? WaitAction.Hold : WaitAction.Begin;
        }
    }
}
