using System;
using System.Threading;

namespace FusionMP.Core.Session
{
    /// <summary>
    /// Ends a test copy that must not go on (it would run against the owner's real save). Environment.Exit alone can
    /// hang in shutdown hooks, or return in a hosted runtime, so a kill backs it up.
    /// </summary>
    public static class HardExit
    {
        /// <summary>Runs <paramref name="exit"/>; calls <paramref name="kill"/> if it returns, throws, or has not
        /// ended the process within <paramref name="grace"/>.</summary>
        public static void Run(Action exit, Action kill, TimeSpan grace)
        {
            var watchdog = new Thread(() => { Thread.Sleep(grace); Try(kill); }) { IsBackground = true, Name = "FusionMP-hard-exit" };
            try { watchdog.Start(); } catch { }
            Try(exit);
            Try(kill);
        }

        static void Try(Action a)
        {
            try { a(); } catch { }
        }
    }
}
