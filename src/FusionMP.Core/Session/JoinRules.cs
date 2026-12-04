using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using FusionMP.Core.Logging;
using FusionMP.Core.Net;

namespace FusionMP.Core.Session
{
    public sealed record HostRulesContext(string BuildHash, BuildFile[] BuildFiles, string Password,
        int PlayerCount, bool InLevel, IReadOnlyCollection<string> Names, bool Joinable = false);

    public static class JoinRules
    {
        public const int MaxNameElements = 16;
        public const int MaxPlayers = 6;   // owner 2026-12-04: the host and five friends
        // The list of differing files is logged, sent and shown, so it is kept short.
        public const int MaxDetailFiles = 20;
        public const int MaxDetailChars = 1024;

        static string FileList(string[] names)
        {
            var sb = new StringBuilder();
            int i = 0;
            for (; i < names.Length && i < MaxDetailFiles; i++)
            {
                string n = TextLimit.OneLine(names[i], 260);
                if (sb.Length > 0)
                {
                    if (sb.Length + 2 + n.Length > MaxDetailChars) break;
                    sb.Append(", ");
                }
                sb.Append(n);
            }
            if (i < names.Length) sb.Append(", ").Append(UserText.MoreFiles(names.Length - i));
            return sb.ToString();
        }

        public static string CleanName(string raw, string fallback)
        {
            string c = Clean(raw);
            if (c.Length > 0) return c;
            c = Clean(fallback);
            return c.Length > 0 ? c : "Player";
        }

        /// <summary>Like CleanName but returns "" (no fallback) when nothing usable is left.</summary>
        public static string CleanOrEmpty(string? raw) => Clean(raw);

        static string Clean(string? raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            var sb = new StringBuilder(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                char ch = raw[i];
                if (char.IsControl(ch)) continue;
                if (char.IsHighSurrogate(ch))
                {
                    if (i + 1 < raw.Length && char.IsLowSurrogate(raw[i + 1])) { sb.Append(ch).Append(raw[i + 1]); i++; }
                    continue; // lone high surrogate: drop
                }
                if (char.IsLowSurrogate(ch)) continue; // lone low surrogate: drop
                sb.Append(ch);
            }
            string s = sb.ToString().Trim();
            var e = StringInfo.GetTextElementEnumerator(s);
            int n = 0, end = s.Length;
            while (e.MoveNext())
            {
                if (++n > MaxNameElements) { end = e.ElementIndex; break; }
            }
            return s.Substring(0, end).Trim();
        }

        public static (RefuseReason? Reason, string Detail) Check(Hello h, HostRulesContext ctx)
        {
            if (h.ProtocolVersion != Protocol.Version) return (RefuseReason.BadHello, "");
            if (h.BuildHash != ctx.BuildHash)
                return (RefuseReason.VersionMismatch, FileList(BuildHash.Differences(ctx.BuildFiles, h.BuildFiles)));
            if (!string.Equals(h.Password, ctx.Password, StringComparison.Ordinal)) return (RefuseReason.WrongPassword, "");
            if (ctx.PlayerCount >= MaxPlayers) return (RefuseReason.SessionFull, "");
            if (ctx.InLevel && !ctx.Joinable) return (RefuseReason.LevelRunning, "");   // a started shared level can be joined (3e)
            if (ctx.Names.Any(n => string.Equals(n, h.Name, StringComparison.OrdinalIgnoreCase)))
                return (RefuseReason.NameTaken, h.Name);
            return (null, "");
        }
    }
}
