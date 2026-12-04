using System;
using System.Collections.Generic;

namespace FusionMP.Core.Logging
{
    /// <summary>Logs a limit being hit, at most one line per limit per interval, with a count of the hits in between.</summary>
    public sealed class LimitLog
    {
        sealed class State { public long LastMs; public int Skipped; }

        readonly MpLog? _log;
        readonly Func<long> _nowMs;
        readonly long _intervalMs;
        readonly object _lock = new object();
        readonly Dictionary<string, State> _states = new Dictionary<string, State>();

        public LimitLog(MpLog? log, Func<long> nowMs, long intervalMs = 10_000)
        {
            _log = log; _nowMs = nowMs; _intervalMs = intervalMs;
        }

        /// <summary>Never throws: it is called from network threads, where an exception would end the game process.</summary>
        public void Hit(string limit, string detail)
        {
            try { Report(limit, detail); }
            catch { }
        }

        void Report(string limit, string detail)
        {
            if (_log == null) return;
            long now = _nowMs();
            int skipped;
            lock (_lock)
            {
                if (!_states.TryGetValue(limit, out var s))
                {
                    _states[limit] = new State { LastMs = now };
                    skipped = 0;
                }
                else if (now - s.LastMs >= _intervalMs)
                {
                    skipped = s.Skipped; s.Skipped = 0; s.LastMs = now;
                }
                else { s.Skipped++; return; }
            }
            _log.Write(LogCat.NET, LogLevel.Warn, $"limit hit ({limit}): {TextLimit.OneLine(detail, 300)}"
                + (skipped > 0 ? $" ({skipped} more since the last report)" : ""));
        }
    }
}
