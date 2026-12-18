using System.Collections.Generic;
using FusionMP.Core.Session;

namespace FusionMP.Core.Play
{
    public static class PauseText
    {
        /// <summary>The name of whoever paused: the roster's, else the host fallback for the host id, else "A player".</summary>
        public static string Who(byte pausedBy, IReadOnlyList<PlayerEntry> players, string hostFallback)
        {
            foreach (var p in players) if (p.Id == pausedBy) return p.Name;
            return pausedBy == SharedPause.HostId ? hostFallback : UserText.SomeonePaused;
        }
    }
}
