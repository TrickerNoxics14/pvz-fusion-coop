using System.Collections.Generic;
using FusionMP.Core.Net;

namespace FusionMP.Core.Play
{
    public enum SharedPauseAction { None, OpenMenu, CloseMenu }

    /// <param name="LevelRunning">The host's level is started and its board is alive (not the card screen).</param>
    /// <param name="EndScreen">An end screen is up.</param>
    /// <param name="Busy">Something else holds the game: a pan or camera hold, a wait for a friend, a vote, a scratch card, a status other than InGame.</param>
    /// <param name="MenuUp">The host's pause menu (or a screen opened from it) is up.</param>
    /// <param name="MenuOnTop">The pause menu itself is the top page (not Settings or the Almanac).</param>
    public readonly record struct SharedPauseState(bool LevelRunning, bool EndScreen, bool Busy, bool MenuUp, bool MenuOnTop);

    /// <summary>Host-side authority for "anyone can pause everyone": who paused, which friend requests are honoured, a resume
    /// that waits for the menu's top page. Pure; the game side feeds it the state once a frame.</summary>
    public sealed class SharedPause
    {
        public const byte None = 255, HostId = 0;
        public const int MinGapMs = 500;

        readonly Queue<(byte Player, PauseOp Op)> _queue = new Queue<(byte, PauseOp)>();
        // Repeats of the same request are rate-limited (a held key, a spamming client); a Resume right after one's own Pause is
        // a real second request and goes through (in game a quick resume 45 ms after the pause was dropped, 2026-12-10).
        readonly Dictionary<(byte, PauseOp), long> _last = new Dictionary<(byte, PauseOp), long>();
        bool _resumePending;

        public byte Owner { get; private set; } = None;

        public void Offer(byte player, PauseOp op, long nowMs)
        {
            if (_last.TryGetValue((player, op), out long t) && nowMs - t < MinGapMs) return;
            _last[(player, op)] = nowMs;
            if (_queue.Count < 4) _queue.Enqueue((player, op));
        }

        public void Reset()
        {
            _queue.Clear(); _last.Clear(); _resumePending = false; Owner = None;
        }

        /// <summary>A player left the session: if they paused, the pause is the host's now (one click for the host, two for the
        /// others), as if the host had pressed MENU (owner, 2026-12-10).</summary>
        public void PlayerLeft(byte player)
        {
            if (player != HostId && player != None && Owner == player) Owner = HostId;
        }

        public SharedPauseAction Step(in SharedPauseState s)
        {
            if (!s.LevelRunning) { Reset(); return SharedPauseAction.None; }
            if (!s.MenuUp) { Owner = None; _resumePending = false; }
            else if (Owner == None) Owner = HostId;   // the host pressed MENU itself
            var action = SharedPauseAction.None;
            while (_queue.Count > 0)
            {
                var (player, op) = _queue.Dequeue();
                if (op == PauseOp.Pause)
                {
                    if (action == SharedPauseAction.None && !s.MenuUp && Owner == None && !s.EndScreen && !s.Busy)
                    {
                        Owner = player;   // set here so the next frame's host rule does not take it
                        action = SharedPauseAction.OpenMenu;
                    }
                }
                else if (s.MenuUp) _resumePending = true;   // with no menu there is nothing to close
            }
            if (action != SharedPauseAction.None) return action;
            if (s.EndScreen) { _resumePending = false; return SharedPauseAction.None; }   // the game owns the time under an end screen
            if (_resumePending && s.MenuUp && s.MenuOnTop)
            {
                _resumePending = false; Owner = None;
                return SharedPauseAction.CloseMenu;
            }
            return SharedPauseAction.None;
        }
    }
}
