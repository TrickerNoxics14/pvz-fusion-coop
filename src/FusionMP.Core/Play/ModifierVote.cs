using System;
using System.Collections.Generic;
using System.Linq;

namespace FusionMP.Core.Play
{
    /// <summary>The vote on a Travel modifier card (design approved 2026-12-05): most votes wins once everyone voted or
    /// after 30 s; a tie goes to the host's pick when it is among the tied, else one of them; no votes: stays open.</summary>
    public sealed class ModifierVote
    {
        public const long WaitMs = 30_000;
        public const byte HostId = 0;

        readonly int _options;
        readonly long _openedMs;
        readonly Dictionary<byte, int> _votes = new Dictionary<byte, int>();
        int? _tieBreak;

        public ModifierVote(int options, long nowMs) { _options = options; _openedMs = nowMs; }

        public void Cast(byte player, int option)
        {
            if (option >= 0 && option < _options) { _votes[player] = option; _tieBreak = null; }
        }

        public byte[] Counts(IReadOnlyCollection<byte> present)
        {
            var c = new byte[_options];
            foreach (var v in _votes) if (present.Contains(v.Key)) c[v.Value]++;
            return c;
        }

        /// <summary>Who picked what, in player order (the coloured dots).</summary>
        public (byte Player, byte Option)[] Picks(IReadOnlyCollection<byte> present)
            => _votes.Where(v => present.Contains(v.Key)).OrderBy(v => v.Key).Select(v => (v.Key, (byte)v.Value)).ToArray();

        public int Waiting(IReadOnlyCollection<byte> present) => present.Count(p => !_votes.ContainsKey(p));
        public int SecondsLeft(long nowMs) => (int)Math.Max(0, (_openedMs + WaitMs - nowMs + 999) / 1000);

        /// <returns>The winning option, or null while the vote goes on.</returns>
        public int? Result(IReadOnlyCollection<byte> present, long nowMs, Random random)
        {
            var counts = Counts(present);
            int most = counts.Length == 0 ? 0 : counts.Max();
            if (most == 0 || Waiting(present) > 0 && nowMs - _openedMs < WaitMs) return null;
            var tied = Enumerable.Range(0, _options).Where(i => counts[i] == most).ToArray();
            if (tied.Length == 1) return tied[0];
            if (present.Contains(HostId) && _votes.TryGetValue(HostId, out int host) && tied.Contains(host)) return host;
            return _tieBreak ??= tied[random.Next(tied.Length)];
        }
    }
}
