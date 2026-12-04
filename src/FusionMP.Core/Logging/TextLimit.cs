using System.Text;

namespace FusionMP.Core.Logging
{
    /// <summary>Length caps for text that may come from another machine.</summary>
    public static class TextLimit
    {
        /// <summary>At most <paramref name="max"/> chars of s, never ending in half a surrogate pair, with a note of how much was cut.</summary>
        public static string Cap(string s, int max)
        {
            if (s == null) return "";
            if (s.Length <= max) return s;
            int n = max < 0 ? 0 : max;
            if (n > 0 && char.IsHighSurrogate(s[n - 1])) n--;
            return s.Substring(0, n) + "...[cut " + (s.Length - n) + " chars]";
        }

        /// <summary>At most <paramref name="maxBytes"/> bytes of UTF-8, cut only between whole characters.</summary>
        public static string Utf8(string s, int maxBytes)
        {
            if (string.IsNullOrEmpty(s)) return "";
            if (Encoding.UTF8.GetByteCount(s) <= maxBytes) return s;
            var sb = new StringBuilder();
            int used = 0;
            foreach (var r in s.EnumerateRunes())
            {
                int n = r.Utf8SequenceLength;
                if (used + n > maxBytes) break;
                used += n;
                sb.Append(r.ToString());
            }
            return sb.ToString();
        }

        /// <summary>Cap plus every control character (new lines included) replaced by '?', for one-line log and status texts.</summary>
        public static string OneLine(string s, int max)
        {
            string c = Cap(s, max);
            StringBuilder? sb = null;
            for (int i = 0; i < c.Length; i++)
            {
                if (!char.IsControl(c[i])) continue;
                sb ??= new StringBuilder(c);
                sb[i] = '?';
            }
            return sb == null ? c : sb.ToString();
        }
    }
}
