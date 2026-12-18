using FusionMP.Core.Net;

namespace FusionMP.Core.Play
{
    /// <summary>What the friend's copy does about the host's pause this frame. Every action but ShowStrip means the
    /// "X paused the game." strip is hidden.</summary>
    public enum GuestPauseAction { Nothing, Open, Close, ShowStrip }

    /// <param name="HostPaused">The host's game is paused for any reason (<see cref="BoardFlags.HostPaused"/>).</param>
    /// <param name="HostMenu">The host's own pause menu, or a screen opened from it, is up (<see cref="BoardFlags.HostPauseMenu"/>).</param>
    /// <param name="OwnScreenUp">This friend shows a vote or a scratch card of its own.</param>
    /// <param name="MenuOpen">This friend's pause menu is in its menu stack.</param>
    /// <param name="OpenedByMod">That menu was opened for the host's pause (by the mod, or by the friend while the host's menu was up).</param>
    /// <param name="InSubScreen">A screen opened from the menu (Settings, Almanac, ...) is on top of it.</param>
    /// <param name="EndScreen">The host's lose or award screen is up on this copy: no pause strip, no pause menu.</param>
    public readonly record struct GuestPauseInput(bool HostPaused, bool HostMenu, bool OwnScreenUp, bool MenuOpen, bool OpenedByMod, bool InSubScreen, bool EndScreen = false);

    /// <summary>
    /// The friend's pause menu follows the host's (owner 2026-12-09). The host opens its pause menu: the friend gets the game's
    /// own menu. The host resumes: the friend's menu closes by itself, but only from its top page; inside Settings, the
    /// Almanac and the like it waits until the friend comes back. A friend who closes it while the host is still paused sees
    /// the strip, and it is not opened again for that pause. Pauses the game makes by itself (Blessings and Curses, votes,
    /// scratch cards) keep the strip only, and nothing covers the friend's own vote or scratch card.
    /// One call per frame while the friend's level runs.
    /// </summary>
    public sealed class GuestPauseLogic
    {
        bool _dismissed;   // the friend closed the menu during this host pause, or it could not open
        bool _oursOpen;    // last frame the menu was open for the host's pause

        public GuestPauseAction Step(in GuestPauseInput s)
        {
            if (!s.HostMenu) _dismissed = false;
            // A lose or award screen stops the game on both copies; that is not the host pausing.
            if (s.EndScreen) return GuestPauseAction.Nothing;
            if (s.MenuOpen)
            {
                _oursOpen = s.OpenedByMod;
                return s.OpenedByMod && !s.HostMenu && !s.InSubScreen ? GuestPauseAction.Close : GuestPauseAction.Nothing;
            }
            // Gone while the host is still in its menu: the friend closed it (Resume, Esc).
            if (_oursOpen) { _oursOpen = false; if (s.HostMenu) _dismissed = true; }
            if (s.OwnScreenUp) return GuestPauseAction.Nothing;
            if (s.HostMenu && !_dismissed) return GuestPauseAction.Open;
            return s.HostPaused || s.HostMenu ? GuestPauseAction.ShowStrip : GuestPauseAction.Nothing;
        }

        /// <summary>The game's menu did not open: the strip stands in until the host's next pause.</summary>
        public void OpenFailed() => _dismissed = true;

        /// <summary>A new level or the end of one.</summary>
        public void Reset() { _dismissed = false; _oursOpen = false; }

        /// <summary>The host's pause bits for the board state. <paramref name="statusPaused"/>: the status is Pause,
        /// OpenOptions or Almanac. <paramref name="pauseMenuUp"/>: its PauseMenu is in the menu stack.</summary>
        public static ushort HostBits(bool statusPaused, bool pauseMenuUp)
            => (ushort)((statusPaused ? BoardFlags.HostPaused : 0) | (pauseMenuUp ? BoardFlags.HostPauseMenu : 0));
    }
}
