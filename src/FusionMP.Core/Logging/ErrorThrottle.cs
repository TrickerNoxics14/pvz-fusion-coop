using System;
using System.Collections.Generic;
using System.Text;

namespace FusionMP.Core.Logging
{
    /// <summary>
    /// Rate-limits repeated exceptions. The key is the site, the exception type and what the exception says (message
    /// with numbers removed, top stack frame): game-side errors all arrive as Il2CppException, so the type alone would
    /// hide a second, different bug at the same site. The first occurrence of a key is reported in full; later ones are
    /// counted and reported as at most one summary per interval.
    /// </summary>
    public sealed class ErrorThrottle
    {
        public enum Kind { Suppress, First, Summary }

        /// <summary>Distinct errors told apart per site and type; any further ones are counted together.</summary>
        public const int MaxVariants = 20;

        sealed class State { public long LastReportMs; public int Suppressed; }

        readonly Func<long> _nowMs;
        readonly long _intervalMs;
        readonly Dictionary<string, State> _states = new Dictionary<string, State>();
        readonly Dictionary<string, int> _variants = new Dictionary<string, int>();
        readonly object _lock = new object();

        public ErrorThrottle(Func<long> nowMs, long intervalMs = 10_000) { _nowMs = nowMs; _intervalMs = intervalMs; }

        /// <summary>Returns what to log. For Summary, <paramref name="count"/> is how many occurrences it covers.</summary>
        public Kind Report(string site, Exception ex, out int count) => Report(site, ex, out count, out _);

        /// <param name="grouped">True when this site already has MaxVariants distinct errors and this one is counted with the other extras.</param>
        public Kind Report(string site, Exception ex, out int count, out bool grouped)
        {
            string group = site + "|" + ex.GetType().FullName;
            string key = group + "|" + Fingerprint(ex);
            long now = _nowMs();
            lock (_lock)
            {
                grouped = false;
                if (!_states.ContainsKey(key))
                {
                    _variants.TryGetValue(group, out int n);
                    if (n >= MaxVariants) { key = group + "|(other)"; grouped = true; }
                    else _variants[group] = n + 1;
                }
                if (!_states.TryGetValue(key, out var s))
                {
                    _states[key] = new State { LastReportMs = now };
                    count = 1;
                    return Kind.First;
                }
                s.Suppressed++;
                if (now - s.LastReportMs >= _intervalMs)
                {
                    count = s.Suppressed; s.Suppressed = 0; s.LastReportMs = now;
                    return Kind.Summary;
                }
                count = 0;
                return Kind.Suppress;
            }
        }

        /// <summary>The line to log for this occurrence, or null when it is suppressed.</summary>
        public string? Line(string site, Exception ex)
        {
            var kind = Report(site, ex, out int count, out bool grouped);
            string tail = grouped ? " (this site has many different errors; the further ones are counted together)" : "";
            switch (kind)
            {
                case Kind.First: return site + " failed: " + ex + tail;
                case Kind.Summary: return $"{site}: {ex.GetType().Name} repeated {count} times: {TextLimit.OneLine(FirstLine(ex.Message), 300)}{tail}";
                default: return null;
            }
        }

        static string FirstLine(string? s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            int n = s.IndexOfAny(new[] { '\r', '\n' });
            return n < 0 ? s : s.Substring(0, n);
        }

        static string Fingerprint(Exception ex)
        {
            // The whole message: an Il2CppException carries the game-side stack trace in it.
            string msg = ex.Message ?? "";
            if (msg.Length > 1000) msg = msg.Substring(0, 1000);
            var sb = new StringBuilder(msg.Length);
            bool digits = false;
            foreach (char c in msg)
            {
                if (char.IsDigit(c)) { if (!digits) sb.Append('#'); digits = true; continue; }
                digits = false;
                sb.Append(c);
            }
            sb.Append('|').Append(FirstLine(ex.StackTrace).Trim());
            return sb.ToString();
        }
    }
}
