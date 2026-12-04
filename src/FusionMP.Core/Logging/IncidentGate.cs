using System;
using System.Collections.Generic;

namespace FusionMP.Core.Logging
{
    /// <summary>
    /// Decides whether a failure may write an incident file: per kind at most one per interval, and a cap per kind and
    /// per run, so a flood of failures cannot fill the disk. Kinds are separate so that a stranger sending garbage
    /// cannot use up the files meant for a lost player. Not thread-safe (MpLog calls it under its lock).
    /// </summary>
    internal sealed class IncidentGate
    {
        public enum Verdict { Write, Refuse, RefuseFirst }

        public static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);
        public const int MaxPerKind = 15;
        public const int MaxPerRun = 40;

        sealed class State { public DateTime Last; public int Written; public int Skipped; }

        readonly Dictionary<string, State> _states = new Dictionary<string, State>();
        int _total;

        /// <param name="skipped">On Write: how many of this kind were refused since the last file.</param>
        public Verdict Try(string kind, DateTime now, out int skipped)
        {
            skipped = 0;
            bool first = !_states.TryGetValue(kind, out var s);
            if (first) _states[kind] = s = new State();
            bool tooSoon = !first && s!.Written > 0 && now >= s.Last && now - s.Last < Interval;
            if (tooSoon || s!.Written >= MaxPerKind || _total >= MaxPerRun)
            {
                s!.Skipped++;
                return s.Skipped == 1 ? Verdict.RefuseFirst : Verdict.Refuse;
            }
            skipped = s.Skipped;
            s.Skipped = 0;
            s.Written++;
            s.Last = now;
            _total++;
            return Verdict.Write;
        }
    }
}
