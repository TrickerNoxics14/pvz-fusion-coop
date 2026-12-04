using System;
using System.Collections.Concurrent;
using FusionMP.Core.Logging;

namespace FusionMP
{
    public static class MainThread
    {
        static readonly ConcurrentQueue<Action> Q = new ConcurrentQueue<Action>();
        static readonly ErrorThrottle Throttle = new ErrorThrottle(Net.NowMs);

        static int _mainId = -1;
        static readonly ConcurrentDictionary<string, byte> Warned = new ConcurrentDictionary<string, byte>();

        /// <summary>Call once from OnInitializeMelon (Unity's main thread).</summary>
        public static void Init() => _mainId = Environment.CurrentManagedThreadId;

        public static bool IsMain => _mainId < 0 || Environment.CurrentManagedThreadId == _mainId;

        /// <summary>Logs an ERROR (once per place) when called off the main thread. Game objects must never be touched there.</summary>
        public static void Assert(string where)
        {
            if (IsMain) return;
            if (Warned.TryAdd(where, 0))
                MpLog.I.Error(LogCat.ERROR, where + " called off the main thread (thread " + Environment.CurrentManagedThreadId + ")\n" + Environment.StackTrace);
        }

        /// <summary>Thread-safe. The action runs on Unity's main thread during the next Pump.</summary>
        public static void Post(Action a) { if (a != null) Q.Enqueue(a); }

        /// <summary>Call from OnUpdate. Runs actions queued before this call; one failing action never stops the rest.</summary>
        public static void Pump()
        {
            int n = Q.Count; // actions posted while pumping run next frame, so a self-reposting action cannot spin forever
            while (n-- > 0 && Q.TryDequeue(out var a))
            {
                try { a(); }
                catch (Exception ex)
                {
                    var line = Throttle.Line("MainThread action", ex);
                    if (line != null) MpLog.I.Error(LogCat.ERROR, line);
                }
            }
        }
    }
}
